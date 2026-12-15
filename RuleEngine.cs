using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Jint;
using Jint.Runtime;

namespace WhatsBrowser;

public enum RuleOperator { Contains, Equals, StartsWith, EndsWith, Any, Regex, HasOption }
public enum ReplyAction { Text, QuickReply, MenuItem, OpenFlow, FlowButton, FlowField, None, Script, SelectOption, Files }
public enum PortSide { Top, Bottom, Left, Right }

public sealed record InteractiveOption(string Id, string Kind, string Label, string? Description = null,
    string? Field = null, string? FieldType = null, string? FieldValue = null);
public sealed record FlowAttachment(Guid Id, string Name);
public sealed record ReplyRule(string Name, RuleOperator Operator, string Match, string Reply, Guid? NextStageId = null,
    ReplyAction Action = ReplyAction.Text, string Value = "", PortSide OutputSide = PortSide.Bottom,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<FlowAttachment>? Files = null);

public sealed record FlowStage(Guid Id, string Name, int X, int Y, List<ReplyRule> Branches, bool ContinueWithSameInput = false,
    bool? WaitForInput = null, string PreScript = "", string? FullScript = null, Guid? FullScriptTarget = null,
    PortSide InputSide = PortSide.Top, PortSide FullScriptOutputSide = PortSide.Bottom)
{
    public override string ToString() => Name;
}

public sealed record FlowOpening(bool Enabled, string Text, bool SendWithoutConfirmation = false);

public sealed record ReplyFlow(int Version, Guid StartStageId, bool NormalizeInput, List<FlowStage> Stages,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] List<ReplyRule>? Rules = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] FlowOpening? Opening = null, bool PauseAtEnd = true)
{
    public static ReplyFlow Empty
    {
        get
        {
            var start = new FlowStage(Guid.NewGuid(), "Bloco inicial", 70, 75, [], WaitForInput: true);
            return new ReplyFlow(3, start.Id, false, [start]);
        }
    }

    public ReplyFlow Copy() => this with { Stages = Stages.Select(stage => stage with { Branches = [..stage.Branches] }).ToList() };
}

public sealed record ScriptCommand(string Kind, string? Text = null, int Index = 0, JsonElement Values = default, double Seconds = 0)
{
    public string Display => Kind switch
    {
        "send" => Text ?? "",
        "menu" => $"Selecionar opção {Index}",
        "sleep" => $"Esperar {Seconds:G} s",
        "flow" when RuleEngine.FlowAdvanceOnly(Values) => "Avançar formulário",
        "flow" when Values.ValueKind == JsonValueKind.Array => "Responder formulário por ordem",
        _ => "Responder formulário",
    };
}

public sealed record ScriptLog(string Level, string Text);

public sealed record FlowStep(FlowStage Stage, ReplyRule? Branch, FlowStage Next, string Input, string? ScriptOutput = null)
{
    public List<ScriptCommand> Commands { get; } = [];
    public bool ConsumesInput => Branch is not null || Commands.Count > 0 || Stage.PreScript.Length > 0;
}

public sealed class FlowRun
{
    private static readonly JsonSerializerOptions ScriptJson = new(JsonSerializerDefaults.Web);
    private readonly ReplyFlow flow;
    private readonly Dictionary<Guid, FlowStage> stages;
    private readonly Guid? endStageId;
    private JsonElement variables = JsonSerializer.SerializeToElement(new Dictionary<string, object>());
    public FlowStage Current { get; private set; }
    public bool IsComplete { get; private set; }
    public bool IsRangeTest => endStageId is not null;
    public bool ReachedEndBlock => IsComplete && endStageId == Current.Id;
    public string? OpeningMessage => endStageId is null && flow.Opening is { Enabled: true } opening ? opening.Text.Trim() : null;
    public bool SendOpeningImmediately => endStageId is null && flow.Opening is { Enabled: true, SendWithoutConfirmation: true };
    public bool StartsImmediately => Current.WaitForInput == false;

    public FlowRun(ReplyFlow flow, Guid? startStageId = null, Guid? endStageId = null)
    {
        this.flow = flow;
        this.endStageId = endStageId;
        stages = flow.Stages.ToDictionary(stage => stage.Id);
        Current = stages[startStageId ?? flow.StartStageId];
    }

    public FlowStep Evaluate(string message, IReadOnlyList<InteractiveOption>? options = null, List<ScriptLog>? trace = null)
        => EvaluateInput(message, Normalize(message), options, trace);

    internal string Normalize(string message) => flow.NormalizeInput ? RuleEngine.Preprocess(message) : message;

    internal FlowStep EvaluateInput(string message, string input, IReadOnlyList<InteractiveOption>? options, List<ScriptLog>? trace = null,
        bool includeLogValues = true)
    {
        var commands = new List<ScriptCommand>();
        if (Current.PreScript.Length > 0)
            input = RunScript(Current.PreScript, message, input, options, commands, trace, includeLogValues) ?? input;
        var branch = Current.FullScript is not null
            ? new ReplyRule("Script completo", RuleOperator.Any, "", "", Current.FullScriptTarget, ReplyAction.None)
            : RuleEngine.FindMatch(Current.Branches.Select(Resolve), input, flow.NormalizeInput, options);
        var next = branch is null ? Current : stages[branch.NextStageId ?? flow.StartStageId];
        var script = Current.FullScript ?? (branch?.Action == ReplyAction.Script ? branch.Reply : "");
        var output = script.Length > 0 ? RunScript(script, message, input, options, commands, trace, includeLogValues, branch?.Action == ReplyAction.Script) : null;
        var step = new FlowStep(Current, branch, next, input, output);
        step.Commands.AddRange(commands);
        return step;
    }

    private ReplyRule Resolve(ReplyRule branch) => branch with
    {
        Match = RuleEngine.Expand(branch.Match, variables),
        Reply = branch.Action == ReplyAction.Script ? branch.Reply : RuleEngine.Expand(branch.Reply, variables),
        Value = RuleEngine.Expand(branch.Value, variables),
    };

    internal bool Advance(FlowStep step)
    {
        if (step.Branch is { } branch && (step.Stage.Id == endStageId ||
            branch.NextStageId is null && (endStageId is not null || flow.PauseAtEnd)))
        {
            IsComplete = true;
            return false;
        }
        Current = step.Next;
        return step.Branch?.NextStageId is not null && (Current.WaitForInput == false ||
            Current.WaitForInput is null && step.Stage.ContinueWithSameInput &&
            step.Branch.Action is not (ReplyAction.OpenFlow or ReplyAction.FlowButton or ReplyAction.FlowField));
    }

    internal void Visit(HashSet<Guid> visited)
    {
        if (!visited.Add(Current.Id))
            throw new InvalidOperationException($"O fluxo voltou a “{Current.Name}” com a mesma entrada. Marque Esperar entrada em um dos blocos do ciclo.");
    }

    public IEnumerable<FlowStep> ProcessMessage(string message, IReadOnlyList<InteractiveOption>? options = null)
    {
        if (IsComplete) yield break;
        var input = Normalize(message);
        var visited = new HashSet<Guid>();
        while (true)
        {
            Visit(visited);
            var step = EvaluateInput(message, input, options);
            yield return step;
            if (!Advance(step)) yield break;
            input = step.ScriptOutput ?? input;
        }
    }

    private string? RunScript(string source, string message, string input, IReadOnlyList<InteractiveOption>? options,
        List<ScriptCommand> commands, List<ScriptLog>? trace, bool includeLogValues, bool legacy = false)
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
            var controls = options ?? [];
            var choiceKind = controls.Any(option => option.Kind == "option") ? "option" : "button";
            var choices = controls.Where(option => option.Kind == choiceKind)
                .Select(option => string.IsNullOrWhiteSpace(option.Description) ? new[] { option.Label } : new[] { option.Label, option.Description });
            var fields = RuleEngine.FlowFields(controls)
                .ToDictionary(group => group.Key, group => group.First().FieldType!, StringComparer.Ordinal);
            engine.SetValue("message", message).SetValue("input", input)
                .SetValue("optionsJson", legacy ? JsonSerializer.Serialize(controls, ScriptJson) : JsonSerializer.Serialize(choices))
                .SetValue("fieldsJson", JsonSerializer.Serialize(fields))
                .SetValue("captureLogs", trace is not null)
                .SetValue("includeLogValues", includeLogValues)
                .SetValue("variablesJson", variables.GetRawText());
            var result = engine.Evaluate("""
                (() => {
                    const options = JSON.parse(optionsJson);
                    const fields = JSON.parse(fieldsJson);
                    const variables = Object.assign(Object.create(null), JSON.parse(variablesJson));
                    const stringify = JSON.stringify;
                    const parse = JSON.parse;
                    const commands = [];
                    const logs = [];
                    let loggedChars = 0;
                    function format(value) {
                        if (typeof value === "string") return value;
                        if (typeof value === "bigint") return value.toString() + "n";
                        try { return stringify(value) ?? String(value); }
                        catch { return "[valor não serializável]"; }
                    }
                    function logger(level) {
                        return (...args) => {
                            if (!captureLogs || logs.length >= 150 || loggedChars >= 12000) return;
                            if (!includeLogValues) {
                                logs.push({ level, text: `${args.length}` });
                                return;
                            }
                            const text = args.map(format).join(" ").slice(0, Math.min(1000, 12000 - loggedChars));
                            loggedChars += text.length;
                            logs.push({ level, text });
                        };
                    }
                    const console = Object.freeze({ log: logger("log"), info: logger("info"), warn: logger("warn"), error: logger("error") });
                    const queue = command => {
                        if (commands.length >= 24) throw new RangeError("Limite de ações do script atingido.");
                        commands.push(command);
                    };
                    const send = text => {
                        if (typeof text !== "string" || !text.trim() || text.length > 4096) throw new TypeError("Use send com um texto de até 4096 caracteres.");
                        queue({ kind: "send", text });
                    };
                    const menu = index => {
                        if (!Number.isInteger(index) || index < 1 || index > 100) throw new TypeError("A primeira opção em menu é 1.");
                        queue({ kind: "menu", index });
                    };
                    const sleep = seconds => {
                        if (!Number.isFinite(seconds) || seconds < 0 || seconds > 4294967)
                            throw new TypeError("Use sleep com um número válido de segundos, maior ou igual a zero.");
                        queue({ kind: "sleep", seconds });
                    };
                    const flow = (...answers) => {
                        const first = answers[0];
                        const byName = answers.length === 1 && first && typeof first === "object" && !Array.isArray(first);
                        if (!byName && !answers.every(value =>
                            typeof value === "string" || typeof value === "boolean" || Number.isFinite(value)))
                            throw new TypeError('Use flow(), flow({Nome: "Ana"}) ou flow("resposta 1", "resposta 2").');
                        const values = byName ? first : answers;
                        queue({ kind: "flow", values: parse(stringify(values)) });
                    };
                    const setvar = (name, value) => {
                        if (typeof name !== "string" || !/^[A-Za-z_$][\w$]{0,59}$/.test(name)) throw new TypeError("Nome de variável inválido.");
                        variables[name] = value;
                    };
                    let output, error;
                    try {
                        output = (function (Message, options, fields, send, menu, munu, flow, sleep, setvar, input, message, variables, console) {
                            "use strict";
                """ + "\n" + source + "\n" + """
                        })(message, options, fields, send, menu, menu, flow, sleep, setvar, input, message, variables, console);
                        if (output !== undefined && typeof output !== "string")
                            throw new TypeError("Use return com um texto ou deixe sem retorno.");
                        output = stringify([output ?? null, variables, commands]);
                    } catch (reason) {
                        output = null;
                        error = String(reason).slice(0, 1800);
                    }
                    return stringify([output ?? null, logs, error ?? null]);
                })()
                """).AsString();
            using var envelope = JsonDocument.Parse(result);
            if (trace is not null) trace.AddRange(envelope.RootElement[1].Deserialize<List<ScriptLog>>(ScriptJson)!);
            if (envelope.RootElement[2].GetString() is { } error) throw new InvalidOperationException(error);
            var outputData = envelope.RootElement[0].GetString()!;
            if (outputData.Length > 32_768) throw new InvalidOperationException("O script excedeu o limite de dados da sessão.");
            using var parsed = JsonDocument.Parse(outputData);
            var output = parsed.RootElement[0].GetString();
            if (output?.Length > RuleEngine.MaxMatch) throw new InvalidOperationException("O texto retornado pelo script é longo demais.");
            var nextVariables = parsed.RootElement[1];
            if (nextVariables.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException("As variáveis do script precisam continuar sendo um objeto.");
            var scriptCommands = parsed.RootElement[2].Deserialize<List<ScriptCommand>>(ScriptJson)!;
            commands.AddRange(scriptCommands);
            variables = nextVariables.Clone();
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
    internal const int MaxAttachments = 100;
    public const int MaxStages = 1500;
    public const int MaxBranches = 6000;
    public const int MaxBranchesPerStage = 100;
    public const int MaxCoordinate = 100_000;
    public const int MaxReply = 4096;
    public const int MaxScript = 24_000;
    public const int MaxMatch = 8192;
    public const int MaxName = 60;
    private static readonly ThreadLocal<Engine> RegexEngine = new(() => new Engine(options =>
        options.Constraints.RegexTimeout = TimeSpan.FromMilliseconds(50)));
    private static readonly Regex Template = new(@"\{\{\s*(?<name>[A-Za-z_$][\w$]*)(?<path>(?:\s*\[[^\[\]\r\n]+\])*)\s*\}\}", RegexOptions.NonBacktracking);
    private static readonly Regex Property = new(@"\[([^\[\]]+)\]", RegexOptions.NonBacktracking);

    internal static string Expand(string text, JsonElement variables) => Template.Replace(text, match =>
    {
        if (!variables.TryGetProperty(match.Groups["name"].Value, out var value)) return "";
        foreach (Match index in Property.Matches(match.Groups["path"].Value))
        {
            var property = index.Groups[1].Value.Trim();
            if (property.Length >= 2 && property[0] is '\'' or '"' && property[0] == property[^1]) property = property[1..^1];
            if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property, out var next))
                value = next;
            else if (value.ValueKind == JsonValueKind.Array && int.TryParse(property, out var number) && number >= 0 && number < value.GetArrayLength())
                value = value[number];
            else return "";
        }
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? "",
            JsonValueKind.Null => "",
            _ => value.GetRawText(),
        };
    });

    internal static bool IsRegexTemplate(string text) => Template.IsMatch(text);

    internal static IEnumerable<InteractiveOption> SelectableOptions(IEnumerable<InteractiveOption> options) =>
        options.Where(option => option.Kind is "button" or "option" or "flow" or "control" or "choice");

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
         (!string.IsNullOrWhiteSpace(rule.Match) && (rule.Operator != RuleOperator.Regex || IsRegexTemplate(rule.Match) || IsValidRegex(rule.Match))));

    private static bool CanRunAction(ReplyRule rule) => rule.Action switch
    {
        ReplyAction.None => true,
        ReplyAction.Files => rule.Files is { Count: > 0 },
        ReplyAction.Text => !string.IsNullOrWhiteSpace(rule.Reply) || rule.NextStageId is not null,
        _ => !string.IsNullOrWhiteSpace(rule.Reply),
    };

    private static bool HasControls(ReplyRule rule, IReadOnlyList<InteractiveOption> options) => rule.Action switch
    {
        ReplyAction.QuickReply => options.Any(option => option.Kind == "button" && SameLabel(option.Label, rule.Reply)),
        ReplyAction.MenuItem => options.Any(option => MenuTrigger(rule.Value, option) ||
            option.Kind == "option" && SameLabel(option.Label, rule.Reply)),
        ReplyAction.OpenFlow => options.Any(option => option.Kind == "flow" && SameLabel(option.Label, rule.Reply)),
        ReplyAction.FlowButton => options.Any(option => option.Kind is "control" or "choice" && SameLabel(option.Label, rule.Reply)),
        ReplyAction.FlowField => options.Any(option => option.Kind == "field" && SameLabel(option.Label, rule.Reply)),
        ReplyAction.SelectOption => options.Any(option => option.Kind == "menu") || ResolveOption(options, rule.Reply) is not null,
        _ => true,
    };

    internal static InteractiveOption? ResolveOption(IEnumerable<InteractiveOption> options, string target)
    {
        var items = SelectableOptions(options).ToArray();
        if (int.TryParse(target, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index))
            return index > 0 && index <= items.Length ? items[index - 1] : null;
        var matches = items.Where(option => SameLabel(option.Label, target)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    internal static bool MenuTrigger(string trigger, InteractiveOption option) => string.IsNullOrWhiteSpace(trigger)
        ? option.Kind == "menu"
        : option.Kind is "menu" or "button" && SameLabel(option.Label, trigger);

    internal static bool SameLabel(string left, string right) => Fold(left) == Fold(right);

    internal static bool FlowAdvanceOnly(JsonElement values) =>
        values.ValueKind == JsonValueKind.Array && values.GetArrayLength() == 0;

    internal static IEnumerable<IGrouping<string, InteractiveOption>> FlowFields(IEnumerable<InteractiveOption> options) =>
        options.Where(option => option.Field is not null && option.FieldType is not null)
            .GroupBy(option => option.Field!, StringComparer.Ordinal);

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
        ReplyAction.SelectOption => $"Selecionar opção · {rule.Reply}",
        ReplyAction.Files => rule.Files is { Count: > 0 } files
            ? $"Enviar {files.Count} arquivo(s) · {string.Join(", ", files.Select(file => file.Name))}" : "Nenhum arquivo selecionado",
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
        if (flow?.Version is not (2 or 3) || flow.Stages is null || flow.Stages.Count is < 1 or > RuleEngine.MaxStages)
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
                Math.Abs((long)stage.Y) > RuleEngine.MaxCoordinate || stage.Branches is null || stage.Branches.Count > RuleEngine.MaxBranchesPerStage ||
                stage.PreScript is null || stage.PreScript.Length > RuleEngine.MaxScript || stage.FullScript?.Length > RuleEngine.MaxScript ||
                !Enum.IsDefined(stage.InputSide) || !Enum.IsDefined(stage.FullScriptOutputSide))
                throw new InvalidDataException("O fluxo contém uma entrada inválida.");
            branchCount += stage.Branches.Count;
        }
        if (!ids.Contains(flow.StartStageId) || branchCount > RuleEngine.MaxBranches)
            throw new InvalidDataException("O fluxo excede os limites ou falta a entrada inicial.");
        if (flow.Stages.Any(stage => stage.FullScriptTarget is { } target && !ids.Contains(target)))
            throw new InvalidDataException("O destino de um script completo não existe no fluxo.");
        foreach (var rule in flow.Stages.SelectMany(stage => stage.Branches))
        {
            if (rule is null || rule.Name is null || rule.Match is null || rule.Reply is null || rule.Value is null ||
                !Enum.IsDefined(rule.Operator) || !Enum.IsDefined(rule.Action) || !Enum.IsDefined(rule.OutputSide) || rule.Name.Length > RuleEngine.MaxName ||
                rule.Match.Length > RuleEngine.MaxMatch || rule.Reply.Length > RuleEngine.MaxReply || rule.Value.Length > RuleEngine.MaxReply ||
                (rule.NextStageId is { } target && !ids.Contains(target)))
                throw new InvalidDataException("O fluxo contém uma condição ou ligação inválida.");
            if (rule.Files is { } files && (files.Count > RuleEngine.MaxAttachments ||
                files.Any(file => file is null || file.Id == Guid.Empty || file.Name is not { Length: > 0 and <= 255 } ||
                    file.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) || files.Select(file => file.Id).Distinct().Count() != files.Count))
                throw new InvalidDataException("A lista de arquivos da saída é inválida.");
        }
        return flow with { Version = 3 };
    }

    public static void Save(string path, ReplyFlow flow) => LocalJson.Write(path, flow);

    internal static FlowStage ValidateBlock(FlowStage? source)
    {
        if (source?.Branches is null || source.Branches.Count > RuleEngine.MaxBranchesPerStage ||
            source.Branches.Any(branch => branch is null))
            throw new InvalidDataException("Os dados não representam um bloco válido.");
        var stages = new List<FlowStage> { source };
        foreach (var id in source.Branches.Select(branch => branch.NextStageId).Append(source.FullScriptTarget).Distinct())
            if (id is { } target && target != source.Id) stages.Add(new FlowStage(target, "Destino", 0, 0, []));
        Upgrade(new ReplyFlow(3, source.Id, false, stages));
        return source;
    }
}

internal static class LocalJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? Deserialize<T>(string value) => JsonSerializer.Deserialize<T>(value, Options);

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
