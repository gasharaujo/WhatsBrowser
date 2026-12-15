namespace WhatsBrowser;

internal sealed class FlowTester : Form
{
    private readonly TextBox input = new()
    {
        Dock = DockStyle.Fill, AcceptsReturn = true, Multiline = true, ScrollBars = ScrollBars.Vertical,
        MaxLength = 1_000_000, AccessibleName = "Mensagens de entrada",
    };
    private readonly DataGridView results = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, RowHeadersVisible = false,
        BackgroundColor = Color.White, AccessibleName = "Resultados do fluxo",
    };
    private readonly Label status = new() { AutoSize = true, ForeColor = Ui.Muted, Margin = new Padding(6, 10, 0, 0) };
    private readonly Button runButton = Ui.Button("Executar mensagens", primary: true);
    private readonly ReplyFlow flow;
    private readonly ComboBox start = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Bloco inicial do teste" };
    private readonly ComboBox end = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Bloco final do teste" };
    private FlowRun run;
    private bool pendingStart;
    public (Guid Start, Guid End)? Interval => start.SelectedItem is FlowStage first && end.SelectedItem is FlowStage last ? (first.Id, last.Id) : null;

    public FlowTester(ReplyFlow flow, Guid? initialStage = null, bool allowLive = false)
    {
        this.flow = flow;
        if (initialStage is { } id)
        {
            start.Items.AddRange(flow.Stages.Cast<object>().ToArray());
            end.Items.AddRange(flow.Stages.Cast<object>().ToArray());
            start.SelectedItem = end.SelectedItem = flow.Stages.First(stage => stage.Id == id);
        }
        run = NewRun();
        Text = initialStage is null ? "Testar fluxo" : "Testar trecho do fluxo";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(920, 620);
        MinimumSize = new Size(620, 450);
        BackColor = Color.White;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(12) };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, initialStage is null ? 0 : 42));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 118));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        if (initialStage is not null)
        {
            var interval = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1 };
            for (var i = 0; i < 2; i++)
            {
                interval.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                interval.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            }
            interval.Controls.Add(new Label { Text = "Do bloco", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
            interval.Controls.Add(start, 1, 0);
            interval.Controls.Add(new Label { Text = "Até o bloco", AutoSize = true, Anchor = AnchorStyles.Left }, 2, 0);
            interval.Controls.Add(end, 3, 0);
            start.Anchor = end.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            layout.Controls.Add(interval, 0, 0);
        }
        layout.Controls.Add(new Label { Text = "Cole ou digite uma mensagem por linha. Cada linha conta como a próxima interação.", Dock = DockStyle.Fill }, 0, 1);
        layout.Controls.Add(input, 0, 2);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, WrapContents = false };
        var reset = Ui.Button("Reiniciar");
        void ResetRun()
        {
            run = NewRun();
            results.Rows.Clear();
            ShowStart();
        }
        reset.Click += (_, _) => ResetRun();
        start.SelectionChangeCommitted += (_, _) => ResetRun();
        end.SelectionChangeCommitted += (_, _) => ResetRun();
        var live = Ui.Button("Executar no WhatsApp");
        live.DialogResult = DialogResult.Retry;
        runButton.Click += async (_, _) =>
        {
            var messages = input.Lines.Where(line => !string.IsNullOrWhiteSpace(line)).ToArray();
            if (messages.Length == 0 && !pendingStart) return;
            if (messages.Length > 10_000)
            {
                status.Text = "Envie até 10.000 mensagens por lote.";
                return;
            }
            var current = run;
            runButton.Enabled = reset.Enabled = start.Enabled = end.Enabled = live.Enabled = false;
            input.ReadOnly = true;
            try
            {
                var batch = pendingStart ? messages.Prepend("") : messages;
                pendingStart = false;
                var steps = await Task.Run(() => batch.SelectMany(message => current.ProcessMessage(message)).ToArray());
                if (IsDisposed) return;
                for (var index = 0; index < steps.Length; index++)
                {
                    var step = steps[index];
                    var outputs = step.Commands.Select(command => command.Display).ToList();
                    if (step.Branch is { } branch && (branch.Action != ReplyAction.None || outputs.Count == 0))
                        outputs.Add(step.ScriptOutput ?? RuleEngine.OutputLabel(branch));
                    results.Rows.Add(step.Input, step.Stage.Name, step.Branch is null ? "Sem condição correspondente" : RuleEditor.BranchLabel(step.Branch),
                        string.Join(" · ", outputs), run.IsComplete && index == steps.Length - 1 ? "Fim" : step.Next.Name);
                }
                input.Clear();
                if (results.Rows.Count > 0) results.FirstDisplayedScrollingRowIndex = results.Rows.Count - 1;
                UpdateStatus();
            }
            catch (Exception ex)
            {
                if (!IsDisposed) status.Text = $"Falha no teste. {ex.Message}";
            }
            finally
            {
                if (!IsDisposed)
                {
                    runButton.Enabled = !run.IsComplete;
                    reset.Enabled = start.Enabled = end.Enabled = live.Enabled = true;
                    input.ReadOnly = false;
                }
            }
        };
        actions.Controls.AddRange([runButton, reset]);
        live.Visible = initialStage is not null && allowLive;
        actions.Controls.Add(live);
        actions.Controls.Add(status);
        layout.Controls.Add(actions, 0, 3);
        results.Columns.Add("input", "Entrada avaliada");
        results.Columns.Add("stage", "Etapa");
        results.Columns.Add("branch", "Saída escolhida");
        results.Columns.Add("reply", "Resposta");
        results.Columns.Add("next", "Próxima etapa");
        layout.Controls.Add(results, 0, 4);
        Controls.Add(layout);
        ShowStart();
    }

    private FlowRun NewRun() => Interval is { } range ? new FlowRun(flow, range.Start, range.End) : new FlowRun(flow);

    private void ShowStart()
    {
        pendingStart = run.StartsImmediately;
        runButton.Enabled = true;
        if (run.OpeningMessage is { } opening)
            results.Rows.Add("", "Início", "Mensagem inicial", opening, run.Current.Name);
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        var interactions = results.Rows.Count - (run.OpeningMessage is null ? 0 : 1);
        status.Text = run.IsComplete
            ? run.ReachedEndBlock ? "O bloco final do teste foi executado." : Interval is not null
                ? "A rota terminou antes do bloco final escolhido." : "Fluxo concluído."
            : $"{interactions} interações · próxima entrada: {run.Current.Name}";
    }
}
