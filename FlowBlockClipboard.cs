using System.Text.Json;

namespace WhatsBrowser;

internal static class FlowBlockClipboard
{
    private const string Format = "WhatsBrowser.Bloco.v1";
    private const int MaxPayload = 12_000_000;

    internal static void Copy(FlowStage stage)
    {
        var data = new DataObject();
        data.SetData(Format, false, LocalJson.Serialize(stage));
        Clipboard.SetDataObject(data, copy: true, retryTimes: 4, retryDelay: 50);
    }

    internal static FlowStage? Read()
    {
        if (Clipboard.GetDataObject()?.GetData(Format, autoConvert: false) is not string payload) return null;
        if (payload.Length > MaxPayload) throw new InvalidDataException("O bloco copiado é grande demais.");

        FlowStage source;
        try
        {
            source = FlowFormat.ValidateBlock(LocalJson.Deserialize<FlowStage>(payload));
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Os dados copiados não representam um bloco válido.", ex);
        }
        return source;
    }

    internal static FlowStage Duplicate(FlowStage source, IEnumerable<Guid> destinations, Point position)
    {
        var id = Guid.NewGuid();
        var available = destinations.ToHashSet();
        Guid? Map(Guid? target) => target == source.Id ? id : target is { } other && available.Contains(other) ? other : null;
        return source with
        {
            Id = id,
            X = Math.Clamp(position.X, -RuleEngine.MaxCoordinate, RuleEngine.MaxCoordinate),
            Y = Math.Clamp(position.Y, -RuleEngine.MaxCoordinate, RuleEngine.MaxCoordinate),
            Branches = source.Branches.Select(branch => branch with { NextStageId = Map(branch.NextStageId) }).ToList(),
            FullScriptTarget = Map(source.FullScriptTarget),
        };
    }
}
