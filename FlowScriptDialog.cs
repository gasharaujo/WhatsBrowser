namespace WhatsBrowser;

internal sealed class FlowScriptDialog : Form
{
    private readonly CheckBox enabled = new() { Text = "Usar script completo neste bloco", Dock = DockStyle.Fill };
    private readonly JavaScriptEditor code;

    public FlowScriptDialog(FlowStage stage, bool full)
    {
        Text = $"{(full ? "Script completo" : "Script pré-saída")} · {stage.Name}";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(740, 470);
        MinimumSize = new Size(550, 390);
        Font = new Font("Segoe UI", 10);
        BackColor = Color.White;
        code = new JavaScriptEditor((full ? stage.FullScript : stage.PreScript) ?? "");
        enabled.Checked = full;
        if (full && stage.FullScript is null)
            enabled.Text = "Ativar script completo ao aplicar";
        var cheatSheet = Ui.Button("Cheat sheet");
        cheatSheet.Anchor = AnchorStyles.Right;
        cheatSheet.Click += (_, _) => ShowCheatSheet();
        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        if (full) header.Controls.Add(enabled, 0, 0);
        header.Controls.Add(cheatSheet, 1, 0);
        var help = new Label
        {
            Dock = DockStyle.Fill, ForeColor = Ui.Muted, TextAlign = ContentAlignment.MiddleLeft,
            Text = "Ctrl+Espaço abre as sugestões. Use as setas e Enter ou Tab para escolher.",
        };
        var apply = Ui.Button("Aplicar", primary: true);
        var cancel = Ui.Button("Cancelar");
        apply.DialogResult = DialogResult.OK;
        cancel.DialogResult = DialogResult.Cancel;
        CancelButton = cancel;
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        buttons.Controls.AddRange([apply, cancel]);
        var limit = new Label { AutoSize = true, ForeColor = Ui.Alert, Margin = new Padding(4, 8, 0, 0) };
        buttons.Controls.Add(limit);
        void CheckLength()
        {
            apply.Enabled = full && !enabled.Checked || code.TextLength <= RuleEngine.MaxScript;
            limit.Text = apply.Enabled ? "" : $"Limite de {RuleEngine.MaxScript:N0} caracteres";
        }
        code.TextChanged += (_, _) => CheckLength();
        enabled.CheckedChanged += (_, _) => CheckLength();
        CheckLength();
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(12) };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        layout.Controls.Add(header, 0, 0);
        layout.Controls.Add(help, 0, 1);
        layout.Controls.Add(code, 0, 2);
        layout.Controls.Add(buttons, 0, 3);
        Controls.Add(layout);
        ActiveControl = code;
    }

    public string? Script(bool full) => full && !enabled.Checked ? null : code.Text.Trim();

    private void ShowCheatSheet()
    {
        using var dialog = new Form
        {
            Text = "Cheat sheet · WhatsBrowser", StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(630, 620), MinimumSize = new Size(440, 390),
            Font = Font, BackColor = Color.White, ShowInTaskbar = false,
        };
        var reference = new RichTextBox
        {
            Dock = DockStyle.Fill, ReadOnly = true, BackColor = Color.White, ForeColor = Ui.Ink,
            BorderStyle = BorderStyle.None, DetectUrls = false, ScrollBars = RichTextBoxScrollBars.Vertical,
        };
        using var commandFont = new Font("Consolas", 10, FontStyle.Bold);
        var entries = new (string Syntax, string Description)[]
        {
            ("Message · input", "Message contém o texto original. input contém a entrada tratada."),
            ("options · fields", "options contém cada opção como [rótulo, descrição] ou [rótulo]. fields contém os nomes e tipos dos campos da tela atual do formulário."),
            ("""send("Olá!")""", "Envia o texto na conversa aberta da execução."),
            ("menu(2) · munu(2)", "Seleciona a segunda resposta rápida ou opção da lista. A numeração começa em 1. Se a lista pedir confirmação, o app aciona o envio."),
            ("flow()", "Aciona Avançar ou Continuar com os valores atuais. Na tela de confirmação, aciona Enviar."),
            ("""flow({Nome: "Ana", "Tipo de veículo": 2})""", "Preenche pelos nomes em fields e avança. Em rádio, use o índice a partir de 1 ou o rótulo entre aspas, como \"Novo\"."),
            ("""flow("Ana", "Novo")""", "Preenche na ordem em que os campos aparecem e avança. Os campos após a última resposta mantêm o valor atual."),
            ("sleep(0.5)", "Espera meio segundo antes da próxima ação. O tempo é informado em segundos e aceita frações."),
            ("""setvar("pedido", {cliente: {nome: "Ana"}})""", "Salva uma variável da execução. Use {{pedido[cliente][nome]}} em textos, condições e seleção de opção."),
            ("console.log(fields) · console.info(options)", "Registra valores na aba Console da simulação. Também aceita console.warn e console.error."),
            ("return input.trim()", "Retorna um texto para as condições após o script pré-saída ou para o próximo bloco que reutilizar a entrada."),
        };
        foreach (var (syntax, description) in entries)
        {
            reference.SelectionFont = commandFont;
            reference.AppendText(syntax + "\n");
            reference.SelectionFont = Font;
            reference.AppendText(description + "\n\n");
        }
        reference.Select(0, 0);
        var close = Ui.Button("Fechar", primary: true);
        close.DialogResult = DialogResult.OK;
        dialog.AcceptButton = close;
        dialog.CancelButton = close;
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 42, FlowDirection = FlowDirection.RightToLeft };
        footer.Controls.Add(close);
        var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14) };
        body.Controls.Add(reference);
        body.Controls.Add(footer);
        dialog.Controls.Add(body);
        dialog.ActiveControl = close;
        dialog.ShowDialog(this);
    }
}
