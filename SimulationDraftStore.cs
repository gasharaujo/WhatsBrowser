namespace WhatsBrowser;

internal sealed class SimulationDraftStore : IDisposable
{
    private readonly string path;
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 400 };
    private bool dirty;

    internal FlowStage? Current { get; private set; }
    internal string? Error { get; private set; }
    internal event Action<string?>? ErrorChanged;

    internal SimulationDraftStore(string directory)
    {
        path = Path.Combine(directory, "bloco-de-teste.json");
        timer.Tick += (_, _) => Flush();
        try
        {
            if (File.Exists(path)) Current = FlowFormat.ValidateBlock(LocalJson.Read<FlowStage>(path, 16));
        }
        catch (Exception)
        {
            Error = "Não foi possível abrir o bloco de teste salvo.";
        }
    }

    internal void Update(FlowStage draft)
    {
        Current = draft;
        dirty = true;
        timer.Stop();
        timer.Start();
    }

    internal void Flush()
    {
        timer.Stop();
        if (!dirty || Current is null) return;
        string? error = null;
        try
        {
            LocalJson.Write(path, FlowFormat.ValidateBlock(Current));
            dirty = false;
        }
        catch (Exception)
        {
            error = "Não foi possível salvar o bloco de teste no disco.";
        }
        if (Error == error) return;
        Error = error;
        ErrorChanged?.Invoke(error);
    }

    public void Dispose()
    {
        Flush();
        timer.Dispose();
    }
}
