using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace WhatsBrowser;

internal sealed class WhatsAppFlowFrames(string script)
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private readonly HashSet<CoreWebView2Frame> frames = [];

    public void Attach(CoreWebView2 core) => core.FrameCreated += TrackFrame;

    private void TrackFrame(object? sender, CoreWebView2FrameCreatedEventArgs args)
    {
        var frame = args.Frame;
        frames.Add(frame);
        frame.FrameCreated += TrackFrame;
        frame.Destroyed += (_, _) => frames.Remove(frame);
    }

    public async Task<PageResult> ReadAsync(PageResult page)
    {
        if (page is not { FlowFrame: { } target, Interaction: { Kind: "flow" } view }) return page;
        var content = await QueryAsync(target);
        return content is null ? page : WithContents(page, view, content);
    }

    public async Task<PageResult> UseAsync(InteractiveView view, InteractiveOption option, string value,
        Func<object, Task<PageResult>> evaluate, Func<bool> isCurrent)
    {
        var request = new { action = "interaction-frame-target", token = view.Token };
        var current = await evaluate(request);
        if (!isCurrent()) return new PageResult { State = "canceled" };
        if (current.FlowFrame is not { } target) return new PageResult { State = "interaction-frame-changed" };
        var picked = await QueryAsync(target, view.FrameSignature, option, value);
        if (picked is null) return new PageResult { State = "interaction-unconfirmed" };
        if (picked.State != "interaction-dispatched") return WithContents(current, view, picked);

        for (var attempt = 0; attempt < 22; attempt++)
        {
            await Task.Delay(90);
            if (!isCurrent()) return new PageResult { State = "canceled" };
            current = await evaluate(request);
            if (current.State is "interaction-complete" or "chat-changed") return current;
            if (current.State == "interaction-ready" && current.Interaction is { Kind: "flow" }) return current;
            if (current.FlowFrame is not { } next) continue;
            var updated = await QueryAsync(next);
            if (updated is not null && updated.Signature != view.FrameSignature)
                return WithContents(current, current.Interaction ?? view, updated);
        }
        return new PageResult { State = "interaction-unconfirmed" };
    }

    private async Task<FrameContent?> QueryAsync(FlowFrameLocation target, string? signature = null,
        InteractiveOption? option = null, string? value = null)
    {
        if (target.Path is not { Length: > 0 } || target.Origin != "null" &&
            (!Uri.TryCreate(target.Origin, UriKind.Absolute, out var origin) || origin.Scheme != "https"))
            return null;

        var action = option is null ? "interaction-frame-controls" : "interaction-frame-pick";
        var request = JsonSerializer.Serialize(new { action, target.Path, target.Origin, signature, option, value }, WebJson);
        var pending = frames.ToArray().Select(frame => EvaluateAsync(frame, request)).ToList();
        while (pending.Count > 0)
        {
            var completed = await Task.WhenAny(pending);
            pending.Remove(completed);
            if (await completed is { } result) return result;
        }
        return null;
    }

    private static PageResult WithContents(PageResult page, InteractiveView view, FrameContent content) => new()
    {
        State = content.State,
        Title = page.Title,
        Latest = page.Latest is { } message ? message with { Options = content.Options } : null,
        Interaction = view with { Options = content.Options, Title = string.IsNullOrWhiteSpace(content.Title) ? view.Title : content.Title,
            FrameSignature = content.Signature },
    };

    private async Task<FrameContent?> EvaluateAsync(CoreWebView2Frame frame, string request)
    {
        try
        {
            if (frame.IsDestroyed() != 0) return null;
            var json = await frame.ExecuteScriptAsync($"{script}({request})").WaitAsync(TimeSpan.FromMilliseconds(950));
            return JsonSerializer.Deserialize<FrameContent>(json, WebJson);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or TimeoutException or JsonException)
        {
            return null;
        }
    }

    private sealed record FrameContent(string State, string Title, string Signature, List<InteractiveOption> Options);
}
