namespace WhatsBrowser;

internal sealed class WhatsAppInteractions(Func<object, Task<PageResult>> evaluate)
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
        if (form ? view.Kind != "flow" : view.Kind != "message") return Failure("interaction-none");

        if (rule.Action == ReplyAction.MenuItem)
            return await ChooseMenuItemAsync(view, rule, isCurrent);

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
        var menus = view.Options.Where(option => RuleEngine.MenuTrigger(rule, option)).ToArray();
        if (menus.Length != 1) return Failure(menus.Length == 0 ? "interaction-option-missing" : "interaction-ambiguous");
        var menu = await UseAsync(view, menus[0], "", isCurrent, asMenu: true);
        if (menu.Interaction is not { Kind: "menu" } list) return menu;
        var matches = list.Options.Where(option => option.Kind == "option" && RuleEngine.SameLabel(option.Label, rule.Reply)).ToArray();
        if (matches.Length != 1) return Failure(matches.Length == 0 ? "interaction-option-missing" : "interaction-ambiguous");
        var choice = await UseAsync(list, matches[0], "", isCurrent);
        if (choice.State == "interaction-complete") return choice;
        if (choice.State != "interaction-confirm" || choice.Interaction is not { } confirmView)
            return choice.State == "interaction-ready" ? Failure("interaction-unconfirmed") : choice;
        var confirm = confirmView.Options.Where(option => option.Kind == "confirm").ToArray();
        if (confirm.Length != 1) return Failure("interaction-ambiguous");
        return await UseAsync(confirmView, confirm[0], "", isCurrent);
    }

    private static PageResult Failure(string state) => new() { State = state };
}
