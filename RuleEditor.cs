namespace WhatsBrowser;

internal static class Ui
{
    public static readonly Color Ink = Color.FromArgb(25, 43, 35);
    public static readonly Color Muted = Color.FromArgb(79, 101, 90);
    public static readonly Color Green = Color.FromArgb(19, 103, 70);
    public static readonly Color Alert = Color.FromArgb(133, 61, 37);
    public static readonly Color Border = Color.FromArgb(217, 228, 221);
    public static readonly Color Canvas = Color.FromArgb(243, 247, 244);

    public static Button Button(string text, bool primary = false)
    {
        var button = new Button
        {
            Text = text, AutoSize = true, MinimumSize = new Size(0, 30), FlatStyle = FlatStyle.Flat,
            BackColor = primary ? Green : Color.White, ForeColor = primary ? Color.White : Ink,
            Padding = new Padding(7, 0, 7, 0), Margin = new Padding(0, 3, 5, 3), Cursor = Cursors.Hand,
            UseVisualStyleBackColor = false,
        };
        button.FlatAppearance.BorderColor = primary ? Green : Border;
        return button;
    }
}

internal sealed class RuleEditor : UserControl
{
    internal static readonly string[] OperatorNames = ["Contém", "É igual a", "Começa com", "Termina com", "Qualquer mensagem", "Regex", "Opção disponível"];
    private static readonly ReplyAction[] Actions = [ReplyAction.Text, ReplyAction.SelectOption, ReplyAction.Files, ReplyAction.None];
    private static readonly string[] ActionNames = ["Enviar texto", "Selecionar opção", "Enviar arquivos", "Não enviar"];
    private readonly string directory;
    private readonly FlowAttachmentStore? attachments;
    private readonly ReplyFlow? scratchContext;
    private readonly ComboBox flowPicker = Picker("Fluxo selecionado");
    private readonly ComboBox stagePicker = Picker("Entrada selecionada");
    private readonly ComboBox branchPicker = Picker("Condição selecionada");
    private readonly ComboBox nextPicker = Picker("Próxima entrada");
    private readonly ComboBox op = Picker("Tipo de condição");
    private readonly ComboBox action = Picker("Ação da saída");
    private readonly CheckBox normalize = new() { Text = "Normalizar entrada", AutoSize = true, Margin = new Padding(3, 9, 3, 6) };
    private readonly CheckBox waitForInput = new() { Text = "Esperar entrada", AutoSize = true, Margin = new Padding(4, 8, 10, 0) };
    private readonly Button preScript = Ui.Button("Script pré-saída");
    private readonly Button fullScript = Ui.Button("Script completo");
    private readonly Button addBranch = Ui.Button("+ Saída");
    private readonly RowStyle inspectorHeight = new(SizeType.Absolute, 311);
    private TableLayoutPanel inspector = null!;
    private bool showInspector = true;
    private readonly Label openingStatus = new() { AutoSize = true, ForeColor = Ui.Muted, Margin = new Padding(4, 10, 12, 4) };
    private readonly FlowCanvas canvas = new() { Dock = DockStyle.Fill };
    private readonly TextBox name = Field("Nome da entrada", RuleEngine.MaxName);
    private readonly TextBox branchName = Field("Nome da condição", RuleEngine.MaxName);
    private readonly TextBox match = Field("Texto ou padrão da condição", RuleEngine.MaxMatch);
    private readonly TextBox fieldValue = Field("Valor do campo do formulário", RuleEngine.MaxReply);
    private readonly Label replyLabel = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label valueLabel = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly TextBox reply = new()
    {
        Dock = DockStyle.Fill, MaxLength = RuleEngine.MaxReply, Multiline = true,
        ScrollBars = ScrollBars.Vertical, AcceptsReturn = true, AccessibleName = "Resposta do caminho",
    };
    private readonly Button chooseFiles = Ui.Button("Selecionar arquivos…");
    private readonly Button clearFiles = Ui.Button("Limpar");
    private readonly Label fileNames = new() { Dock = DockStyle.Fill, AutoEllipsis = true, ForeColor = Ui.Muted, TextAlign = ContentAlignment.MiddleLeft };
    private Control filesPanel = null!;
    private readonly Label note = new() { Dock = DockStyle.Fill, ForeColor = Ui.Muted, AutoEllipsis = true };
    private readonly Button newTarget = Ui.Button("+ Bloco");
    private readonly Button deleteBranch = Ui.Button("Excluir saída");
    private readonly Button up = Ui.Button("↑");
    private readonly Button down = Ui.Button("↓");
    private FlowLibrary library = FlowLibrary.Create();
    private ReplyFlow flow = ReplyFlow.Empty;
    private Guid selected;
    private int branchIndex = -1;
    private bool updating;
    private bool dirty;
    private readonly Dictionary<Guid, CanvasViewport> viewports = [];
    private readonly System.Windows.Forms.Timer? viewportTimer;
    private bool viewportDirty;
    private bool hasSavedLibrary;
    private string ViewportPath => Path.Combine(directory, "canvas-view.json");

    public event EventHandler? Changed;
    public event EventHandler? CanvasExpandedChanged;
    public event Action<ReplyFlow, Guid, Guid>? LiveTestRequested;
    public bool CanvasExpanded { get; private set; }
    public Guid SelectedStageId => selected;
    public ReplyFlow Snapshot => flow.Copy();
    private FlowStage Active => flow.Stages.First(stage => stage.Id == selected);
    internal FlowStage BlockSnapshot => Active with { Branches = [..Active.Branches] };

    public RuleEditor(string directory) : this(directory, null, null, new FlowAttachmentStore(directory)) { }

    internal RuleEditor(ReplyFlow context, FlowStage? draft, FlowAttachmentStore? attachments = null) : this("", context, draft, attachments) { }

    private RuleEditor(string directory, ReplyFlow? context, FlowStage? draft, FlowAttachmentStore? attachments)
    {
        this.directory = directory;
        this.attachments = attachments;
        scratchContext = context;
        Dock = DockStyle.Fill;
        BackColor = Color.White;
        ForeColor = Ui.Ink;
        op.Items.AddRange(OperatorNames);
        action.Items.AddRange(ActionNames);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Margin = Padding.Empty };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, context is null ? 40 : 0));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, context is null ? 38 : 0));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, context is null ? 40 : 0));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(inspectorHeight);
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
        if (context is null)
        {
            layout.Controls.Add(BuildFlowBar(), 0, 0);
            var settings = Row(ActionButton("Mensagem inicial…", EditOpeningMessage), openingStatus, normalize);
            settings.Padding = new Padding(7, 0, 4, 0);
            layout.Controls.Add(settings, 0, 1);
            layout.Controls.Add(BuildCanvasBar(), 0, 2);
        }
        layout.Controls.Add(context is null ? BuildCanvas() : canvas, 0, 3);
        inspector = BuildInspector();
        layout.Controls.Add(inspector, 0, 4);
        note.Padding = new Padding(9, 2, 0, 0);
        layout.Controls.Add(note, 0, 5);
        Controls.Add(layout);

        string? loadError = null;
        if (context is null)
        {
            try { library = FlowLibrary.Load(directory); }
            catch (Exception ex) { loadError = $"Falha ao ler os fluxos. {ex.Message}"; }
            hasSavedLibrary = File.Exists(Path.Combine(directory, "fluxos.json"));
            try
            {
                if (File.Exists(ViewportPath) && LocalJson.Read<Dictionary<Guid, CanvasViewport>>(ViewportPath, 1) is { } saved)
                    foreach (var (id, viewport) in saved)
                        if (viewport is not null && (id == Guid.Empty || library.Flows.Any(item => item.Id == id))) viewports[id] = viewport;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
            viewportTimer = new System.Windows.Forms.Timer { Interval = 350 };
            viewportTimer.Tick += (_, _) => SaveViewport();
            canvas.ViewportChanged += viewport =>
            {
                viewports[library.ActiveId] = viewport;
                if (!hasSavedLibrary) viewports[Guid.Empty] = viewport;
                viewportDirty = true;
                viewportTimer.Stop();
                viewportTimer.Start();
            };
            OpenActive();
        }
        else LoadScratch(draft ?? new FlowStage(Guid.NewGuid(), "Bloco de simulação", 70, 75, [], WaitForInput: true));
        if (loadError is not null) note.Text = loadError;
        flowPicker.SelectionChangeCommitted += (_, _) => SwitchFlow();
        stagePicker.SelectionChangeCommitted += (_, _) =>
        {
            if (stagePicker.SelectedItem is FlowStage stage) SelectStage(stage.Id, locate: true);
        };
        branchPicker.SelectionChangeCommitted += (_, _) => SelectBranch(branchPicker.SelectedIndex);
        nextPicker.SelectionChangeCommitted += (_, _) => SetTarget();
        op.SelectionChangeCommitted += (_, _) => UpdateBranch();
        action.SelectionChangeCommitted += (_, _) => UpdateBranch();
        branchName.TextChanged += (_, _) => UpdateBranch();
        match.TextChanged += (_, _) => UpdateBranch();
        reply.TextChanged += (_, _) => UpdateBranch();
        fieldValue.TextChanged += (_, _) => UpdateBranch();
        chooseFiles.Click += (_, _) => ChooseFiles();
        clearFiles.Click += (_, _) => SetFiles(null);
        name.TextChanged += (_, _) =>
        {
            if (updating) return;
            var stage = Active;
            UpdateStage(stage with { Name = string.IsNullOrWhiteSpace(name.Text) ? "Entrada sem título" : name.Text });
            MarkDirty(affectsRules: false);
        };
        name.Leave += (_, _) => { if (!updating) RefreshStagePickers(); };
        waitForInput.CheckedChanged += (_, _) =>
        {
            if (updating) return;
            UpdateStage(Active with { WaitForInput = waitForInput.Checked });
            MarkDirty();
        };
        preScript.Click += (_, _) => EditScript(false);
        fullScript.Click += (_, _) => EditScript(true);
        addBranch.Click += (_, _) => AddBranch();
        normalize.CheckedChanged += (_, _) =>
        {
            if (updating) return;
            flow = flow with { NormalizeInput = normalize.Checked };
            MarkDirty();
        };
        canvas.StageSelected += (id, index) => SelectStage(id, index);
        canvas.CopyRequested += () => CopySelectedBlock();
        if (context is null) canvas.PasteRequested += PasteBlock;
        canvas.BackgroundClicked += () =>
        {
            if (!showInspector) return;
            showInspector = false;
            LayoutInspector();
        };
        canvas.StageMoved += (id, point) =>
        {
            var stage = flow.Stages.First(item => item.Id == id);
            UpdateStage(stage with { X = point.X, Y = point.Y });
            MarkDirty(affectsRules: false);
        };
        canvas.ConnectRequested += (source, index, target) =>
        {
            var stage = flow.Stages.First(item => item.Id == source);
            if (index == FlowCanvas.FullOutput) UpdateStage(stage with { FullScriptTarget = target });
            else stage.Branches[index] = stage.Branches[index] with { NextStageId = target };
            SelectStage(source, index);
            MarkDirty();
        };
        canvas.WaitToggled += id => { SelectStage(id); waitForInput.Checked = !waitForInput.Checked; };
        canvas.ScriptRequested += (id, full) => { SelectStage(id); EditScript(full); };
        canvas.PortMoved += MovePort;
    }

    internal void LoadScratch(FlowStage source)
    {
        if (scratchContext is not { } context) return;
        var block = FlowBlockClipboard.Duplicate(source, context.Stages.Select(stage => stage.Id), new Point(70, 75));
        flow = new ReplyFlow(3, block.Id, context.NormalizeInput, [block]);
        SelectStage(block.Id);
        canvas.Fit();
        note.Text = "";
        Changed?.Invoke(this, EventArgs.Empty);
    }

    internal void FocusCanvas() => canvas.Focus();

    internal bool CopySelectedBlock()
    {
        try
        {
            FlowBlockClipboard.Copy(BlockSnapshot);
            note.Text = "Bloco copiado. Use Ctrl+V no canvas.";
            return true;
        }
        catch (Exception)
        {
            note.Text = "Não foi possível copiar o bloco. Tente novamente.";
            return false;
        }
    }

    private void PasteBlock()
    {
        try
        {
            if (FlowBlockClipboard.Read() is not { } source)
            {
                note.Text = "Copie um bloco do WhatsBrowser para colar no canvas.";
                return;
            }
            if (flow.Stages.Count >= RuleEngine.MaxStages ||
                flow.Stages.Sum(stage => stage.Branches.Count) + source.Branches.Count > RuleEngine.MaxBranches)
            {
                note.Text = "O fluxo atingiria o limite de blocos ou saídas ao colar.";
                return;
            }
            var copy = FlowBlockClipboard.Duplicate(source, flow.Stages.Select(stage => stage.Id), canvas.NewStagePoint(source));
            flow.Stages.Add(copy);
            MarkDirty();
            SelectStage(copy.Id, locate: true);
            note.Text = "Bloco colado. Salve o fluxo para manter a cópia.";
        }
        catch (InvalidDataException ex) { note.Text = ex.Message; }
        catch (Exception) { note.Text = "Não foi possível colar o bloco. Tente novamente."; }
    }

    private static ComboBox Picker(string name) => new()
    {
        Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = name, IntegralHeight = false, DropDownHeight = 260,
    };

    private static TextBox Field(string label, int limit) => new() { Dock = DockStyle.Fill, MaxLength = limit, AccessibleName = label };

    private static Button ActionButton(string text, Action click)
    {
        var button = Ui.Button(text);
        button.Click += (_, _) => click();
        return button;
    }

    private static FlowLayoutPanel Row(params Control[] items)
    {
        var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty, AutoSize = true };
        bar.Controls.AddRange(items);
        return bar;
    }

    private static TableLayoutPanel PickerRow(Control picker, Control actions)
    {
        var row = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty, Padding = new Padding(7, 2, 4, 0) };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        picker.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        row.Controls.Add(picker, 0, 0);
        row.Controls.Add(actions, 1, 0);
        return row;
    }

    private Control BuildFlowBar()
    {
        var options = Ui.Button("⋯");
        options.AccessibleName = "Opções do fluxo";
        var menu = new ContextMenuStrip();
        menu.Items.Add("Renomear fluxo", null, (_, _) => RenameFlow());
        menu.Items.Add("Importar JSON", null, (_, _) => Import());
        menu.Items.Add("Exportar JSON", null, (_, _) => Export());
        var pause = new ToolStripMenuItem("Pausar automático ao finalizar");
        pause.Click += (_, _) =>
        {
            flow = flow with { PauseAtEnd = !flow.PauseAtEnd };
            RefreshStagePickers();
            MarkDirty();
        };
        menu.Items.Add(pause);
        menu.Opening += (_, _) => pause.Checked = flow.PauseAtEnd;
        menu.Items.Add("Excluir fluxo", null, (_, _) => DeleteFlow());
        options.Click += (_, _) => menu.Show(options, 0, options.Height);
        options.Disposed += (_, _) => menu.Dispose();
        return PickerRow(flowPicker, Row(ActionButton("+ Fluxo", CreateFlow), ActionButton("Salvar", () => SaveActive(confirm: true)),
            ActionButton("Testar", () => TestFlow(false)), ActionButton("Testar trecho…", () => TestFlow(true)), options));
    }

    private void EditOpeningMessage()
    {
        var opening = FlowOpeningDialog.Edit(this, flow.Opening);
        if (opening is null || opening == flow.Opening) return;
        flow = flow with { Opening = opening };
        RefreshOpeningStatus();
        MarkDirty();
    }

    private void RefreshOpeningStatus() =>
        openingStatus.Text = flow.Opening switch
        {
            { Enabled: true, SendWithoutConfirmation: true } => "Envio direto",
            { Enabled: true } => "Configurada",
            _ => "Desativada",
        };

    private Control BuildCanvasBar()
    {
        var fit = ActionButton("Enquadrar", canvas.Fit);
        var more = Ui.Button("⋯");
        more.AccessibleName = "Opções da entrada";
        var actions = new ContextMenuStrip();
        actions.Items.Add("Definir como entrada inicial", null, (_, _) =>
        {
            flow = flow with { StartStageId = selected };
            MarkDirty();
            Present();
        });
        actions.Items.Add("Excluir entrada", null, (_, _) => DeleteStage());
        actions.Items.Add(new ToolStripSeparator());
        actions.Items.Add(new ToolStripMenuItem("Copiar bloco", null, (_, _) => CopySelectedBlock()) { ShortcutKeyDisplayString = "Ctrl+C" });
        actions.Items.Add(new ToolStripMenuItem("Colar bloco", null, (_, _) => PasteBlock()) { ShortcutKeyDisplayString = "Ctrl+V" });
        more.Click += (_, _) =>
        {
            actions.Items[0].Enabled = flow.StartStageId != selected;
            actions.Items[1].Enabled = flow.Stages.Count > 1;
            actions.Show(more, 0, more.Height);
        };
        more.Disposed += (_, _) => actions.Dispose();
        var properties = Ui.Button("Propriedades");
        properties.Click += (_, _) => { showInspector = !showInspector; LayoutInspector(); };
        var expand = Ui.Button("⛶");
        expand.AutoSize = false;
        expand.Size = new Size(36, 30);
        expand.Padding = Padding.Empty;
        var tip = new ToolTip();
        void UpdateExpand()
        {
            expand.Text = CanvasExpanded ? "↙" : "⛶";
            expand.AccessibleName = CanvasExpanded ? "Restaurar layout do canvas" : "Maximizar canvas";
            tip.SetToolTip(expand, expand.AccessibleName);
        }
        expand.Click += (_, _) =>
        {
            CanvasExpanded = !CanvasExpanded;
            UpdateExpand();
            CanvasExpandedChanged?.Invoke(this, EventArgs.Empty);
        };
        expand.Disposed += (_, _) => tip.Dispose();
        UpdateExpand();
        return PickerRow(stagePicker, Row(ActionButton("+ Bloco", () => AddStage(false)), fit, properties, expand, more));
    }

    private Control BuildCanvas()
    {
        var surface = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        surface.Controls.Add(canvas);
        var align = ActionButton("Alinhar blocos", () =>
        {
            var positions = canvas.ArrangeBlocks();
            for (var i = 0; i < flow.Stages.Count; i++)
            {
                var stage = flow.Stages[i];
                if (positions.TryGetValue(stage.Id, out var position))
                    flow.Stages[i] = stage with { X = position.X, Y = position.Y };
            }
            Present();
            canvas.Fit();
            MarkDirty(affectsRules: false);
        });
        var tip = new ToolTip();
        tip.SetToolTip(align, "Organizar pelas conexões. Segure Shift ao arrastar para encaixar na grade.");
        align.Disposed += (_, _) => tip.Dispose();
        align.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        surface.Controls.Add(align);
        surface.Layout += (_, _) => align.Location = new Point(Math.Max(4, surface.ClientSize.Width - align.Width - 9), 7);
        return surface;
    }

    private TableLayoutPanel BuildInspector()
    {
        var fields = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 9, Padding = new Padding(8, 4, 8, 1), Margin = Padding.Empty };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 77));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        foreach (var height in new[] { 30, 38, 40, 29, 31, 30 }) fields.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        fields.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        fields.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        fields.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        void RowField(int row, string caption, Control value, Control? side = null)
        {
            fields.Controls.Add(new Label { Text = caption, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, row);
            fields.Controls.Add(value, 1, row);
            if (side is null) fields.SetColumnSpan(value, 2);
            else fields.Controls.Add(side, 2, row);
        }
        up.AccessibleName = "Subir a saída";
        down.AccessibleName = "Descer a saída";
        up.Click += (_, _) => MoveBranch(-1);
        down.Click += (_, _) => MoveBranch(1);
        deleteBranch.Click += (_, _) => RemoveBranch();
        newTarget.Click += (_, _) => AddStage(true);
        RowField(0, "Bloco", name);
        var stageSettings = Row(waitForInput, preScript, fullScript);
        fields.Controls.Add(stageSettings, 0, 1);
        fields.SetColumnSpan(stageSettings, 3);
        RowField(2, "Saídas", branchPicker, Row(addBranch, up, down, deleteBranch));
        RowField(3, "Título", branchName, op);
        RowField(4, "Condição", match);
        RowField(5, "Ação", action);
        fields.Controls.Add(replyLabel, 0, 6);
        var response = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        var fileRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        fileRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        fileRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var fileActions = Row(chooseFiles, clearFiles);
        fileRow.Controls.Add(fileNames, 0, 0);
        fileRow.Controls.Add(fileActions, 1, 0);
        filesPanel = fileRow;
        response.Controls.Add(reply);
        response.Controls.Add(filesPanel);
        fields.Controls.Add(response, 1, 6);
        fields.SetColumnSpan(response, 2);
        fields.Controls.Add(valueLabel, 0, 7);
        fields.Controls.Add(fieldValue, 1, 7);
        fields.SetColumnSpan(fieldValue, 2);
        RowField(8, "Destino", nextPicker, scratchContext is null ? Row(newTarget) : null);
        return fields;
    }

    private void RefreshStagePickers()
    {
        var branch = branchIndex >= 0 ? Active.Branches[branchIndex] : null;
        stagePicker.Items.Clear();
        stagePicker.Items.AddRange(flow.Stages.Cast<object>().ToArray());
        stagePicker.SelectedItem = Active;
        nextPicker.Items.Clear();
        nextPicker.Items.Add(new Target(null, flow.PauseAtEnd ? "Finalizar e pausar" : "Finalizar e voltar ao início"));
        foreach (var stage in flow.Stages.Concat(scratchContext?.Stages ?? []))
            nextPicker.Items.Add(new Target(stage.Id, stage.Name));
        var target = Active.FullScript is not null ? Active.FullScriptTarget : branch?.NextStageId;
        nextPicker.SelectedIndex = target is { } next
            ? Math.Max(0, nextPicker.Items.Cast<Target>().ToList().FindIndex(item => item.Id == next))
            : 0;
    }

    private void Present() => canvas.Present(flow, selected, branchIndex, scratchContext?.Stages);

    private void LayoutInspector()
    {
        var full = Active.FullScript is not null;
        var empty = Active.Branches.Count == 0;
        inspector.SuspendLayout();
        inspector.Visible = showInspector;
        inspectorHeight.Height = !showInspector ? 0 : full || empty ? 116 : 311;
        for (var row = 2; row <= 8; row++)
        {
            var visible = row == 2 ? !full : row == 8 ? full || !empty : !full && !empty;
            foreach (Control control in inspector.Controls)
                if (inspector.GetRow(control) == row) control.Visible = visible;
            var height = row switch { 2 => 40, 3 => 29, 4 => 31, 5 or 7 => 30, 8 => 38, _ => 100 };
            inspector.RowStyles[row].SizeType = visible && row == 6 ? SizeType.Percent : SizeType.Absolute;
            inspector.RowStyles[row].Height = visible ? height : 0;
        }
        if (!full) UpdateRuleFields(branchIndex < 0 ? null : Active.Branches[branchIndex]);
        fullScript.BackColor = full ? Color.FromArgb(228, 244, 234) : Color.White;
        preScript.BackColor = Active.PreScript.Length > 0 ? Color.FromArgb(228, 244, 234) : Color.White;
        inspector.ResumeLayout();
    }

    private void EditScript(bool full)
    {
        using var dialog = new FlowScriptDialog(Active, full);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var script = dialog.Script(full);
        UpdateStage(full ? Active with { FullScript = script } : Active with { PreScript = script ?? "" });
        MarkDirty();
        SelectBranch(branchIndex);
    }

    private void SetTarget()
    {
        if (updating) return;
        if (Active.FullScript is null) { UpdateBranch(); return; }
        UpdateStage(Active with { FullScriptTarget = (nextPicker.SelectedItem as Target)?.Id });
        MarkDirty();
    }

    private void MovePort(Guid id, int index, PortSide side)
    {
        var stage = flow.Stages.First(item => item.Id == id);
        if (index == FlowCanvas.InputPort) UpdateStage(stage with { InputSide = side });
        else if (index == FlowCanvas.FullOutput) UpdateStage(stage with { FullScriptOutputSide = side });
        else stage.Branches[index] = stage.Branches[index] with { OutputSide = side };
        MarkDirty(affectsRules: false);
        Present();
    }

    private void SelectStage(Guid id, int index = 0, bool locate = false)
    {
        showInspector = true;
        selected = id;
        canvas.CancelConnection();
        updating = true;
        name.Text = Active.Name;
        waitForInput.Checked = FlowCanvas.Waits(flow, Active);
        normalize.Checked = flow.NormalizeInput;
        RefreshOpeningStatus();
        updating = false;
        SelectBranch(index);
        if (locate) canvas.CenterOn(Active);
    }

    private void SelectBranch(int index)
    {
        var branches = Active.Branches;
        branchIndex = branches.Count == 0 ? -1 : Math.Clamp(index, 0, branches.Count - 1);
        var rule = branchIndex >= 0 ? branches[branchIndex] : null;
        updating = true;
        branchPicker.Items.Clear();
        branchPicker.Items.AddRange(branches.Select(BranchLabel).Cast<object>().ToArray());
        branchPicker.SelectedIndex = branchIndex;
        branchName.Text = rule?.Name ?? "";
        op.SelectedIndex = rule is null ? -1 : (int)rule.Operator;
        if (action.Items.Count > Actions.Length) action.Items.RemoveAt(Actions.Length);
        var actionIndex = rule is null ? -1 : Array.IndexOf(Actions, rule.Action);
        if (rule is not null && actionIndex < 0)
        {
            actionIndex = Actions.Length;
            action.Items.Add($"Ação anterior · {RuleEngine.OutputLabel(rule).Split('·')[0].Trim()}");
        }
        action.SelectedIndex = actionIndex;
        match.Text = rule?.Match ?? "";
        reply.Text = rule?.Reply ?? "";
        fieldValue.Text = rule?.Value ?? "";
        RefreshStagePickers();
        updating = false;
        branchName.Enabled = op.Enabled = action.Enabled = deleteBranch.Enabled = rule is not null;
        nextPicker.Enabled = newTarget.Enabled = rule is not null || Active.FullScript is not null;
        up.Enabled = branchIndex > 0;
        down.Enabled = branchIndex >= 0 && branchIndex < branches.Count - 1;
        LayoutInspector();
        UpdateRuleFields(rule);
        Present();
    }

    internal static string BranchLabel(ReplyRule rule) => string.IsNullOrWhiteSpace(rule.Name) ? OperatorNames[(int)rule.Operator] : rule.Name;

    private void UpdateBranch()
    {
        if (updating || Active.FullScript is not null || branchIndex < 0 || op.SelectedIndex < 0 || action.SelectedIndex < 0) return;
        var operation = (RuleOperator)op.SelectedIndex;
        var old = Active.Branches[branchIndex];
        var selectedAction = action.SelectedIndex < Actions.Length ? Actions[action.SelectedIndex] : old.Action;
        var item = new ReplyRule(branchName.Text, operation, match.Text, reply.Text, (nextPicker.SelectedItem as Target)?.Id,
            selectedAction, fieldValue.Text, old.OutputSide, old.Files);
        Active.Branches[branchIndex] = item;
        branchPicker.Items[branchIndex] = BranchLabel(item);
        UpdateRuleFields(item);
        MarkDirty();
        if (operation == RuleOperator.Regex && !string.IsNullOrWhiteSpace(item.Match) && !RuleEngine.IsRegexTemplate(item.Match) && !RuleEngine.IsValidRegex(item.Match))
            note.Text = "Regex inválida. Confira o padrão e as flags.";
        Present();
    }

    private void UpdateRuleFields(ReplyRule? rule)
    {
        match.Enabled = rule is not null && rule.Operator != RuleOperator.Any;
        match.PlaceholderText = rule?.Operator switch
        {
            RuleOperator.Regex => @"Ex. /^pedido\s+\d+$/i",
            RuleOperator.HasOption => "Rótulo da opção exibida",
            _ => "Texto procurado",
        };
        reply.Enabled = rule is not null && rule.Action != ReplyAction.None;
        filesPanel.Visible = Active.FullScript is null && rule?.Action == ReplyAction.Files;
        chooseFiles.Enabled = attachments is not null;
        clearFiles.Enabled = rule?.Files is { Count: > 0 };
        fileNames.Text = rule?.Files is { Count: > 0 } files ? $"{files.Count} · {string.Join(", ", files.Select(file => file.Name))}" : "Nenhum arquivo selecionado";
        fileNames.AccessibleDescription = fileNames.Text;
        reply.Visible = Active.FullScript is null && rule?.Action is not (null or ReplyAction.None or ReplyAction.Files);
        replyLabel.Visible = Active.FullScript is null && rule?.Action is not (null or ReplyAction.None);
        replyLabel.Text = rule?.Action switch
        {
            null or ReplyAction.Text => "Resposta",
            ReplyAction.Script => "JavaScript",
            ReplyAction.SelectOption => "Opção",
            ReplyAction.Files => "Arquivos",
            _ => "Rótulo",
        };
        reply.PlaceholderText = rule?.Action switch
        {
            ReplyAction.Script => "Código JavaScript da saída",
            ReplyAction.SelectOption => "Número a partir de 1, rótulo ou {{variavel}}",
            ReplyAction.Text => "Texto a enviar · use {{variavel}} para dados do script",
            _ => "",
        };
        reply.AccessibleName = rule?.Action == ReplyAction.Script ? "Script JavaScript da saída" : "Resposta do caminho";
        fieldValue.Enabled = rule?.Action is ReplyAction.FlowField or ReplyAction.MenuItem;
        fieldValue.Visible = valueLabel.Visible = Active.FullScript is null && fieldValue.Enabled;
        valueLabel.Text = rule?.Action == ReplyAction.MenuItem ? "Abre menu" : "Valor";
        fieldValue.PlaceholderText = rule?.Action == ReplyAction.MenuItem ? "Rótulo exato do botão que abre o menu (opcional)" : "Valor que será preenchido";
        fieldValue.AccessibleName = rule?.Action == ReplyAction.MenuItem ? "Rótulo do botão que abre o menu" : "Valor do campo do formulário";
    }

    private void ChooseFiles()
    {
        if (attachments is null || branchIndex < 0) return;
        using var picker = new OpenFileDialog { Title = "Selecionar arquivos da saída", Multiselect = true, CheckFileExists = true,
            Filter = "Todos os arquivos (*.*)|*.*" };
        if (picker.ShowDialog(this) != DialogResult.OK) return;
        try { SetFiles(attachments.Remember(picker.FileNames)); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            note.Text = $"Não foi possível configurar os arquivos. {ex.Message}";
        }
    }

    private void SetFiles(IReadOnlyList<FlowAttachment>? files)
    {
        if (branchIndex < 0 || Active.Branches[branchIndex].Action != ReplyAction.Files) return;
        var branch = Active.Branches[branchIndex] with { Files = files };
        Active.Branches[branchIndex] = branch;
        UpdateRuleFields(branch);
        MarkDirty();
        Present();
    }

    private void AddBranch()
    {
        var items = Active.Branches;
        if (items.Count >= RuleEngine.MaxBranchesPerStage || flow.Stages.Sum(stage => stage.Branches.Count) >= RuleEngine.MaxBranches)
        {
            note.Text = "O fluxo atingiu o limite de saídas.";
            return;
        }
        items.Add(new ReplyRule($"Saída {items.Count + 1}", RuleOperator.Contains, "", ""));
        MarkDirty();
        SelectBranch(items.Count - 1);
        match.Focus();
    }

    private void RemoveBranch()
    {
        if (branchIndex < 0) return;
        canvas.CancelConnection();
        Active.Branches.RemoveAt(branchIndex);
        MarkDirty();
        SelectBranch(branchIndex);
    }

    private void MoveBranch(int delta)
    {
        var items = Active.Branches;
        var target = branchIndex + delta;
        if (branchIndex < 0 || target < 0 || target >= items.Count) return;
        canvas.CancelConnection();
        (items[target], items[branchIndex]) = (items[branchIndex], items[target]);
        MarkDirty();
        SelectBranch(target);
    }

    private void AddStage(bool connect)
    {
        if (flow.Stages.Count >= RuleEngine.MaxStages)
        {
            note.Text = $"O limite é de {RuleEngine.MaxStages} entradas.";
            return;
        }
        var origin = Active;
        var output = origin.FullScript is not null ? origin.FullScriptOutputSide :
            branchIndex >= 0 ? origin.Branches[branchIndex].OutputSide : PortSide.Bottom;
        var point = connect ? canvas.TargetPoint(origin, output) : canvas.NewStagePoint();
        var stage = new FlowStage(Guid.NewGuid(), $"Bloco {flow.Stages.Count + 1}",
            Math.Clamp(point.X, -RuleEngine.MaxCoordinate, RuleEngine.MaxCoordinate),
            Math.Clamp(point.Y, -RuleEngine.MaxCoordinate, RuleEngine.MaxCoordinate), [], WaitForInput: true);
        if (connect && origin.FullScript is not null)
            UpdateStage(origin with { FullScriptTarget = stage.Id });
        else if (connect && branchIndex >= 0)
            origin.Branches[branchIndex] = origin.Branches[branchIndex] with { NextStageId = stage.Id };
        flow.Stages.Add(stage);
        MarkDirty();
        SelectStage(stage.Id, locate: true);
        name.Focus();
        name.SelectAll();
    }

    private void UpdateStage(FlowStage stage)
    {
        flow.Stages[flow.Stages.FindIndex(item => item.Id == stage.Id)] = stage;
        Present();
    }

    private void DeleteStage()
    {
        if (flow.Stages.Count <= 1) return;
        if (MessageBox.Show(this, $"Excluir “{Active.Name}” e suas ligações?", "Excluir entrada", MessageBoxButtons.YesNo,
            MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        flow.Stages.Remove(Active);
        for (var i = 0; i < flow.Stages.Count; i++)
        {
            var stage = flow.Stages[i];
            if (stage.FullScriptTarget == selected)
                flow.Stages[i] = stage with { FullScriptTarget = null };
        }
        foreach (var stage in flow.Stages)
            for (var i = 0; i < stage.Branches.Count; i++)
                if (stage.Branches[i].NextStageId == selected)
                    stage.Branches[i] = stage.Branches[i] with { NextStageId = null };
        if (flow.StartStageId == selected) flow = flow with { StartStageId = flow.Stages[0].Id };
        MarkDirty();
        SelectStage(flow.StartStageId);
    }

    private void MarkDirty(bool affectsRules = true)
    {
        dirty = true;
        note.Text = scratchContext is null ? "Alterações pendentes de salvar." : "Rascunho atualizado. Use Copiar bloco para levar ao canvas.";
        if (affectsRules || scratchContext is not null) Changed?.Invoke(this, EventArgs.Empty);
    }

    private void RefreshFlows()
    {
        flowPicker.Items.Clear();
        flowPicker.Items.AddRange(library.Flows.Cast<object>().ToArray());
        flowPicker.SelectedItem = library.GetActive();
    }

    private void OpenActive()
    {
        flow = library.GetActive().Flow.Copy();
        dirty = false;
        RefreshFlows();
        SelectStage(flow.StartStageId);
        var viewport = viewports.GetValueOrDefault(library.ActiveId) ?? (!hasSavedLibrary ? viewports.GetValueOrDefault(Guid.Empty) : null);
        if (viewport is null || !canvas.RestoreViewport(viewport)) canvas.Fit();
        else viewports[library.ActiveId] = viewport;
        note.Text = "";
    }

    private void SaveViewport()
    {
        viewportTimer?.Stop();
        if (!viewportDirty) return;
        try
        {
            var activeIds = library.Flows.Select(item => item.Id).ToHashSet();
            LocalJson.Write(ViewportPath, viewports.Where(item => activeIds.Contains(item.Key) || item.Key == Guid.Empty)
                .ToDictionary(item => item.Key, item => item.Value));
            viewportDirty = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && viewportTimer is not null && !IsDisposed)
        {
            SaveViewport();
            viewportTimer.Dispose();
        }
        base.Dispose(disposing);
    }

    private bool Commit(FlowLibrary next)
    {
        try
        {
            next.Save(directory);
            if (!hasSavedLibrary && viewports.ContainsKey(next.ActiveId)) viewportDirty = true;
            library = next;
            hasSavedLibrary = true;
            return true;
        }
        catch (Exception ex) { note.Text = $"Falha ao salvar. {ex.Message}"; return false; }
    }

    private bool ValidatePatterns()
    {
        var problem = flow.Stages.FirstOrDefault(stage => stage.FullScript is null && stage.Branches.Any(rule => rule.Operator == RuleOperator.Regex &&
            !string.IsNullOrWhiteSpace(rule.Match) && !RuleEngine.IsRegexTemplate(rule.Match) && !RuleEngine.IsValidRegex(rule.Match)));
        if (problem is null) return true;
        note.Text = $"Corrija a regex em “{problem.Name}”.";
        return false;
    }

    private bool SaveActive(bool confirm = false)
    {
        if (!ValidatePatterns()) return false;
        var entries = library.Flows.Select(item => item.Id == library.ActiveId ? item with { Flow = flow.Copy() } : item).ToList();
        if (!Commit(library with { Flows = entries })) return false;
        dirty = false;
        RefreshFlows();
        note.Text = "Fluxo salvo.";
        if (confirm)
            MessageBox.Show(this, "Alterações salvas com sucesso.", "Fluxo salvo", MessageBoxButtons.OK, MessageBoxIcon.Information);
        return true;
    }

    private bool CanLeave()
    {
        if (!dirty) return true;
        return MessageBox.Show(this, "Salvar as alterações deste fluxo antes de continuar?", "Alterações pendentes",
            MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question) switch
        {
            DialogResult.Yes => SaveActive(),
            DialogResult.No => true,
            _ => false,
        };
    }

    private void SwitchFlow()
    {
        if (flowPicker.SelectedItem is not NamedFlow target || target.Id == library.ActiveId) return;
        if (!CanLeave() || !Commit(library with { ActiveId = target.Id }))
        {
            flowPicker.SelectedItem = library.GetActive();
            return;
        }
        OpenActive();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private string? AskName(string title, string initial, Guid? id = null)
    {
        var input = Microsoft.VisualBasic.Interaction.InputBox("Nome do fluxo", title, initial).Trim();
        if (input.Length == 0) return null;
        if (input.Length > RuleEngine.MaxName || library.Flows.Any(item => item.Id != id &&
            string.Equals(item.Name, input, StringComparison.CurrentCultureIgnoreCase)))
        {
            note.Text = "Use um nome de fluxo único, com até 60 caracteres.";
            return null;
        }
        return input;
    }

    private void CreateFlow()
    {
        if (library.Flows.Count >= FlowLibrary.MaxFlows) { note.Text = $"O limite é de {FlowLibrary.MaxFlows} fluxos."; return; }
        var title = AskName("Novo fluxo", "");
        if (title is null || !CanLeave()) return;
        var item = new NamedFlow(Guid.NewGuid(), title, ReplyFlow.Empty);
        if (!Commit(library with { ActiveId = item.Id, Flows = [..library.Flows, item] })) return;
        OpenActive();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void RenameFlow()
    {
        var active = library.GetActive();
        var title = AskName("Renomear fluxo", active.Name, active.Id);
        if (title is null || title == active.Name) return;
        var entries = library.Flows.Select(item => item.Id == active.Id ? item with { Name = title } : item).ToList();
        if (!Commit(library with { Flows = entries })) return;
        RefreshFlows();
        note.Text = "Fluxo renomeado.";
    }

    private void DeleteFlow()
    {
        var active = library.GetActive();
        if (MessageBox.Show(this, $"Excluir “{active.Name}” e suas entradas?", "Excluir fluxo",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        var remaining = library.Flows.Where(item => item.Id != active.Id).ToList();
        var next = remaining.Count > 0 ? library with { ActiveId = remaining[0].Id, Flows = remaining } : FlowLibrary.Create();
        if (!Commit(next)) return;
        OpenActive();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Import()
    {
        using var dialog = new OpenFileDialog { Filter = "Fluxo JSON (*.json)|*.json", CheckFileExists = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var imported = FlowFormat.Load(dialog.FileName);
            if (!CanLeave()) return;
            flow = imported;
            SelectStage(flow.StartStageId);
            canvas.Fit();
            MarkDirty();
            note.Text = "Fluxo importado. Salve para manter este fluxo.";
        }
        catch (Exception ex) { note.Text = $"Falha ao importar. {ex.Message}"; }
    }

    private void Export()
    {
        using var dialog = new SaveFileDialog { Filter = "Fluxo JSON (*.json)|*.json", FileName = "fluxo-whatsbrowser.json" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try { FlowFormat.Save(dialog.FileName, flow); note.Text = "Fluxo exportado."; }
        catch (Exception ex) { note.Text = $"Falha ao exportar. {ex.Message}"; }
    }

    private void TestFlow(bool interval)
    {
        if (!ValidatePatterns()) return;
        var snapshot = Snapshot;
        using var test = new FlowTester(snapshot, interval ? selected : null, LiveTestRequested is not null);
        if (test.ShowDialog(this) == DialogResult.Retry && test.Interval is { } range)
            LiveTestRequested?.Invoke(snapshot, range.Start, range.End);
    }

    private sealed record Target(Guid? Id, string Name)
    {
        public override string ToString() => Name;
    }
}
