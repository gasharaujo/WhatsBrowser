namespace WhatsBrowser;

internal sealed class FlowScriptDialog : Form
{
    private readonly CheckBox enabled = new() { Text = "Usar script completo neste bloco", Dock = DockStyle.Fill };
    private readonly TextBox code = new()
    {
        Dock = DockStyle.Fill, Multiline = true, AcceptsReturn = true, AcceptsTab = true, WordWrap = false,
        Font = new Font("Consolas", 11), ScrollBars = ScrollBars.Both, MaxLength = RuleEngine.MaxScript,
        AccessibleName = "Código JavaScript",
    };

    public FlowScriptDialog(FlowStage stage, bool full)
    {
        Text = $"{(full ? "Script completo" : "Script pré-saída")} · {stage.Name}";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(740, 470);
        MinimumSize = new Size(550, 390);
        Font = new Font("Segoe UI", 10);
        BackColor = Color.White;
        code.Text = (full ? stage.FullScript : stage.PreScript)?.ReplaceLineEndings(Environment.NewLine) ?? "";
        code.PlaceholderText = full ? """send("Olá!");""" : """setvar("nome", Message.trim());""";
        enabled.Checked = full;
        if (full && stage.FullScript is null)
            enabled.Text = "Ativar script completo ao aplicar";
        var help = new Label
        {
            Dock = DockStyle.Fill, ForeColor = Ui.Muted,
            Text = "Globais  Message   options   fields\n" +
                """Ações  send("texto")   menu(1)   flow({Nome: "Ana"})""" + "\n" +
                """Variáveis  setvar("pessoa", {nome: "Ana"}) → {{pessoa[nome]}} nas saídas""",
        };
        var apply = Ui.Button("Aplicar", primary: true);
        var cancel = Ui.Button("Cancelar");
        apply.DialogResult = DialogResult.OK;
        cancel.DialogResult = DialogResult.Cancel;
        CancelButton = cancel;
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        buttons.Controls.AddRange([apply, cancel]);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(12) };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, full ? 32 : 0));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 68));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        if (full) layout.Controls.Add(enabled, 0, 0);
        layout.Controls.Add(help, 0, 1);
        layout.Controls.Add(code, 0, 2);
        layout.Controls.Add(buttons, 0, 3);
        Controls.Add(layout);
        ActiveControl = code;
    }

    public string? Script(bool full) => full && !enabled.Checked ? null : code.Text.Trim();
}
