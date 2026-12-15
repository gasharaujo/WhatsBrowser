namespace WhatsBrowser;

internal sealed class BlockSimulationDialog : Form
{
    private readonly RuleEditor blockEditor;
    internal FlowStage Draft => blockEditor.BlockSnapshot;

    internal BlockSimulationDialog(ReplyFlow flow, Guid selected, IncomingMessage? message, FlowStage? draft = null,
        string? notice = null, Func<Task<(IncomingMessage? Message, string? Notice)>>? refresh = null, SimulationDraftStore? draftStore = null,
        Func<Func<bool>, Task<BlockTestTarget>>? captureLive = null,
        Func<BlockTestTarget, FlowStep, Func<bool>, Action<string>, Task<string>>? applyLive = null,
        FlowAttachmentStore? attachments = null)
    {
        Text = "Simular bloco";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(890, 710);
        MinimumSize = new Size(660, 615);
        Font = new Font("Segoe UI", 10);
        BackColor = Color.White;

        blockEditor = new RuleEditor(flow, draft, attachments);
        var blocks = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Bloco do fluxo para carregar como rascunho" };
        blocks.Items.AddRange(flow.Stages.Cast<object>().ToArray());
        blocks.SelectedItem = flow.Stages.FirstOrDefault(stage => stage.Id == selected) ?? flow.Stages[0];
        var load = Ui.Button("Carregar do fluxo");
        var copy = Ui.Button("Copiar bloco");
        var run = Ui.Button("Simular bloco");
        var execute = Ui.Button("Executar no WhatsApp", primary: true);
        execute.Visible = captureLive is not null && applyLive is not null;
        execute.AccessibleDescription = "Aplica as ações do bloco de teste na conversa aberta.";
        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        blocks.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        header.Controls.Add(blocks, 0, 0);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        actions.Controls.AddRange([load, copy, run, execute]);
        header.Controls.Add(actions, 1, 0);

        var preview = Output("Mensagem atual");
        var detail = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Ui.Muted };
        void UpdatePreview()
        {
            preview.Text = (message?.Text ?? "").ReplaceLineEndings(Environment.NewLine);
            var options = message?.Options ?? [];
            detail.Text = notice ?? (message is null ? "Sem mensagem atual. Abra uma conversa para testar com uma mensagem recebida." :
                options.Count == 0 ? "Mensagem atual" :
                options.Any(option => option.Kind == "menu") ? "Mensagem atual · Abra o menu em Interações para incluir os itens na simulação." :
                $"Mensagem atual · {options.Count} controles lidos");
        }
        UpdatePreview();
        var outcome = Output("Resultado da simulação");
        var console = Output("Console JavaScript");
        console.Font = new Font("Consolas", 10);
        console.BackColor = Color.FromArgb(244, 248, 246);
        var resultTabs = new TabControl { Dock = DockStyle.Fill };
        var blockTab = new TabPage("Bloco");
        blockTab.Controls.Add(blockEditor);
        var resultTab = new TabPage("Resultado");
        resultTab.Controls.Add(outcome);
        var consoleTab = new TabPage("Console");
        consoleTab.Controls.Add(console);
        resultTabs.TabPages.AddRange([blockTab, resultTab, consoleTab]);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(14) };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 98));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(header, 0, 0);
        layout.Controls.Add(detail, 0, 1);
        layout.Controls.Add(preview, 0, 2);
        var status = new Label { Text = "Edite o rascunho ou carregue uma cópia de um bloco do fluxo.", Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft, ForeColor = Ui.Muted };
        layout.Controls.Add(status, 0, 3);
        layout.Controls.Add(resultTabs, 0, 4);
        Controls.Add(layout);
        if (draftStore is not null)
        {
            status.Text = draftStore.Error ?? "O bloco de teste é salvo automaticamente.";
            blockEditor.Changed += (_, _) => draftStore.Update(Draft);
            void ShowStorageError(string? error)
            {
                if (error is not null && !IsDisposed) status.Text = error;
            }
            draftStore.ErrorChanged += ShowStorageError;
            FormClosing += (_, _) => draftStore.Flush();
            Disposed += (_, _) => draftStore.ErrorChanged -= ShowStorageError;
        }
        load.Click += (_, _) =>
        {
            if (blocks.SelectedItem is not FlowStage source) return;
            blockEditor.LoadScratch(source);
            resultTabs.SelectedTab = blockTab;
            status.Text = "Cópia carregada no rascunho.";
        };
        copy.Click += (_, _) => status.Text = blockEditor.CopySelectedBlock()
            ? "Bloco copiado. Na aba Fluxos, use Ctrl+V no canvas."
            : "Não foi possível copiar o bloco. Tente novamente.";

        Task<(IncomingMessage? Message, string? Notice)>? pendingRead = null;
        run.Click += async (_, _) => await RunTestAsync(live: false);
        execute.Click += async (_, _) => await RunTestAsync(live: true);

        async Task RunTestAsync(bool live)
        {
            var stage = Draft;
            var evaluation = flow with { StartStageId = stage.Id, Stages = [..flow.Stages, stage] };
            run.Enabled = execute.Enabled = copy.Enabled = load.Enabled = blocks.Enabled = blockEditor.Enabled = false;
            var logs = new List<ScriptLog>();
            string? readWarning = null;
            var completion = "";
            var running = true;
            bool IsCurrent() => running && !IsDisposed && !Disposing && Visible;
            var lines = new List<string>();
            try
            {
                BlockTestTarget? target = null;
                if (live)
                {
                    status.Text = "Lendo a conversa para executar o bloco no WhatsApp…";
                    target = await captureLive!(IsCurrent).WaitAsync(TimeSpan.FromSeconds(8));
                    if (!IsCurrent()) return;
                    message = target.Message;
                    notice = target.Conversation.Length == 0 ? null : $"Conversa · {target.Conversation}";
                    UpdatePreview();
                }
                else if (refresh is not null)
                {
                    status.Text = "Lendo os controles da tela atual…";
                    try
                    {
                        var reading = pendingRead ??= refresh();
                        var result = await reading.WaitAsync(TimeSpan.FromMilliseconds(1600));
                        if (result.Message is { } current && !LosesOpenControls(message, current)) message = current;
                        notice = result.Notice;
                    }
                    catch (Exception)
                    {
                        readWarning = message is null ? "A leitura da tela falhou. O teste rodou sem mensagem." :
                            "A leitura da tela falhou. O teste usou a última captura.";
                    }
                    finally { if (pendingRead?.IsCompleted == true) pendingRead = null; }
                    if (IsDisposed) return;
                    UpdatePreview();
                }
                status.Text = "Executando o bloco de teste…";
                var text = message?.Text ?? "";
                var available = message?.Options ?? [];
                var tested = await Task.Run(() =>
                {
                    var trace = new List<ScriptLog>();
                    try { return (Step: new FlowRun(evaluation).Evaluate(text, available, trace), Logs: trace, Error: (Exception?)null); }
                    catch (Exception ex) { return (Step: (FlowStep?)null, Logs: trace, Error: ex); }
                }).WaitAsync(TimeSpan.FromSeconds(6));
                if (IsDisposed) return;
                logs = tested.Logs;
                if (tested.Error is { } error) throw error;
                var step = tested.Step!;
                lines.AddRange([
                    $"Bloco  {step.Stage.Name}",
                    $"Entrada avaliada  {step.Input}",
                    $"Saída  {(step.Branch is { } branch ? RuleEditor.BranchLabel(branch) : "Nenhuma condição correspondeu")}",
                    $"Destino  {(step.Branch?.NextStageId is not null ? step.Next.Name : step.Branch is null ? "Aguardar no bloco" : "Finalizar e voltar ao início")}",
                ]);
                foreach (var command in step.Commands)
                    lines.Add(command.Kind == "flow" && !RuleEngine.FlowAdvanceOnly(command.Values)
                        ? $"{command.Display}  {command.Values.GetRawText()}" : command.Display);
                if (step.Branch is { Action: not (ReplyAction.None or ReplyAction.Script) } action)
                    lines.Add(RuleEngine.OutputLabel(action));
                if (step.ScriptOutput is { } output) lines.Add($"Retorno do script  {output}");
                outcome.Lines = lines.ToArray();
                if (target is not null)
                {
                    resultTabs.SelectedTab = resultTab;
                    completion = await applyLive!(target, step, IsCurrent, progress =>
                    {
                        if (IsCurrent()) status.Text = progress;
                    });
                    if (IsCurrent()) outcome.Lines = [..lines, "", completion];
                }
                else completion = readWarning ?? "Simulação concluída. Nenhuma ação foi aplicada no WhatsApp.";
            }
            catch (Exception ex)
            {
                if (IsCurrent())
                {
                    completion = ex is TimeoutException ? "A leitura ou a execução do bloco excedeu o tempo de espera." : ex.Message;
                    outcome.Lines = [..lines, completion];
                }
            }
            finally
            {
                if (IsCurrent())
                {
                    console.Lines = logs.Count > 0
                        ? logs.Select(log => $"[{log.Level}] {log.Text}").ToArray()
                        : ["Nenhuma mensagem de console nesta simulação."];
                    consoleTab.Text = logs.Count > 0 ? $"Console ({logs.Count})" : "Console";
                    run.Enabled = execute.Enabled = copy.Enabled = load.Enabled = blocks.Enabled = blockEditor.Enabled = true;
                    resultTabs.SelectedTab = resultTab;
                    status.Text = readWarning ?? completion;
                }
                running = false;
            }
        }
    }

    private static bool LosesOpenControls(IncomingMessage? previous, IncomingMessage current)
    {
        if (previous is null || previous.Id != current.Id && previous.Id != "preview") return false;
        var before = previous.Options ?? [];
        var after = current.Options ?? [];
        return before.Any(option => option.Field is not null) && after.Any(option => option.Kind == "flow") ||
            before.Any(option => option.Kind == "option") && after.Any(option => option.Kind == "menu");
    }

    private static TextBox Output(string name) => new()
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
        BackColor = Color.White, AccessibleName = name,
    };
}
