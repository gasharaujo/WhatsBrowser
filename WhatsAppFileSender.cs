using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace WhatsBrowser;

internal sealed class WhatsAppFileSender(CoreWebView2 web, Func<object, Task<PageResult>> evaluate,
    Func<string, object, Task> dispatch)
{
    public async Task<PageResult> SendAsync(string[] paths, Guid watch, string? id, Func<bool> isCurrent)
    {
        var token = Guid.NewGuid();
        var submitStarted = false;
        Task<PageResult> Call(string action) => evaluate(new { action, token });
        try
        {
            if (!isCurrent()) return Result("canceled");
            var started = await evaluate(new { action = "attachment-start", token, watch, id, files = paths.Select(Path.GetFileName).ToArray() });
            if (started.State != "attachment-menu") return started;
            var document = await WaitForControlAsync("attachment-document", 18);
            if (document.State != "click-target") return document;
            var loaded = await LoadFilesAsync(document, paths, token, isCurrent);
            if (loaded.State != "attachment-loaded") return loaded;

            var send = await WaitForControlAsync("attachment-send", 100);
            if (send.State != "click-target") return send;
            submitStarted = true;
            if (!await ClickAsync(send, isCurrent)) return Result("attachment-unconfirmed");

            var cleared = 0;
            for (var attempt = 0; attempt < 45 && isCurrent(); attempt++)
            {
                await Task.Delay(120);
                if (!isCurrent()) break;
                var checkedSend = await Call("attachment-status");
                if (checkedSend.State == "attachment-cleared")
                {
                    if (++cleared >= 6) return Result("submitted");
                }
                else if (checkedSend.State != "attachment-wait") return checkedSend;
                else cleared = 0;
            }
            return Result("attachment-unconfirmed");
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or JsonException)
        {
            return Result(submitStarted ? "attachment-unconfirmed" : "attachment-could-not-load");
        }
        finally
        {
            try { if (isCurrent()) await Call("attachment-release"); }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or JsonException) { }
        }

        async Task<PageResult> WaitForControlAsync(string action, int attempts)
        {
            for (var attempt = 0; attempt < attempts; attempt++)
            {
                if (!isCurrent()) return Result("canceled");
                var state = await Call(action);
                if (state.State != "attachment-wait") return state;
                await Task.Delay(120);
            }
            return Result(action == "attachment-document" ? "attachment-document-missing" : "attachment-preview-missing");
        }
    }

    private async Task<PageResult> LoadFilesAsync(PageResult document, string[] paths, Guid token, Func<bool> isCurrent)
    {
        if (!await ClickAsync(document, isCurrent)) return Result("canceled");
        for (var attempt = 0; attempt < 14; attempt++)
        {
            if (!isCurrent()) return Result("canceled");
            var target = await evaluate(new { action = "attachment-load-check", token });
            if (target.State == "attachment-wait")
            {
                await Task.Delay(90);
                continue;
            }
            if (target.State != "attachment-loading") return target;
            if (!target.Multiple && paths.Length > 1) return Result("attachment-multiple-unavailable");
            return await SetInputFilesAsync(token, paths, isCurrent);
        }
        return Result("attachment-chooser-unavailable");
    }

    private async Task<PageResult> SetInputFilesAsync(Guid token, string[] paths, Func<bool> isCurrent)
    {
        var expression = "(() => { const job = window[Symbol.for('WhatsBrowser.bridge')]?.attachment; " +
            $"return location.origin === 'https://web.whatsapp.com' && job?.token === '{token:D}' && job.loading && " +
            "job.input?.matches('input[type=file]') ? job.input : null; })()";
        using var response = JsonDocument.Parse(await web.CallDevToolsProtocolMethodAsync("Runtime.evaluate", JsonSerializer.Serialize(new { expression })));
        if (!response.RootElement.GetProperty("result").TryGetProperty("objectId", out var remote)) return Result("attachment-could-not-load");
        var objectId = remote.GetString();
        try
        {
            if (!isCurrent()) return Result("canceled");
            var check = await evaluate(new { action = "attachment-load-check", token });
            if (check.State != "attachment-loading") return check;
            await dispatch("DOM.setFileInputFiles", new { files = paths, objectId });
            return Result("attachment-loaded");
        }
        finally
        {
            try { await web.CallDevToolsProtocolMethodAsync("Runtime.releaseObject", JsonSerializer.Serialize(new { objectId })); }
            catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
        }
    }

    private Task<bool> ClickAsync(PageResult target, Func<bool> isCurrent) =>
        target is { X: { } x, Y: { } y } ? WhatsAppSender.ClickAsync(dispatch, x, y, isCurrent) : Task.FromResult(false);

    private static PageResult Result(string state) => new() { State = state };
}
