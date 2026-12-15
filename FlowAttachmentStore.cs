namespace WhatsBrowser;

internal sealed class FlowAttachmentStore(string directory)
{
    private string Pathname => Path.Combine(directory, "flow-attachments.json");

    public IReadOnlyList<FlowAttachment> Remember(IEnumerable<string> selected)
    {
        var files = Read();
        var selectedPaths = selected.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (selectedPaths.Length > RuleEngine.MaxAttachments)
            throw new InvalidDataException($"Selecione até {RuleEngine.MaxAttachments} arquivos por saída.");

        var byPath = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, path) in files)
            if (!string.IsNullOrWhiteSpace(path)) byPath.TryAdd(path, id);
        var attachments = new List<FlowAttachment>();
        foreach (var path in selectedPaths)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("Um dos arquivos selecionados já não está disponível.");
            if (!byPath.TryGetValue(path, out var id))
            {
                id = Guid.NewGuid();
                files[id] = path;
            }
            attachments.Add(new FlowAttachment(id, Path.GetFileName(path)));
        }
        LocalJson.Write(Pathname, files);
        return attachments;
    }

    public string[]? Resolve(IReadOnlyList<FlowAttachment> attachments)
    {
        var files = Read();
        var paths = new List<string>();
        foreach (var attachment in attachments)
        {
            if (!files.TryGetValue(attachment.Id, out var path) || string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
                !string.Equals(Path.GetFileName(path), attachment.Name, StringComparison.Ordinal) || !File.Exists(path)) return null;
            paths.Add(path);
        }
        return paths.ToArray();
    }

    private Dictionary<Guid, string> Read() => File.Exists(Pathname)
        ? LocalJson.Read<Dictionary<Guid, string>>(Pathname, 8) ?? [] : [];
}
