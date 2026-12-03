namespace WhatsBrowser;

internal sealed class InteractionsPanel : UserControl
{
    private readonly Button read = Ui.Button("Ler conversa");
    private readonly Button simulate = Ui.Button("Simular bloco");
    private readonly Button apply = Ui.Button("Usar seleção", primary: true);
    private readonly Label heading = new() { Dock = DockStyle.Fill, ForeColor = Ui.Ink, Text = "Interações da conversa", AutoEllipsis = true };
    private readonly TextBox message = new()
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Visible = false,
        AccessibleName = "Texto da última mensagem recebida",
    };
    private readonly ListBox options = new() { Dock = DockStyle.Fill, IntegralHeight = false, AccessibleName = "Controles disponíveis" };
    private readonly TextBox value = new() { Dock = DockStyle.Fill, AccessibleName = "Valor para o campo selecionado", MaxLength = RuleEngine.MaxReply };
    private readonly Label help = new() { Dock = DockStyle.Fill, ForeColor = Ui.Muted, Text = "Leia a conversa para ver o texto e as opções da última mensagem recebida." };
    private InteractiveView? view;
    private bool available;
    private readonly RowStyle messageRow = new(SizeType.Absolute, 0);

    public event Func<Task>? ReadRequested;
    public event Func<Task>? SimulateRequested;
    public event Func<InteractiveView, InteractiveOption, string, Task>? UseRequested;

    public InteractionsPanel()
    {
        Dock = DockStyle.Fill;
        BackColor = Color.White;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 7 };
        foreach (var height in new[] { 32, 46, 36 }) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        layout.RowStyles.Add(messageRow);
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        heading.Font = new Font("Segoe UI", 12, FontStyle.Bold);
        layout.Controls.Add(heading, 0, 0);
        layout.Controls.Add(help, 0, 1);
        var commands = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
        commands.Controls.AddRange([read, simulate]);
        layout.Controls.Add(commands, 0, 2);
        layout.Controls.Add(message, 0, 3);
        layout.Controls.Add(options, 0, 4);
        layout.Controls.Add(value, 0, 5);
        layout.Controls.Add(apply, 0, 6);
        Controls.Add(layout);
        options.SelectedIndexChanged += (_, _) => UpdateSelection();
        read.Click += async (_, _) => { if (ReadRequested is { } handler) await handler(); };
        simulate.Click += async (_, _) => { if (SimulateRequested is { } handler) await handler(); };
        apply.Click += async (_, _) =>
        {
            if (view is { } current && options.SelectedItem is Entry item && UseRequested is { } handler)
                await handler(current, item.Option, item.Option.Kind == "field" ? value.Text : "");
        };
        UpdateSelection();
    }

    public void SetAvailable(bool enabled)
    {
        available = enabled;
        UpdateSelection();
    }

    public void Present(InteractiveView? current, string status)
    {
        view = current;
        heading.Text = current?.Title ?? "Interações da conversa";
        help.Text = status;
        message.Text = current?.Text?.ReplaceLineEndings(Environment.NewLine) ?? "";
        message.Visible = message.Text.Length > 0;
        messageRow.Height = message.Text.Length > 0 ? 94 : 0;
        options.Items.Clear();
        if (current is not null) options.Items.AddRange(current.Options.Select(option => new Entry(option)).Cast<object>().ToArray());
        value.Clear();
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        var item = (options.SelectedItem as Entry)?.Option;
        read.Enabled = simulate.Enabled = available;
        value.Enabled = available && item?.Kind == "field";
        value.PlaceholderText = item?.Kind == "field" ? "Digite o valor que deseja preencher" : "Selecione um campo para digitar";
        apply.Enabled = available && item is not null;
        apply.Text = item?.Kind switch
        {
            "button" => "Responder",
            "menu" => "Abrir menu",
            "flow" => "Abrir formulário",
            "field" => "Preencher",
            "confirm" => "Confirmar envio",
            _ => "Usar seleção",
        };
    }

    private sealed record Entry(InteractiveOption Option)
    {
        public override string ToString() => Option.Kind switch
        {
            "button" => $"Resposta rápida  ·  {Option.Label}",
            "menu" => $"Menu  ·  {Option.Label}",
            "flow" => $"Formulário  ·  {Option.Label}",
            "field" => $"Campo  ·  {Option.Label}",
            _ => Option.Label,
        };
    }
}
