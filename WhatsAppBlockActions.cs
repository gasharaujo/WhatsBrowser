using System.Diagnostics;
using System.Globalization;

namespace WhatsBrowser;

internal sealed record BlockTestTarget(Guid Token, IncomingMessage Message, InteractiveView View, string Conversation);

internal sealed class WhatsAppBlockActions(WhatsAppInteractions interactions,
    Func<string, Guid, IncomingMessage, Func<bool>, Task<PageResult>> send, Func<PageResult, string> describe,
    Func<IReadOnlyList<FlowAttachment>, Guid, IncomingMessage, Func<bool>, Task<PageResult>>? sendFiles = null)
{
    public Task<PageResult> CommandAsync(ScriptCommand command, InteractiveView? view, IncomingMessage message,
        Guid token, Func<bool> isCurrent) => command.Kind switch
    {
        "send" => send(command.Text!.Trim(), token, message, isCurrent),
        "menu" => interactions.SelectAsync(view, message, token, command.Index.ToString(CultureInfo.InvariantCulture), isCurrent),
        "flow" => interactions.ReplyToFlowAsync(view, message, token, command.Values, isCurrent),
        "sleep" => SleepAsync(command.Seconds, isCurrent),
        _ => throw new InvalidOperationException("O script retornou uma ação desconhecida."),
    };

    private static async Task<PageResult> SleepAsync(double seconds, Func<bool> isCurrent)
    {
        var duration = TimeSpan.FromSeconds(seconds);
        var elapsed = Stopwatch.StartNew();
        var interval = TimeSpan.FromMilliseconds(100);
        while (isCurrent())
        {
            var remaining = duration - elapsed.Elapsed;
            if (remaining <= TimeSpan.Zero) return new PageResult { State = "script-wait-complete" };
            await Task.Delay(remaining < interval ? remaining : interval);
        }
        return new PageResult { State = "canceled" };
    }

    internal static async Task<PageResult> RunWithRetryAsync(Func<Task<PageResult>> action, Func<bool> isCurrent, Action<string> report)
    {
        if (!isCurrent()) return new PageResult { State = "canceled" };
        var result = await action();
        if (result.Retry is not { } retry || !isCurrent()) return result;
        report("A ação falhou. Nova tentativa em 5 segundos…");
        var wait = await SleepAsync(5, isCurrent);
        if (wait.State == "canceled" || !isCurrent()) return new PageResult { State = "canceled" };
        return await retry();
    }

    public Task<PageResult> BranchAsync(ReplyRule branch, InteractiveView? view, IncomingMessage message,
        Guid token, Func<bool> isCurrent) => branch.Action switch
    {
        ReplyAction.Text => send(branch.Reply.Trim(), token, message, isCurrent),
        ReplyAction.Files => sendFiles is not null && branch.Files is { Count: > 0 } files ? sendFiles(files, token, message, isCurrent)
            : Task.FromResult(new PageResult { State = "attachment-file-missing" }),
        ReplyAction.SelectOption => interactions.SelectAsync(view, message, token, branch.Reply.Trim(), isCurrent),
        _ => interactions.ExecuteAsync(branch, message, token, isCurrent, view),
    };

    public async Task<BlockTestTarget> CaptureAsync(Func<bool> isCurrent)
    {
        var token = Guid.NewGuid();
        var capture = await interactions.CaptureBlockAsync(token, isCurrent);
        if (capture.State is not ("interaction-ready" or "interaction-no-options") ||
            capture is not { Latest: { } message, Interaction: { } view })
            throw new InvalidOperationException(describe(capture));
        return new BlockTestTarget(token, message, view, capture.Title ?? "");
    }

    public async Task<string> ExecuteTestAsync(BlockTestTarget target, FlowStep step, Func<bool> isCurrent, Action<string> report)
    {
        InteractiveView? view = target.View;
        var applied = 0;
        var lastStatus = "";
        var awaitingConfirmation = false;

        async Task ApplyAsync(string label, bool usesComposer, Func<Task<PageResult>> apply)
        {
            if (!isCurrent()) throw new InvalidOperationException("Execução interrompida.");
            if (usesComposer && view is { Kind: "menu" or "flow" })
            {
                var closed = await interactions.DismissAsync(view, isCurrent);
                if (closed.State != "interaction-complete") throw new InvalidOperationException(describe(closed));
                view = null;
            }
            report($"Executando no WhatsApp · {label}…");
            var result = await RunWithRetryAsync(apply, isCurrent, report);
            if (!isCurrent()) throw new InvalidOperationException("Execução interrompida.");
            lastStatus = describe(result);
            if (!Succeeded(result))
                throw new InvalidOperationException($"{label} · {lastStatus}");
            view = result.Interaction ?? (result.State == "interaction-complete" ? null : view);
            awaitingConfirmation |= result.State == "submitted";
            applied++;
            report($"{label} · {lastStatus}");
        }

        foreach (var command in step.Commands)
        {
            var label = command.Kind == "send" ? "Enviar mensagem" : command.Display;
            await ApplyAsync(label, command.Kind == "send", () => CommandAsync(command, view, target.Message, target.Token, isCurrent));
        }
        if (step.Branch is { } branch && NeedsWhatsApp(branch))
        {
            var label = branch.Action switch { ReplyAction.Text => "Enviar mensagem", ReplyAction.Files => "Enviar arquivos", _ => RuleEngine.OutputLabel(branch) };
            await ApplyAsync(label, branch.Action is ReplyAction.Text or ReplyAction.Files, () => BranchAsync(branch, view, target.Message, target.Token, isCurrent));
        }

        if (applied == 0) return "O bloco terminou sem ações para aplicar no WhatsApp.";
        if (awaitingConfirmation) return "Execução concluída. A confirmação de envio ainda está pendente no WhatsApp.";
        return applied == 1 ? lastStatus : $"Execução concluída. {applied} ações aplicadas no WhatsApp.";
    }

    internal static bool NeedsWhatsApp(ReplyRule rule) =>
        rule.Action switch
        {
            ReplyAction.None or ReplyAction.Script => false,
            ReplyAction.Files => rule.Files is { Count: > 0 },
            _ => !string.IsNullOrWhiteSpace(rule.Reply),
        };

    internal static bool Succeeded(PageResult result) =>
        result.State is "sent" or "submitted" or "interaction-ready" or "interaction-filled" or "interaction-complete" or "script-wait-complete";
}
