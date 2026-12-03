using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WhatsBrowser;

internal sealed class AutomationDiagnostics(string directory)
{
    private const int MaxCharacters = 1_200_000;
    private const int MaxEntries = 3000;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly string Version = typeof(AutomationDiagnostics).Assembly.GetName().Version!.ToString(3);
    private readonly string path = Path.Combine(directory, "diagnostico-v1.jsonl");
    private readonly byte[] salt = RandomNumberGenerator.GetBytes(32);
    private readonly Guid recording = Guid.NewGuid();
    private readonly Queue<string> entries = [];
    private int sequence;
    private int characters;
    private bool dirty;
    private bool loaded;
    private string? lastIdlePoll;

    public event EventHandler? Changed;
    public bool SaveFailed { get; private set; }

    public void Record(string name, object? data = null)
    {
        Load();
        Remember(JsonSerializer.Serialize(new { time = DateTimeOffset.Now, version = Version, recording, sequence = ++sequence, @event = name, data }, Json));
        dirty = true;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Error(string operation, Exception error) => Record("erro", new
    {
        operation, type = error.GetType().Name, error.HResult, inner = error.InnerException?.GetType().Name,
    });

    public string? Reference(string? value) => string.IsNullOrEmpty(value) ? null :
        Convert.ToHexString(HMACSHA256.HashData(salt, Encoding.UTF8.GetBytes(value)).AsSpan(0, 8));

    public object Message(IncomingMessage value) => new
    {
        id = Reference(value.Id), formScreen = value.Id.StartsWith("flow:", StringComparison.Ordinal),
        length = value.Text.Length, options = value.Options?.Take(24).Select(Option).ToArray(),
    };

    public object Option(InteractiveOption value) => new
    {
        value.Kind, value.FieldType, label = Reference(value.Label), labelLength = value.Label.Length,
        field = Reference(value.Field), descriptionLength = value.Description?.Length ?? 0,
    };

    public object? View(InteractiveView? value) => value is null ? null : new
    {
        value.Token, value.Kind, signature = Reference(value.Signature), frame = Reference(value.FrameSignature),
        titleLength = value.Title.Length, options = value.Options.Take(24).Select(Option).ToArray(),
    };

    public static object Command(ScriptCommand command) => new
    {
        command.Kind,
        index = command.Kind == "menu" ? command.Index : (int?)null,
        seconds = command.Kind == "sleep" ? command.Seconds : (double?)null,
        textLength = command.Text?.Length,
        formArgument = command.Kind == "flow" ? command.Values.ValueKind.ToString() : null,
        formArgumentCount = command.Values.ValueKind switch
        {
            JsonValueKind.Array => command.Values.GetArrayLength(),
            JsonValueKind.Object => command.Values.EnumerateObject().Count(),
            _ => (int?)null,
        },
    };

    public void Bridge(JsonElement request, string action, PageResult page, double elapsedMs)
    {
        string? Value(string key) => request.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        if (action == "diagnostic-probe") return;
        var token = Value("token");
        if (action == "watch-poll" && page is { Rebase: false, FlowFrame: null } && page.Fresh is null or { Count: 0 })
        {
            var idle = token + " " + page.State;
            if (idle == lastIdlePoll) return;
            lastIdlePoll = idle;
        }
        else lastIdlePoll = null;

        var picked = request.TryGetProperty("option", out var option) && option.ValueKind == JsonValueKind.Object
            ? option.Deserialize<InteractiveOption>(Json) : null;
        Record("web.resposta", new
        {
            action, token, watch = Value("watch"), target = Reference(Value("id")), page.State,
            ms = (int)elapsedMs, page.Rebase, selected = picked is null ? null : Option(picked),
            latest = action == "watch-poll" ? null : page.Latest is { } message ? Message(message) : null,
            fresh = page.Fresh?.Take(16).Select(Message).ToArray(), freshCount = page.Fresh?.Count,
            view = View(page.Interaction), framePath = page.FlowFrame?.Path,
            frameType = page.FlowFrame is { } frame ? FrameType(frame) : null,
            clickCoordinates = page.X.HasValue && page.Y.HasValue,
        });
    }

    public static string FrameType(FlowFrameLocation frame) => frame.Origin == "null" ? "opaque" : "https";

    public string Recent()
    {
        Load();
        return string.Join(Environment.NewLine, entries.TakeLast(150).Select(line =>
        {
            using var parsed = JsonDocument.Parse(line);
            var root = parsed.RootElement;
            var data = root.GetProperty("data");
            var summary = data.ValueKind == JsonValueKind.Object
                ? string.Join(" · ", data.EnumerateObject().Where(item => item.Name is "action" or "state" or "reason" or "stage" or "type" or "ms")
                    .Select(item => item.Name == "ms" ? $"{item.Value} ms" : item.Value.ToString())) : "";
            return $"{root.GetProperty("time").GetDateTimeOffset():HH:mm:ss.fff}  {root.GetProperty("event").GetString()}  {summary}";
        }));
    }

    public string Report()
    {
        Load();
        return "{\"format\":\"whatsbrowser-diagnostic-v1\",\"events\":[\n" + string.Join(",\n", entries) + "\n]}\n";
    }

    public void Save()
    {
        if (!dirty) return;
        try
        {
            Directory.CreateDirectory(directory);
            var temp = path + ".tmp";
            File.WriteAllLines(temp, entries);
            File.Move(temp, path, overwrite: true);
            dirty = SaveFailed = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SaveFailed = true; }
    }

    private void Load()
    {
        if (loaded) return;
        loaded = true;
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 5 * MaxCharacters) return;
            foreach (var line in File.ReadLines(path))
            {
                try
                {
                    using var parsed = JsonDocument.Parse(line);
                    var root = parsed.RootElement;
                    if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("event", out var name) && name.ValueKind == JsonValueKind.String &&
                        root.TryGetProperty("time", out var time) && time.ValueKind == JsonValueKind.String && time.TryGetDateTimeOffset(out _) &&
                        root.TryGetProperty("data", out _)) Remember(line);
                }
                catch (JsonException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SaveFailed = true; }
    }

    private void Remember(string line)
    {
        if (line.Length > MaxCharacters / 4) return;
        while (entries.Count >= MaxEntries || characters + line.Length > MaxCharacters)
            characters -= entries.Dequeue().Length;
        entries.Enqueue(line);
        characters += line.Length;
    }
}
