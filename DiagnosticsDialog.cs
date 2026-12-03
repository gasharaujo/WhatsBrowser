namespace WhatsBrowser;

internal sealed class DiagnosticsDialog : Form
{
    public DiagnosticsDialog(AutomationDiagnostics diagnostics, Func<Task> capture, Func<Task> waitForCapture)
    {
        Text = "Diagnóstico · WhatsBrowser";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(785, 485);
        MinimumSize = new Size(570, 355);
        Font = new Font("Segoe UI", 10);
        BackColor = Color.White;
        ShowInTaskbar = false;
        var captureButton = Ui.Button("Capturar controles atuais");
        var export = Ui.Button("Salvar relatório…", primary: true);
        var feedback = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Ui.Muted };
        var help = new Label
        {
            Dock = DockStyle.Fill, ForeColor = Ui.Muted,
            Text = "O relatório inclui as pausas da automação e a estrutura dos controles do WhatsApp. Textos, nomes, números e respostas da conversa ficam ocultos.",
        };
        var log = new TextBox
        {
            AccessibleName = "Eventos recentes", Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
            WordWrap = false, ScrollBars = ScrollBars.Both, BackColor = Ui.Canvas, Font = new Font("Consolas", 10),
        };
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        toolbar.Controls.AddRange([captureButton, export]);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 4 };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 53));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        layout.Controls.Add(help, 0, 0);
        layout.Controls.Add(toolbar, 0, 1);
        layout.Controls.Add(log, 0, 2);
        layout.Controls.Add(feedback, 0, 3);
        Controls.Add(layout);

        var refreshNeeded = true;
        void InvalidateLog(object? sender, EventArgs args) => refreshNeeded = true;
        void RefreshLog()
        {
            if (!refreshNeeded || log.Focused && log.SelectionLength > 0) return;
            refreshNeeded = false;
            log.Text = diagnostics.Recent();
            log.SelectionStart = log.TextLength;
            log.ScrollToCaret();
            if (diagnostics.SaveFailed) feedback.Text = "O histórico local não pôde ser salvo. Você ainda pode exportar esta sessão.";
        }
        var refresh = new System.Windows.Forms.Timer { Interval = 500 };
        refresh.Tick += (_, _) => RefreshLog();
        diagnostics.Changed += InvalidateLog;
        FormClosed += (_, _) =>
        {
            diagnostics.Changed -= InvalidateLog;
            refresh.Dispose();
        };
        Shown += (_, _) => { RefreshLog(); refresh.Start(); };

        captureButton.Click += async (_, _) =>
        {
            captureButton.Enabled = export.Enabled = false;
            feedback.Text = "Lendo os controles visíveis…";
            try
            {
                await capture();
                if (!IsDisposed) feedback.Text = "Tentativa de captura registrada. O resultado aparece na lista.";
            }
            finally
            {
                if (!IsDisposed) captureButton.Enabled = export.Enabled = true;
            }
        };
        export.Click += async (_, _) =>
        {
            captureButton.Enabled = export.Enabled = false;
            try
            {
                await waitForCapture();
                if (IsDisposed) return;
                using var picker = new SaveFileDialog
                {
                    Title = "Salvar diagnóstico do WhatsBrowser", Filter = "Relatório JSON (*.json)|*.json",
                    FileName = $"WhatsBrowser-diagnostico-{DateTime.Now:yyyyMMdd-HHmmss}.json", DefaultExt = "json",
                };
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                await File.WriteAllTextAsync(picker.FileName, diagnostics.Report());
                if (!IsDisposed) feedback.Text = "Relatório salvo. Você pode anexá-lo no chat.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (!IsDisposed) feedback.Text = "Não foi possível gravar o relatório nesse local.";
            }
            finally
            {
                if (!IsDisposed) captureButton.Enabled = export.Enabled = true;
            }
        };
        ActiveControl = export;
    }
}
