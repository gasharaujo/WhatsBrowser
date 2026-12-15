using System.Text.Json;

namespace WhatsBrowser;

internal sealed class WhatsAppInteractions(Func<object, Task<PageResult>> evaluate, Func<Task>? escape = null,
    WhatsAppFlowFrames? flowFrames = null, Func<string, object, Task>? dispatch = null, AutomationDiagnostics? diagnostics = null)
{
    public Task<PageResult> ReadAsync(string? messageId = null, Guid? watch = null) =>
        ReadSurfaceAsync(new { action = "interaction-read", token = Guid.NewGuid(), id = messageId, watch });

    private async Task<PageResult> ReadSurfaceAsync(object request)
    {
        var result = await evaluate(request);
        return flowFrames is null ? result : await flowFrames.ReadAsync(result);
    }

    public async Task<PageResult> UseAsync(InteractiveView view, InteractiveOption option, string value, Func<bool> isCurrent, bool asMenu = false)
    {
        if (!isCurrent()) return Failure("canceled");
        if (view.FrameSignature is not null && flowFrames is not null)
            return await flowFrames.UseAsync(view, option, value, evaluate, isCurrent);
        var pointerConfirmation = dispatch is not null && view.Kind == "menu" && option.Kind == "confirm";
        var result = await evaluate(new { action = "interaction-pick", token = view.Token, option, value, asMenu, pointerConfirmation });
        if (result.State == "click-target" && dispatch is not null && result.X is { } x && result.Y is { } y)
        {
            if (!await WhatsAppSender.ClickAsync(dispatch, x, y, isCurrent)) return Failure("canceled");
            result = new PageResult { State = "interaction-dispatched" };
        }
        var openingFlow = option.Kind == "flow" && view.Kind == "message";
        var waitingForConfirmation = view.Kind == "menu" && option.Kind == "option";
        var attempts = openingFlow ? 112 : option.Kind == "menu" || asMenu || waitingForConfirmation ? 56 : 22;
        result = await WaitForInteractionAsync(view.Token, result, attempts, isCurrent);
        if (result.State is "interaction-opening" or "interaction-dispatched")
        {
            if (view.Kind == "flow" && option.FieldType is ("radio" or "checkbox"))
                return Failure("interaction-choice-unconfirmed", option.Field);
            return Failure(waitingForConfirmation ? "interaction-menu-confirm-missing" : "interaction-unconfirmed");
        }
        bool StillLoading(PageResult page) => page.State == "interaction-frame" && flowFrames is not null ||
            openingFlow && page.State == "interaction-ready" && page.Interaction is { Kind: "flow", Options.Count: 0 };
        var reads = openingFlow ? 26 : 6;
        for (var attempt = 0; attempt < reads && StillLoading(result); attempt++)
        {
            if (!isCurrent()) return Failure("canceled");
            if (attempt > 0)
            {
                await Task.Delay(140);
                if (!isCurrent()) return Failure("canceled");
                result = await evaluate(new { action = "interaction-frame-target", token = view.Token });
            }
            if (flowFrames is not null) result = await flowFrames.ReadAsync(result);
        }
        return openingFlow && result.Interaction is { Kind: "flow", Options.Count: 0 } && result.State == "interaction-ready"
            ? Failure("interaction-flow-no-fields") : result;
    }

    private async Task<PageResult> WaitForInteractionAsync(Guid token, PageResult result, int attempts, Func<bool> isCurrent)
    {
        for (var attempt = 0; attempt < attempts && result.State is "interaction-opening" or "interaction-dispatched"; attempt++)
        {
            await Task.Delay(90);
            if (!isCurrent()) return Failure("canceled");
            result = await evaluate(new { action = "interaction-status", token });
        }
        return result;
    }

    private async Task<PageResult> WithCurrentViewAsync(InteractiveView expected, Func<bool> isCurrent,
        Func<InteractiveView, Task<PageResult>> action)
    {
        if (!isCurrent()) return Failure("canceled");
        var snapshot = await ReadSurfaceAsync(new { action = "interaction-snapshot", token = expected.Token });
        if (!isCurrent()) return Failure("canceled");
        if (snapshot.Interaction is not { } current || snapshot.State == "interaction-frame") return snapshot;
        if (current.Kind != expected.Kind) return Failure("chat-changed");
        if (expected.Kind == "flow" && (expected.Title != current.Title ||
            !FormFields(expected).SequenceEqual(FormFields(current))))
            return Failure("interaction-frame-changed");
        return await action(current);
    }

    private static IEnumerable<(string Name, string? Type)> FormFields(InteractiveView view) =>
        RuleEngine.FlowFields(view.Options).Select(group => (group.Key, group.First().FieldType));

    private static InteractiveOption? FindSameOption(InteractiveView view, InteractiveOption previous)
    {
        var matches = view.Options.Where(option => option.Kind == previous.Kind && option.Field == previous.Field &&
            option.FieldValue == previous.FieldValue && RuleEngine.SameLabel(option.Label, previous.Label)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    public async Task<PageResult> ExecuteAsync(ReplyRule rule, IncomingMessage message, Guid watch, Func<bool> isCurrent,
        InteractiveView? view = null)
    {
        if (!isCurrent()) return Failure("canceled");
        var form = rule.Action is ReplyAction.FlowButton or ReplyAction.FlowField;
        if (view is null)
        {
            var result = form
                ? await ReadSurfaceAsync(new { action = "interaction-flow", watch })
                : await ReadAsync(message.Id, watch);
            if (result.Interaction is not { } current) return result;
            view = current;
        }
        if (rule.Action == ReplyAction.MenuItem)
            return await ChooseMenuItemAsync(view, rule, isCurrent);
        if (form ? view.Kind != "flow" : view.Kind != "message") return Failure("interaction-none");

        var matches = view.Options.Where(option => (rule.Action switch
        {
            ReplyAction.QuickReply => option.Kind == "button",
            ReplyAction.OpenFlow => option.Kind == "flow",
            ReplyAction.FlowButton => option.Kind is "control" or "choice",
            ReplyAction.FlowField => option.Kind == "field",
            _ => false,
        }) && RuleEngine.SameLabel(option.Label, rule.Reply)).ToArray();
        if (matches.Length == 0)
            return Failure("interaction-option-missing", retry: () =>
                WithCurrentViewAsync(view, isCurrent, current => ExecuteAsync(rule, message, watch, isCurrent, current)));
        if (matches.Length != 1) return Failure("interaction-ambiguous");
        var used = await UseAsync(view, matches[0], rule.Value, isCurrent);
        if (used.State == "interaction-option-missing")
            used.Retry = () => WithCurrentViewAsync(view, isCurrent, current => ExecuteAsync(rule, message, watch, isCurrent, current));
        return used;
    }

    private async Task<PageResult> ChooseMenuItemAsync(InteractiveView view, ReplyRule rule, Func<bool> isCurrent)
    {
        if (view.Kind == "message")
        {
            var menu = await OpenMenuAsync(view, rule.Value, isCurrent);
            if (menu.Interaction is not { Kind: "menu" } opened) return menu;
            view = opened;
        }
        if (view.Kind != "menu") return Failure("interaction-none");
        var matches = view.Options.Where(option => option.Kind == "option" && RuleEngine.SameLabel(option.Label, rule.Reply)).ToArray();
        if (matches.Length == 0)
            return Failure("interaction-option-missing", retry: () =>
                WithCurrentViewAsync(view, isCurrent, current => ChooseMenuItemAsync(current, rule, isCurrent)));
        if (matches.Length != 1) return Failure("interaction-ambiguous");
        return await SelectMenuItemAsync(view, matches[0], isCurrent);
    }

    private async Task<PageResult> SelectMenuItemAsync(InteractiveView list, InteractiveOption option, Func<bool> isCurrent)
    {
        var choice = await UseAsync(list, option, "", isCurrent);
        if (choice.State == "interaction-menu-confirm-missing")
        {
            choice.Retry = async () =>
            {
                var resumed = await WaitForInteractionAsync(list.Token, new PageResult { State = "interaction-dispatched" }, 22, isCurrent);
                return resumed.State == "interaction-dispatched" ? choice : await ConfirmMenuChoiceAsync(resumed, isCurrent);
            };
            return choice;
        }
        if (choice.State == "interaction-option-missing")
        {
            choice.Retry = () => WithCurrentViewAsync(list, isCurrent, current =>
                FindSameOption(current, option) is { } available
                    ? SelectMenuItemAsync(current, available, isCurrent) : Task.FromResult(choice));
        }
        return await ConfirmMenuChoiceAsync(choice, isCurrent);
    }

    private async Task<PageResult> ConfirmMenuChoiceAsync(PageResult choice, Func<bool> isCurrent)
    {
        if (choice.State == "interaction-complete") return choice;
        if (choice.State != "interaction-confirm" || choice.Interaction is not { } confirmView)
            return choice.State == "interaction-ready" ? Failure("interaction-unconfirmed") : choice;
        var confirm = confirmView.Options.Where(option => option.Kind == "confirm").ToArray();
        if (confirm.Length != 1) return Failure("interaction-ambiguous");
        var result = await UseAsync(confirmView, confirm[0], "", isCurrent);
        if (result.State == "interaction-menu-confirm-obscured")
            result.Retry = () => WithCurrentViewAsync(confirmView, isCurrent, current =>
                ConfirmMenuChoiceAsync(new PageResult { State = "interaction-confirm", Interaction = current }, isCurrent));
        return result;
    }

    private Task<PageResult> OpenMenuAsync(InteractiveView view, string trigger, Func<bool> isCurrent)
    {
        var menus = view.Options.Where(option => RuleEngine.MenuTrigger(trigger, option)).ToArray();
        return menus.Length == 1
            ? UseAsync(view, menus[0], "", isCurrent, asMenu: true)
            : Task.FromResult(Failure(menus.Length == 0 ? "interaction-option-missing" : "interaction-ambiguous"));
    }

    public Task<PageResult> ReadTargetAsync(IncomingMessage input, Guid? watch) => input.Id.Length == 0
        ? Task.FromResult(Failure("interaction-option-missing"))
        : input.Id.StartsWith("flow:", StringComparison.Ordinal)
            ? ReadSurfaceAsync(new { action = "interaction-flow", watch })
            : ReadAsync(input.Id, watch);

    public async Task<PageResult> WaitForMessageOptionsAsync(IncomingMessage input, Guid watch, Func<bool> isCurrent)
    {
        var result = Failure("canceled");
        for (var attempt = 0; attempt < 10 && isCurrent(); attempt++)
        {
            if (attempt > 0) await Task.Delay(225);
            if (!isCurrent()) break;
            result = await ReadTargetAsync(input, watch);
            if (result.State is not ("interaction-none" or "interaction-no-options")) break;
        }
        return isCurrent() ? result : Failure("canceled");
    }

    public async Task<PageResult> ReadOptionsAsync(IncomingMessage input, Guid? watch, Func<bool> isCurrent, string menuTrigger = "", bool openForm = false)
    {
        if (!isCurrent()) return Failure("canceled");
        var result = await ReadTargetAsync(input, watch);
        if (result.Interaction is { Kind: "message" } view)
        {
            if (view.Options.Any(option => RuleEngine.MenuTrigger(menuTrigger, option)))
                return await OpenMenuAsync(view, menuTrigger, isCurrent);
        }
        var hasFlow = result.Interaction?.Options.Any(option => option.Kind == "flow") == true ||
            input.Options?.Any(option => option.Kind == "flow") == true;
        if (openForm && hasFlow)
            return await OpenReceivedFlowAsync(result, input, watch, isCurrent);
        return result;
    }

    private async Task<PageResult> OpenReceivedFlowAsync(PageResult page, IncomingMessage input, Guid? watch, Func<bool> isCurrent)
    {
        var attempts = watch is not null && !string.IsNullOrEmpty(input.Id) ? 26 : 1;
        PageResult Finish(PageResult result, int attempt)
        {
            diagnostics?.Record("flow.abrir.resultado", new { watch, target = diagnostics.Reference(input.Id), attempt, result.State });
            return result;
        }
        diagnostics?.Record("flow.abrir", new { watch, target = diagnostics.Reference(input.Id), attempts, page.State });
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            if (!isCurrent()) return Failure("canceled");
            if (page.Interaction is { Kind: "message" } view)
            {
                var openers = view.Options.Where(option => option.Kind == "flow").Take(2).ToArray();
                if (openers.Length > 1) return Finish(Failure("interaction-ambiguous"), attempt + 1);
                if (openers.Length == 1)
                {
                    var opened = await UseAsync(view, openers[0], "", isCurrent);
                    // The bridge returns this state before clicking. An uncertain click must not be repeated.
                    if (opened.State != "interaction-option-missing") return Finish(opened, attempt + 1);
                }
            }
            else if (page.State != "interaction-none") return Finish(page, attempt + 1);

            if (attempt + 1 == attempts) break;
            await Task.Delay(200);
            if (!isCurrent()) return Failure("canceled");
            page = await ReadTargetAsync(input, watch);
        }
        return Finish(Failure("interaction-flow-opener-missing"), attempts);
    }

    public async Task<PageResult> PreviewAsync(bool openControls, Func<bool> isCurrent)
    {
        var preview = await ReadSurfaceAsync(new { action = "interaction-preview" });
        if (!isCurrent() || !openControls || preview.Interaction is not null || preview.Latest is not { } message ||
            message.Options?.Any(option => option.Kind is "menu" or "flow") != true) return preview;
        var opened = await ReadOptionsAsync(message, null, isCurrent, openForm: true);
        var state = opened.State == "interaction-ready" && opened.Interaction is { Kind: "flow" } form &&
            !form.Options.Any(option => option.Field is not null) ? "interaction-flow-no-fields" : opened.State;
        return new PageResult
        {
            State = state,
            Latest = opened.Interaction is { Kind: "menu" or "flow" } view ? message with { Options = view.Options } : message,
            Interaction = opened.Interaction,
            FlowFrame = opened.FlowFrame,
        };
    }

    internal async Task<PageResult> CaptureBlockAsync(Guid token, Func<bool> isCurrent)
    {
        if (!isCurrent()) return Failure("canceled");
        var capture = await ReadSurfaceAsync(new { action = "interaction-block-test", token });
        if (!isCurrent()) return Failure("canceled");
        if (capture is not { Latest: { } message, Interaction: { Kind: "message" } view }) return capture;

        PageResult opened;
        if (view.Options.Any(option => option.Kind == "menu"))
            opened = await OpenMenuAsync(view, "", isCurrent);
        else
        {
            var openers = view.Options.Where(option => option.Kind == "flow").Take(2).ToArray();
            if (openers.Length == 0) return capture;
            if (openers.Length > 1) return Failure("interaction-ambiguous");
            opened = await UseAsync(view, openers[0], "", isCurrent);
        }
        return new PageResult
        {
            State = opened.State, Title = capture.Title,
            Latest = opened.Interaction is { } updated ? message with { Options = updated.Options } : message,
            Interaction = opened.Interaction,
        };
    }

    public async Task<PageResult> SelectAsync(InteractiveView? view, IncomingMessage input, Guid watch, string selection, Func<bool> isCurrent)
    {
        if (view is null)
        {
            var read = await ReadOptionsAsync(input, watch, isCurrent);
            if (read.Interaction is not { } current) return read;
            view = current;
        }
        if (view.Kind == "message" && view.Options.Any(option => option.Kind == "menu"))
        {
            var menu = await OpenMenuAsync(view, "", isCurrent);
            if (menu.Interaction is not { Kind: "menu" } opened) return menu;
            view = opened;
        }
        var option = RuleEngine.ResolveOption(view.Options, selection);
        if (option is null)
            return Failure("interaction-option-missing", retry: () =>
                WithCurrentViewAsync(view, isCurrent, current => SelectAsync(current, input, watch, selection, isCurrent)));
        return view.Kind == "menu" ? await SelectMenuItemAsync(view, option, isCurrent) :
            await SelectMessageOptionAsync(view, option, selection, isCurrent);
    }

    private async Task<PageResult> SelectMessageOptionAsync(InteractiveView view, InteractiveOption option, string selection, Func<bool> isCurrent)
    {
        var selected = await UseAsync(view, option, "", isCurrent);
        if (selected.State == "interaction-option-missing")
            selected.Retry = () => WithCurrentViewAsync(view, isCurrent, current =>
                FindSameOption(current, option) is { } available
                    ? SelectMessageOptionAsync(current, available, selection, isCurrent) : Task.FromResult(selected));
        if (selected.Interaction is not { Kind: "menu" } revealed || !int.TryParse(selection, out _)) return selected;
        var item = RuleEngine.ResolveOption(revealed.Options, selection);
        return item is not null
            ? await SelectMenuItemAsync(revealed, item, isCurrent)
            : Failure("interaction-option-missing");
    }

    public async Task<PageResult> ReplyToFlowAsync(InteractiveView? view, IncomingMessage input, Guid watch,
        JsonElement fields, Func<bool> isCurrent)
    {
        if (fields.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array) || !isCurrent()) return Failure("canceled");
        if (view is null)
        {
            var read = await ReadTargetAsync(input, watch);
            if (read.State == "interaction-none" && !input.Id.StartsWith("flow:", StringComparison.Ordinal))
                read = await OpenReceivedFlowAsync(read, input, watch, isCurrent);
            if (read.State == "interaction-frame" || read.Interaction is not { } current) return read;
            view = current;
        }
        if (view is { Kind: "message" })
        {
            var form = await OpenReceivedFlowAsync(new PageResult { State = "interaction-ready", Interaction = view }, input, watch, isCurrent);
            if (form.State != "interaction-ready" || form.Interaction is not { Kind: "flow" } opened) return form;
            view = opened;
        }
        if (view is not { Kind: "flow" }) return Failure("interaction-none");
        (string Name, JsonElement Value)[] answers;
        if (fields.ValueKind == JsonValueKind.Array)
        {
            var names = RuleEngine.FlowFields(view.Options).Select(group => group.Key).ToArray();
            if (fields.GetArrayLength() > names.Length) return Failure("interaction-flow-too-many-answers");
            answers = names.Zip(fields.EnumerateArray(), (name, value) => (name, value)).ToArray();
        }
        else answers = fields.EnumerateObject().Select(property => (property.Name, property.Value)).ToArray();

        diagnostics?.Record("flow.campos", new
        {
            watch, mode = fields.ValueKind.ToString(),
            available = RuleEngine.FlowFields(view.Options).Select(group => new { field = diagnostics.Reference(group.Key), type = group.First().FieldType, choices = group.Count() }).ToArray(),
            requested = answers.Select(answer => new { field = diagnostics.Reference(answer.Name), type = answer.Value.ValueKind.ToString() }).ToArray(),
        });

        foreach (var field in answers)
            if (FindField(view, field) is null) return Failure("interaction-field-error", field.Name);

        foreach (var field in answers)
        {
            var option = FindField(view, field);
            if (option is null) return Failure("interaction-field-error", field.Name);
            var value = field.Value.ValueKind == JsonValueKind.String ? field.Value.GetString()! : field.Value.GetRawText();
            var filled = await UseAsync(view, option, value, isCurrent);
            if (filled.State is not ("interaction-filled" or "interaction-ready")) return filled;
            if (filled.Interaction is { Kind: "flow" } updated) view = updated;
        }
        return await SubmitFlowAsync(view, RuleEngine.FlowAdvanceOnly(fields), isCurrent);
    }

    private async Task<PageResult> SubmitFlowAsync(InteractiveView view, bool advanceOnly, Func<bool> isCurrent)
    {
        var controls = view.Options.Where(option => option.Kind == "control" && option.FieldType is null);
        var buttons = controls.Where(option => SubmitLabels.Any(label => RuleEngine.SameLabel(label, option.Label))).ToArray();
        if (advanceOnly)
        {
            var next = buttons.Where(option => NextLabels.Any(label => RuleEngine.SameLabel(label, option.Label))).ToArray();
            if (next.Length > 0) buttons = next;
        }
        var result = buttons.Length == 1
            ? await UseAsync(view, buttons[0], "", isCurrent)
            : Failure(advanceOnly ? "interaction-next-missing" : "interaction-submit-missing");
        diagnostics?.Record("flow.avancar", new { view.Token, advanceOnly, matches = buttons.Length, result.State });
        if (buttons.Length == 0 || result.State == "interaction-option-missing")
            result.Retry = () => WithCurrentViewAsync(view, isCurrent, current => SubmitFlowAsync(current, advanceOnly, isCurrent));
        return result;
    }

    private static readonly string[] NextLabels = ["Avançar", "Continuar", "Próximo", "Próxima", "Próxima etapa", "Seguinte",
        "Next", "Next step", "Continue"];
    private static readonly string[] SubmitLabels = [..NextLabels, "Enviar", "Enviar resposta",
        "Concluir", "Confirmar", "Finalizar", "Send", "Submit", "Finish", "Done", "Confirm"];

    private static InteractiveOption? FindField(InteractiveView view, (string Name, JsonElement Value) field)
    {
        var options = view.Options.Where(option => option.Field is { } name && RuleEngine.SameLabel(name, field.Name)).ToArray();
        var value = field.Value;
        if (value.ValueKind is not (JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False))
            return null;
        if (value.ValueKind == JsonValueKind.Number && options.Length > 0 && options.All(option => option.FieldType == "radio"))
            return value.TryGetInt32(out var index) && index >= 1 && index <= options.Length ? options[index - 1] : null;
        var text = value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();
        var matches = options.Where(option => option.FieldType switch
        {
            "radio" or "select" => RuleEngine.SameLabel(option.Label, text) ||
                option.FieldValue is { } code && code == text,
            "checkbox" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            _ => text.Length <= RuleEngine.MaxReply,
        }).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    public async Task<PageResult> DismissAsync(InteractiveView surface, Func<bool> isCurrent)
    {
        for (var attempt = 0; attempt < 14 && isCurrent(); attempt++)
        {
            var result = await evaluate(new { action = "interaction-dismiss", token = surface.Token });
            if (result.State == "interaction-escape" && escape is not null && isCurrent()) await escape();
            else if (result.State != "interaction-dispatched") return result;
            await Task.Delay(80);
        }
        return Failure("interaction-unconfirmed");
    }

    private static PageResult Failure(string state, string? detail = null, Func<Task<PageResult>>? retry = null) =>
        new() { State = state, Title = detail, Retry = retry };
}
