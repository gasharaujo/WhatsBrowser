using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Jint;
using Jint.Runtime;

namespace WhatsBrowser;

public enum RuleOperator { Contains, Equals, StartsWith, EndsWith, Any, Regex, HasOption }
public enum ReplyAction { Text, QuickReply, MenuItem, OpenFlow, FlowButton, FlowField, None, Script }

public sealed record InteractiveOption(string Id, string Kind, string Label);
public sealed record ReplyRule(string Name, RuleOperator Operator, string Match, string Reply, Guid? NextStageId = null,
    ReplyAction Action = ReplyAction.Text, string Value = "");

public sealed record FlowStage(Guid Id, string Name, int X, int Y, List<ReplyRule> Branches, bool ContinueWithSameInput = false)
{
    public override string ToString() => Name;
}

public sealed record FlowOpening(bool Enabled, string Text);

public sealed record ReplyFlow(int Version, Guid StartStageId, bool NormalizeInput, List<FlowStage> Stages,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] List<ReplyRule>? Rules = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] FlowOpening? Opening = null)
{
    public static ReplyFlow Empty
    {
        get
        {
            var start = new FlowStage(Guid.NewGuid(), "Entrada inicial", 70, 75, []);
            return new ReplyFlow(2, start.Id, false, [start]);
        }
    }

    public ReplyFlow Copy() => this with { Stages = Stages.Select(stage => stage with { Branches = [..stage.Branches] }).ToList() };
}

public sealed record FlowStep(FlowStage Stage, ReplyRule? Branch, FlowStage Next, string Input, string? ScriptOutput = null);

public sealed class FlowRun
{
    private static readonly JsonSerializerOptions ScriptJson = new(JsonSerializerDefaults.Web);
    private readonly ReplyFlow flow;
    private readonly Dictionary<Guid, FlowStage> stages;
    private string variables = "{}";
    public FlowStage Current { get; private set; }
    public string? OpeningMessage => flow.Opening is { Enabled: true } opening ? opening.Text.Trim() : null;

    public FlowRun(ReplyFlow flow)
    {
        this.flow = flow;
        stages = flow.Stages.ToDictionary(stage => stage.Id);
        Current = stages[flow.StartStageId];
    }

    public FlowStep Evaluate(string message, IReadOnlyList<InteractiveOption>? options = null)
        => EvaluateInput(message, flow.NormalizeInput ? RuleEngine.Preprocess(message) : message, options);

    private FlowStep EvaluateInput(string message, string input, IReadOnlyList<InteractiveOption>? options)
    {
        var branch = RuleEngine.FindMatch(Current.Branches, input, flow.NormalizeInput, options);
        var next = branch is null ? Current : stages[branch.NextStageId ?? flow.StartStageId];
        var output = branch?.Action == ReplyAction.Script ? RunScript(branch.Reply, message, input, options) : null;
        return new FlowStep(Current, branch, next, input, output);
    }

    public IEnumerable<FlowStep> ProcessMessage(string message, IReadOnlyList<InteractiveOption>? options = null)
    {
        var input = flow.NormalizeInput ? RuleEngine.Preprocess(message) : message;
        var visited = new HashSet<Guid>();
        while (visited.Add(Current.Id))
        {
            var step = EvaluateInput(message, input, options);
            yield return step;
            Current = step.Next;
            if (!step.Stage.ContinueWithSameInput || step.Branch?.NextStageId is null ||
                step.Branch.Action is ReplyAction.OpenFlow or ReplyAction.FlowButton or ReplyAction.FlowField)
                yield break;
            input = step.ScriptOutput ?? input;
        }
        throw new InvalidOperationException($"O fluxo voltou ao bloco “{Current.Name}” sem esperar uma nova mensagem. Desative o avanço imediato em um dos blocos do ciclo.");
    }

    private string? RunScript(string source, string message, string input, IReadOnlyList<InteractiveOption>? options)
    {
        try
        {
            var engine = new Engine(settings =>
            {
                settings.TimeoutInterval(TimeSpan.FromMilliseconds(300));
                settings.MaxStatements(20_000);
                settings.LimitMemory(16_000_000);
                settings.LimitRecursion(48);
                settings.DisableStringCompilation();
                settings.Constraints.RegexTimeout = TimeSpan.FromMilliseconds(50);
            });
            engine.SetValue("message", message).SetValue("input", input)
                .SetValue("optionsJson", JsonSerializer.Serialize(options ?? [], ScriptJson))
                .SetValue("variablesJson", variables);
            var result = engine.Evaluate("""
                (() => {
                    const options = JSON.parse(optionsJson);
                    const variables = JSON.parse(variablesJson);
                    const stringify = JSON.stringify;
                    const output = (function (input, message, options, variables) {
                        "use strict";
                """ + "\n" + source + "\n" + """
                    })(input, message, options, variables);
                    if (output !== undefined && typeof output !== "string")
                        throw new TypeError("Use return com um texto ou deixe sem retorno.");
                    return stringify([output ?? null, variables]);
                })()
                """).AsString();
            if (result.Length > 32_768) throw new InvalidOperationException("O script excedeu o limite de dados da sessão.");
            using var parsed = JsonDocument.Parse(result);
            var output = parsed.RootElement[0].GetString();
            if (output?.Length > RuleEngine.MaxMatch) throw new InvalidOperationException("O texto retornado pelo script é longo demais.");
            var nextVariables = parsed.RootElement[1];
            if (nextVariables.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException("As variáveis do script precisam continuar sendo um objeto.");
            variables = nextVariables.GetRawText();
            return output;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Script em “{Current.Name}”. {ex.Message}", ex);
        }
    }
}

public static class RuleEngine
{
    public const int MaxStages = 1500;
    public const int MaxBranches = 6000;
    public const int MaxBranchesPerStage = 100;
    public const int MaxCoordinate = 100_000;
    public const int MaxReply = 4096;
    public const int MaxMatch = 8192;
    public const int MaxName = 60;
    private static readonly ThreadLocal<Engine> RegexEngine = new(() => new Engine(options =>
        options.Constraints.RegexTimeout = TimeSpan.FromMilliseconds(50)));

    public static ReplyRule? FindMatch(IEnumerable<ReplyRule> rules, string message, bool preprocessTerms = false,
        IReadOnlyList<InteractiveOption>? options = null)
    {
        var text = Fold(message);
        foreach (var rule in rules)
        {
            if (!CanRunAction(rule) || options is not null && !HasControls(rule, options))
                continue;
            if (rule.Operator == RuleOperator.Any)
                return rule;
            if (rule.Operator == RuleOperator.HasOption)
            {
                if (!string.IsNullOrWhiteSpace(rule.Match) && options?.Any(item => SameLabel(item.Label, rule.Match)) == true)
                    return rule;
                continue;
            }
            if (rule.Operator == RuleOperator.Regex)
            {
                if (MatchesRegex(message, rule.Match)) return rule;
                continue;
            }

            var term = Fold(preprocessTerms ? Preprocess(rule.Match) : rule.Match);
            if (term.Length == 0)
                continue;

            var matches = rule.Operator switch
            {
                RuleOperator.Contains => text.Contains(term, StringComparison.Ordinal),
                RuleOperator.Equals => text == term,
                RuleOperator.StartsWith => text.StartsWith(term, StringComparison.Ordinal),
                RuleOperator.EndsWith => text.EndsWith(term, StringComparison.Ordinal),
                _ => false,
            };
            if (matches)
                return rule;
        }
        return null;
    }

    public static bool IsComplete(ReplyRule rule) =>
        CanRunAction(rule) &&
        (rule.Operator == RuleOperator.Any ||
         (!string.IsNullOrWhiteSpace(rule.Match) && (rule.Operator != RuleOperator.Regex || IsValidRegex(rule.Match))));

    private static bool CanRunAction(ReplyRule rule) => rule.Action == ReplyAction.None || !string.IsNullOrWhiteSpace(rule.Reply) ||
        (rule.Action == ReplyAction.Text && rule.NextStageId is not null);

    private static bool HasControls(ReplyRule rule, IReadOnlyList<InteractiveOption> options) => rule.Action switch
    {
        ReplyAction.QuickReply => options.Any(option => option.Kind == "button" && SameLabel(option.Label, rule.Reply)),
        ReplyAction.MenuItem => options.Any(option => MenuTrigger(rule, option)),
        ReplyAction.OpenFlow => options.Any(option => option.Kind == "flow" && SameLabel(option.Label, rule.Reply)),
        ReplyAction.FlowButton => options.Any(option => option.Kind is "control" or "choice" && SameLabel(option.Label, rule.Reply)),
        ReplyAction.FlowField => options.Any(option => option.Kind == "field" && SameLabel(option.Label, rule.Reply)),
        _ => true,
    };

    internal static bool MenuTrigger(ReplyRule rule, InteractiveOption option) => string.IsNullOrWhiteSpace(rule.Value)
        ? option.Kind == "menu"
        : option.Kind is "menu" or "button" && SameLabel(option.Label, rule.Value);

    internal static bool SameLabel(string left, string right) => Fold(left) == Fold(right);

    internal static string OutputLabel(ReplyRule rule) => rule.Action switch
    {
        ReplyAction.Text => rule.Reply,
        ReplyAction.QuickReply => $"Quick reply · {rule.Reply}",
        ReplyAction.MenuItem => $"Menu · {rule.Reply}",
        ReplyAction.OpenFlow => $"Abrir formulário · {rule.Reply}",
        ReplyAction.FlowButton => $"Usar controle · {rule.Reply}",
        ReplyAction.FlowField => $"Preencher · {rule.Reply}",
        ReplyAction.None => "Não enviar nada",
        ReplyAction.Script => "Executar JavaScript",
        _ => rule.Reply,
    };

    public static bool IsValidRegex(string pattern) => TryRegex("", pattern, out _);

    private static bool MatchesRegex(string text, string expression) => TryRegex(text, expression, out var matched) && matched;

    private static bool TryRegex(string text, string expression, out bool matched)
    {
        matched = false;
        if (string.IsNullOrWhiteSpace(expression)) return false;
        var literal = expression.Trim();
        var end = literal.StartsWith('/') ? literal.LastIndexOf('/') : -1;
        var pattern = end > 0 ? literal[1..end] : expression;
        var flags = end > 0 ? literal[(end + 1)..] : "";
        if (end < 1)
        {
            var legacyFlags = Regex.Match(pattern, @"^\(\?([ims]+)\)");
            if (legacyFlags.Success)
            {
                flags = new string(legacyFlags.Groups[1].Value.Distinct().ToArray());
                pattern = pattern[legacyFlags.Length..];
            }
        }
        try
        {
            var engine = RegexEngine.Value!;
            engine.SetValue("pattern", pattern).SetValue("flags", flags).SetValue("subject", text);
            matched = engine.Evaluate("new RegExp(pattern, flags).test(subject)").AsBoolean();
            return true;
        }
        catch (JavaScriptException) { return false; }
        catch (RegexMatchTimeoutException) { return false; }
    }

    public static string Preprocess(string value)
    {
        var decomposed = value.Normalize(NormalizationForm.FormD);
        var text = Regex.Replace(decomposed, "[\u0300-\u036f]", "");
        text = Regex.Replace(text, "[^a-zA-Z0-9 ]", "");
        return Regex.Replace(text, @"\s+", " ").Trim();
    }

    private static string Fold(string value)
    {
        var normalized = new StringBuilder(value.Length);
        foreach (var letter in value.Normalize(NormalizationForm.FormD).EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(letter) is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark))
                normalized.Append(Rune.ToLowerInvariant(letter));
        }
        return normalized.ToString().Trim();
    }
}

public static class FlowFormat
{
    public static ReplyFlow Load(string path)
    {
        return Upgrade(LocalJson.Read<ReplyFlow>(path, 64));
    }

    internal static ReplyFlow Upgrade(ReplyFlow? flow)
    {
        if (flow is { Version: 1, Rules: not null })
        {
            var upgraded = ReplyFlow.Empty;
            upgraded.Stages[0].Branches.AddRange(flow.Rules);
            flow = upgraded;
        }
        if (flow?.Version != 2 || flow.Stages is null || flow.Stages.Count is < 1 or > RuleEngine.MaxStages)
            throw new InvalidDataException("Selecione um fluxo WhatsBrowser válido.");
        if (flow.Opening is { } opening &&
            (opening.Text is null || opening.Text.Length > RuleEngine.MaxReply ||
             opening.Enabled && string.IsNullOrWhiteSpace(opening.Text)))
            throw new InvalidDataException("A mensagem inicial do fluxo é inválida.");
        var ids = new HashSet<Guid>();
        var branchCount = 0;
        foreach (var stage in flow.Stages)
        {
            if (stage is null || stage.Id == Guid.Empty || !ids.Add(stage.Id) || string.IsNullOrWhiteSpace(stage.Name) ||
                stage.Name.Length > RuleEngine.MaxName || Math.Abs((long)stage.X) > RuleEngine.MaxCoordinate ||
                Math.Abs((long)stage.Y) > RuleEngine.MaxCoordinate || stage.Branches is null || stage.Branches.Count > RuleEngine.MaxBranchesPerStage)
                throw new InvalidDataException("O fluxo contém uma entrada inválida.");
            branchCount += stage.Branches.Count;
        }
        if (!ids.Contains(flow.StartStageId) || branchCount > RuleEngine.MaxBranches)
            throw new InvalidDataException("O fluxo excede os limites ou falta a entrada inicial.");
        foreach (var rule in flow.Stages.SelectMany(stage => stage.Branches))
        {
            if (rule is null || rule.Name is null || rule.Match is null || rule.Reply is null || rule.Value is null ||
                !Enum.IsDefined(rule.Operator) || !Enum.IsDefined(rule.Action) || rule.Name.Length > RuleEngine.MaxName ||
                rule.Match.Length > RuleEngine.MaxMatch || rule.Reply.Length > RuleEngine.MaxReply || rule.Value.Length > RuleEngine.MaxReply ||
                (rule.NextStageId is { } target && !ids.Contains(target)))
                throw new InvalidDataException("O fluxo contém uma condição ou ligação inválida.");
        }
        return flow;
    }

    public static void Save(string path, ReplyFlow flow) => LocalJson.Write(path, flow);
}

internal static class LocalJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
    };

    public static T? Read<T>(string path, int megabytes)
    {
        using var file = File.OpenRead(path);
        if (file.Length > megabytes * 1_048_576L)
            throw new InvalidDataException($"O arquivo excede {megabytes} MB.");
        return JsonSerializer.Deserialize<T>(file, Options);
    }

    public static void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var staging = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = File.Create(staging))
                JsonSerializer.Serialize(file, value, Options);
            File.Move(staging, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(staging))
                File.Delete(staging);
        }
    }
}
