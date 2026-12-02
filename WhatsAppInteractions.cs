using System.Text.Json;

namespace WhatsBrowser;

internal sealed class WhatsAppInteractions(Func<object, Task<PageResult>> evaluate, Func<Task>? escape = null)
{
    public Task<PageResult> ReadAsync(string? messageId = null, Guid? watch = null) =>
        evaluate(new { action = "interaction-read", token = Guid.NewGuid(), id = messageId, watch });

    public async Task<PageResult> UseAsync(InteractiveView view, InteractiveOption option, string value, Func<bool> isCurrent, bool asMenu = false)
    {
        if (!isCurrent()) return Failure("canceled");
        var result = await evaluate(new { action = "interaction-pick", token = view.Token, option, value, asMenu });
        for (var attempt = 0; attempt < 22 && result.State is "interaction-opening" or "interaction-dispatched"; attempt++)
        {
            await Task.Delay(90);
            if (!isCurrent()) return Failure("canceled");
            result = await evaluate(new { action = "interaction-status", token = view.Token });
        }
        return result.State is "interaction-opening" or "interaction-dispatched" ? Failure("interaction-unconfirmed") : result;
    }

    public async Task<PageResult> ExecuteAsync(ReplyRule rule, IncomingMessage message, Guid watch, Func<bool> isCurrent)
    {
        if (!isCurrent()) return Failure("canceled");
        var form = rule.Action is ReplyAction.FlowButton or ReplyAction.FlowField;
        var result = form
            ? await evaluate(new { action = "interaction-flow", watch })
            : await ReadAsync(message.Id, watch);
        if (result.Interaction is not { } view) return result;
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
        if (matches.Length != 1) return Failure(matches.Length == 0 ? "interaction-option-missing" : "interaction-ambiguous");
        return await UseAsync(view, matches[0], rule.Value, isCurrent);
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
        if (matches.Length != 1) return Failure(matches.Length == 0 ? "interaction-option-missing" : "interaction-ambiguous");
        return await SelectMenuItemAsync(view, matches[0], isCurrent);
    }

    private async Task<PageResult> SelectMenuItemAsync(InteractiveView list, InteractiveOption option, Func<bool> isCurrent)
    {
        var choice = await UseAsync(list, option, "", isCurrent);
        if (choice.State == "interaction-complete") return choice;
        if (choice.State != "interaction-confirm" || choice.Interaction is not { } confirmView)
            return choice.State == "interaction-ready" ? Failure("interaction-unconfirmed") : choice;
        var confirm = confirmView.Options.Where(option => option.Kind == "confirm").ToArray();
        if (confirm.Length != 1) return Failure("interaction-ambiguous");
        return await UseAsync(confirmView, confirm[0], "", isCurrent);
    }

    private Task<PageResult> OpenMenuAsync(InteractiveView view, string trigger, Func<bool> isCurrent)
    {
        var menus = view.Options.Where(option => RuleEngine.MenuTrigger(trigger, option)).ToArray();
        return menus.Length == 1
            ? UseAsync(view, menus[0], "", isCurrent, asMenu: true)
            : Task.FromResult(Failure(menus.Length == 0 ? "interaction-option-missing" : "interaction-ambiguous"));
    }

    public Task<PageResult> ReadTargetAsync(IncomingMessage input, Guid watch) => input.Id.Length == 0
        ? Task.FromResult(Failure("interaction-option-missing"))
        : input.Id.StartsWith("flow:", StringComparison.Ordinal)
            ? evaluate(new { action = "interaction-flow", watch })
            : ReadAsync(input.Id, watch);

    public async Task<PageResult> ReadOptionsAsync(IncomingMessage input, Guid watch, Func<bool> isCurrent, string menuTrigger = "")
    {
        if (!isCurrent()) return Failure("canceled");
        var result = await ReadTargetAsync(input, watch);
        if (result.Interaction is { Kind: "message" } view && view.Options.Any(option => RuleEngine.MenuTrigger(menuTrigger, option)))
            return await OpenMenuAsync(view, menuTrigger, isCurrent);
        return result;
    }

    public async Task<PageResult> SelectAsync(InteractiveView? view, IncomingMessage input, Guid watch, string selection, Func<bool> isCurrent)
    {
        view ??= (await ReadOptionsAsync(input, watch, isCurrent)).Interaction;
        if (view is null) return Failure("interaction-none");
        if (view.Kind == "message" && view.Options.Any(option => option.Kind == "menu"))
        {
            var menu = await OpenMenuAsync(view, "", isCurrent);
            if (menu.Interaction is not { Kind: "menu" } opened) return menu;
            view = opened;
        }
        var option = RuleEngine.ResolveOption(view.Options, selection);
        if (option is null) return Failure("interaction-option-missing");
        if (view.Kind == "menu") return await SelectMenuItemAsync(view, option, isCurrent);
        var selected = await UseAsync(view, option, "", isCurrent);
        if (selected.Interaction is not { Kind: "menu" } revealed || !int.TryParse(selection, out _)) return selected;
        var item = RuleEngine.ResolveOption(revealed.Options, selection);
        return item is not null
            ? await SelectMenuItemAsync(revealed, item, isCurrent)
            : Failure("interaction-option-missing");
    }

    public async Task<PageResult> ReplyToFlowAsync(InteractiveView? view, IncomingMessage input, Guid watch,
        JsonElement fields, Func<bool> isCurrent)
    {
        if (fields.ValueKind != JsonValueKind.Object || !isCurrent()) return Failure("canceled");
        view ??= (await ReadTargetAsync(input, watch)).Interaction;
        if (view is { Kind: "message" })
        {
            var openers = view.Options.Where(option => option.Kind == "flow").Take(2).ToArray();
            if (openers.Length != 1) return Failure(openers.Length == 0 ? "interaction-option-missing" : "interaction-ambiguous");
            var form = await UseAsync(view, openers[0], "", isCurrent);
            if (form.Interaction is not { Kind: "flow" } opened) return form;
            view = opened;
        }
        if (view is not { Kind: "flow" }) return Failure("interaction-none");
        foreach (var field in fields.EnumerateObject())
            if (FindField(view, field) is null) return Failure("interaction-field-error", field.Name);

        foreach (var field in fields.EnumerateObject())
        {
            var option = FindField(view, field);
            if (option is null) return Failure("interaction-field-error", field.Name);
            var value = field.Value.ValueKind == JsonValueKind.String ? field.Value.GetString()! : field.Value.GetRawText();
            var filled = await UseAsync(view, option, value, isCurrent);
            if (filled.State is not ("interaction-filled" or "interaction-ready")) return filled;
            if (filled.Interaction is { Kind: "flow" } updated) view = updated;
        }
        var submit = view.Options.Where(option => option.Kind == "control" && option.FieldType is null &&
            SubmitLabels.Any(label => RuleEngine.SameLabel(label, option.Label))).Take(2).ToArray();
        return submit.Length == 1
            ? await UseAsync(view, submit[0], "", isCurrent)
            : Failure("interaction-submit-missing");
    }

    private static readonly string[] SubmitLabels = ["Avançar", "Continuar", "Próximo", "Enviar", "Enviar resposta",
        "Concluir", "Confirmar", "Finalizar", "Next", "Continue", "Send", "Submit", "Finish", "Done", "Confirm"];

    private static InteractiveOption? FindField(InteractiveView view, JsonProperty field)
    {
        var options = view.Options.Where(option => option.Field is { } name && RuleEngine.SameLabel(name, field.Name));
        var value = field.Value;
        if (value.ValueKind is not (JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False))
            return null;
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

    public async Task<PageResult> DismissMenuAsync(InteractiveView menu, Func<bool> isCurrent)
    {
        for (var attempt = 0; attempt < 14 && isCurrent(); attempt++)
        {
            var result = await evaluate(new { action = "interaction-dismiss", token = menu.Token });
            if (result.State == "interaction-escape" && escape is not null && isCurrent()) await escape();
            else if (result.State != "interaction-dispatched") return result;
            await Task.Delay(80);
        }
        return Failure("interaction-unconfirmed");
    }

    private static PageResult Failure(string state, string? detail = null) => new() { State = state, Title = detail };
}
