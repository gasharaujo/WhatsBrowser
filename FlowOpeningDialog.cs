namespace WhatsBrowser;

internal static class FlowOpeningDialog
{
    public static FlowOpening? Edit(IWin32Window owner, FlowOpening? opening)
    {
        using var dialog = CreateWindow("Mensagem inicial do fluxo");
        var enabled = new CheckBox
        {
            Dock = DockStyle.Fill, Text = "Configurar mensagem inicial",
            Checked = opening?.Enabled ?? true,
        };
        var immediate = new CheckBox
        {
            Dock = DockStyle.Fill, Text = "Enviar ao iniciar a automação, sem confirmação",
            Checked = opening?.SendWithoutConfirmation ?? false, Enabled = enabled.Checked,
        };
        var text = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical,
            MaxLength = RuleEngine.MaxReply, AccessibleName = "Texto da mensagem inicial",
            PlaceholderText = "Ex. Olá! Como posso ajudar?", Text = opening?.Text ?? "",
        };
        var footer = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        var save = Ui.Button("Aplicar", primary: true);
        save.Click += (_, _) =>
        {
            if (enabled.Checked && string.IsNullOrWhiteSpace(text.Text))
            {
                text.Focus();
                return;
            }
            dialog.DialogResult = DialogResult.OK;
        };
        save.Enabled = !enabled.Checked || !string.IsNullOrWhiteSpace(text.Text);
        enabled.CheckedChanged += (_, _) =>
        {
            save.Enabled = !enabled.Checked || !string.IsNullOrWhiteSpace(text.Text);
            immediate.Enabled = enabled.Checked;
        };
        text.TextChanged += (_, _) => save.Enabled = !enabled.Checked || !string.IsNullOrWhiteSpace(text.Text);
        var cancel = Ui.Button("Cancelar");
        cancel.DialogResult = DialogResult.Cancel;
        footer.Controls.AddRange([save, cancel]);
        var layout = CreateLayout(36);
        layout.RowCount = 4;
        layout.RowStyles.Insert(2, new RowStyle(SizeType.Absolute, 33));
        layout.Controls.Add(enabled, 0, 0);
        layout.Controls.Add(text, 0, 1);
        layout.Controls.Add(immediate, 0, 2);
        layout.Controls.Add(footer, 0, 3);
        dialog.Controls.Add(layout);
        dialog.AcceptButton = save;
        dialog.CancelButton = cancel;
        return dialog.ShowDialog(owner) == DialogResult.OK ? new FlowOpening(enabled.Checked, text.Text.Trim(), immediate.Checked) : null;
    }

    public sealed record Activation(bool SendOpening, bool IncludeLatest);

    public static Activation? Confirm(IWin32Window owner, string chatTitle, string? message, string? interval = null)
    {
        using var dialog = CreateWindow(interval is null ? "Ativar fluxo" : "Executar trecho no WhatsApp");
        var description = new Label
        {
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Ui.Ink,
            Text = interval is not null ? $"Executar {interval} em {chatTitle}? As ações do trecho serão aplicadas à conversa."
                : message is null ? $"Executar o fluxo para novas mensagens em {chatTitle}?"
                : $"Ativar o fluxo em {chatTitle}. Você pode começar enviando a mensagem abaixo.",
        };
        var preview = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
            Text = message ?? "", AccessibleName = "Prévia da mensagem inicial",
        };
        var includeLatest = new CheckBox { Text = interval is null ? "Processar também a última mensagem interativa recebida"
            : "Processar também a última mensagem recebida", Dock = DockStyle.Fill };
        var footer = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        var send = Ui.Button("Enviar e ativar", primary: true);
        send.DialogResult = DialogResult.Yes;
        var activate = Ui.Button(interval is not null ? "Executar trecho" : message is null ? "Ativar" : "Só ativar", primary: message is null);
        activate.DialogResult = DialogResult.No;
        var cancel = Ui.Button("Cancelar");
        cancel.DialogResult = DialogResult.Cancel;
        if (message is not null) footer.Controls.Add(send);
        footer.Controls.AddRange([activate, cancel]);
        var layout = CreateLayout(52);
        layout.RowCount = 4;
        layout.RowStyles.Insert(2, new RowStyle(SizeType.Absolute, 31));
        if (message is null)
        {
            dialog.ClientSize = new Size(520, 157);
            dialog.MinimumSize = new Size(440, 190);
        }
        layout.Controls.Add(description, 0, 0);
        if (message is not null) layout.Controls.Add(preview, 0, 1);
        layout.Controls.Add(includeLatest, 0, 2);
        layout.Controls.Add(footer, 0, 3);
        includeLatest.CheckedChanged += (_, _) => send.Enabled = !includeLatest.Checked;
        dialog.Controls.Add(layout);
        dialog.CancelButton = cancel;
        dialog.ActiveControl = cancel;
        return dialog.ShowDialog(owner) switch
        {
            DialogResult.Yes => new Activation(true, false),
            DialogResult.No => new Activation(false, includeLatest.Checked),
            _ => null,
        };
    }

    private static Form CreateWindow(string title) => new()
    {
        Text = title, Font = new Font("Segoe UI", 10), StartPosition = FormStartPosition.CenterParent,
        ClientSize = new Size(520, 232), MinimumSize = new Size(440, 245), ShowInTaskbar = false,
        MaximizeBox = false, MinimizeBox = false, BackColor = Color.White,
    };

    private static TableLayoutPanel CreateLayout(int headerHeight)
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(12) };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, headerHeight));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        return layout;
    }
}
