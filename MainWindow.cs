using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace WhatsBrowser;

internal sealed class MainWindow : Form
{
    private const string WhatsAppUrl = "https://web.whatsapp.com/";
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private readonly WebView2 web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.White };
    private readonly Button prepare = Ui.Button("Preparar resposta");
    private readonly Button activate = Ui.Button("Ativar automático", primary: true);
    private readonly Button reload = Ui.Button("Recarregar");
    private readonly Button print = Ui.Button("Print da conversa");
    private readonly Label activity = new()
    {
        Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft,
        Padding = new Padding(14, 0, 10, 0), ForeColor = Ui.Muted,
    };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 700 };
    private readonly string dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WhatsBrowser");
    private readonly RuleEditor editor;
    private readonly QuickReplyPanel quickReplies;
    private readonly InteractionsPanel interactionsPanel = new();
    private readonly WhatsAppSender sender;
    private readonly WhatsAppInteractions interactions;
    private readonly WhatsAppBlockActions blockActions;
    private readonly string script;
    private readonly WhatsAppFlowFrames flowFrames;
    private MatchSession? session;
    private bool ready;
    private bool busy;
    private bool closing;
    private bool whatsAppHidden;
    private readonly SimulationDraftStore simulationDrafts;

    public MainWindow()
    {
        using (var resource = typeof(MainWindow).Assembly.GetManifestResourceStream("WhatsAppBridge.js")!)
        using (var reader = new StreamReader(resource))
            script = reader.ReadToEnd();
        flowFrames = new WhatsAppFlowFrames(script);

        Text = "WhatsBrowser";
        BackColor = Color.White;
        Font = new Font("Segoe UI", 10);
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(1050, 670);
        Size = new Size(1440, 900);
        AutoScaleMode = AutoScaleMode.Dpi;
        editor = new RuleEditor(dataDir);
        simulationDrafts = new SimulationDraftStore(dataDir);
        quickReplies = new QuickReplyPanel(dataDir);
        sender = new WhatsAppSender(CallAsync, DispatchInputAsync);
        interactions = new WhatsAppInteractions(CallAsync, EscapeMenuAsync, flowFrames, DispatchInputAsync);
        blockActions = new WhatsAppBlockActions(interactions,
            (reply, token, message, isCurrent) => SendScopedAsync(reply, token, message, isCurrent), DescribeResult);
        quickReplies.SendRequested += SendQuickReplyAsync;
        interactionsPanel.ReadRequested += ReadInteractionsAsync;
        interactionsPanel.SimulateRequested += SimulateBlockAsync;
        interactionsPanel.UseRequested += UseInteractionAsync;
        editor.Changed += (_, _) =>
        {
            if (session is not null) Stop("Automático pausado porque o fluxo mudou.");
        };

        var shell = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1, Margin = Padding.Empty };
        shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 65));
        shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 37));
        shell.Controls.Add(CreateHeader(), 0, 0);
        var workspace = new SplitContainer
        {
            Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Ui.Border, Size = new Size(1300, 700),
            Panel1MinSize = 430, Panel2MinSize = 420, SplitterDistance = 565, SplitterWidth = 6,
        };
        var tabs = new TabControl { Dock = DockStyle.Fill, Margin = new Padding(0, 1, 1, 1) };
        var rulesTab = new TabPage("Fluxos");
        rulesTab.Controls.Add(editor);
        var repliesTab = new TabPage("Respostas prontas");
        repliesTab.Controls.Add(quickReplies);
        var interactionsTab = new TabPage("Interações");
        interactionsTab.Controls.Add(interactionsPanel);
        var browser = new WebBrowserPanel(dataDir);
        var browserTab = new TabPage("Web");
        browserTab.Controls.Add(browser);
        tabs.TabPages.AddRange([rulesTab, repliesTab, interactionsTab, browserTab]);
        web.Margin = new Padding(0, 1, 0, 1);
        workspace.Panel1.BackColor = Color.White;
        workspace.Panel1.Controls.Add(tabs);
        workspace.Panel2.Controls.Add(web);
        shell.Controls.Add(workspace, 0, 1);
        shell.Controls.Add(activity, 0, 2);
        Controls.Add(shell);

        void UpdateWorkspace()
        {
            whatsAppHidden = tabs.SelectedTab == browserTab || tabs.SelectedTab == rulesTab && editor.CanvasExpanded;
            if (whatsAppHidden && session is not null) Stop("Automático pausado. Volte ao WhatsApp para ativá-lo.");
            workspace.Panel2Collapsed = whatsAppHidden;
            UpdateButtons();
        }

        editor.CanvasExpandedChanged += (_, _) => UpdateWorkspace();
        tabs.SelectedIndexChanged += async (_, _) =>
        {
            UpdateWorkspace();
            if (tabs.SelectedTab == browserTab) await browser.ActivateAsync();
            else if (tabs.SelectedTab == rulesTab) editor.FocusCanvas();
        };

        prepare.Click += async (_, _) => await PrepareLatestAsync();
        print.Click += async (_, _) => await PrintConversationAsync();
        activate.Click += async (_, _) =>
        {
            if (session is not null) Stop("Envio automático desativado.");
            else await StartAutomaticAsync();
        };
        reload.Click += (_, _) =>
        {
            Stop("Recarregando WhatsApp Web…");
            web.CoreWebView2?.Reload();
        };
        timer.Tick += async (_, _) => await TickAsync();
        FormClosing += (_, _) =>
        {
            closing = true;
            Stop("");
            browser.SaveSession();
            simulationDrafts.Flush();
        };
        FormClosed += (_, _) =>
        {
            timer.Dispose();
            simulationDrafts.Dispose();
        };
        Shown += async (_, _) => await InitializeWhatsAppAsync();
        SetStatus("Inicializando o WhatsApp Web…");
        UpdateButtons();
    }

    private Control CreateHeader()
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = new Padding(14, 8, 14, 6), Margin = Padding.Empty,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var brand = new Label
        {
            Dock = DockStyle.Fill, Text = "WhatsBrowser", TextAlign = ContentAlignment.MiddleLeft, ForeColor = Ui.Ink,
            Font = new Font(Font.FontFamily, 17, FontStyle.Bold), Margin = Padding.Empty,
        };
        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight, Anchor = AnchorStyles.Right, Margin = Padding.Empty,
        };
        actions.Controls.AddRange([reload, print, prepare, activate]);
        layout.Controls.Add(brand, 0, 0);
        layout.Controls.Add(actions, 1, 0);
        return layout;
    }

    private async Task InitializeWhatsAppAsync()
    {
        try
        {
            Directory.CreateDirectory(dataDir);
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: Path.Combine(dataDir, "WebView2"));
            if (closing) return;
            var controller = environment.CreateCoreWebView2ControllerOptions();
            controller.ProfileName = "Default";
            controller.IsInPrivateModeEnabled = false;
            await web.EnsureCoreWebView2Async(environment, controller);
            if (closing) return;

            var core = web.CoreWebView2;
            flowFrames.Attach(core);
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsWebMessageEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.NavigationStarting += (_, e) =>
            {
                if (!IsWhatsApp(e.Uri))
                {
                    e.Cancel = true;
                    return;
                }
                ready = false;
                Stop("Carregando WhatsApp Web…");
            };
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.NavigationCompleted += (_, e) =>
            {
                ready = e.IsSuccess && IsWhatsApp(core.Source);
                UpdateButtons();
                SetStatus(ready
                    ? "Vincule sua conta se aparecer o QR Code. Depois, abra uma conversa e configure as regras."
                    : $"O WhatsApp Web não carregou ({e.WebErrorStatus}). Clique em Recarregar.");
            };
            core.ProcessFailed += (_, _) =>
            {
                ready = false;
                Stop("A WebView foi interrompida. Clique em Recarregar.");
            };
            core.Navigate(WhatsAppUrl);
        }
        catch (Exception ex) when (!closing)
        {
            SetStatus($"Falha ao iniciar a WebView2. Verifique o runtime Microsoft Edge WebView2. {ex.Message}");
        }
    }

    private async Task SendQuickReplyAsync(QuickReply item)
    {
        if (!Begin()) return;
        try
        {
            var sent = await SendMessageAsync(item.Text);
            if (!closing)
                SetStatus(sent.State == "sent"
                    ? $"“{item.Title}” enviada na conversa aberta."
                    : Describe(sent.State));
        }
        catch (Exception ex)
        {
            if (!closing) SetStatus($"Falha ao enviar a resposta pronta. {ex.Message}");
        }
        finally { End(); }
    }

    private Task<PageResult> SendMessageAsync(string reply, MatchSession? active = null, IncomingMessage? message = null) =>
        SendScopedAsync(reply, active?.Token, message, () => !closing && ready && !whatsAppHidden && (active is null || session == active));

    private Task<PageResult> SendScopedAsync(string reply, Guid? token, IncomingMessage? message, Func<bool> isCurrent)
    {
        if (ActiveForm == this) web.Focus();
        var id = message?.Id;
        return sender.SendAsync(reply, token, id is "" or "preview" || id?.StartsWith("flow:", StringComparison.Ordinal) == true ? null : id, isCurrent);
    }

    private async Task EscapeMenuAsync()
    {
        await DispatchInputAsync("Input.dispatchKeyEvent", new { type = "rawKeyDown", key = "Escape", code = "Escape", windowsVirtualKeyCode = 27 });
        await DispatchInputAsync("Input.dispatchKeyEvent", new { type = "keyUp", key = "Escape", code = "Escape", windowsVirtualKeyCode = 27 });
    }

    private Task DispatchInputAsync(string method, object parameters)
    {
        var core = web.CoreWebView2;
        if (closing || !ready || core is null || !IsWhatsApp(core.Source))
            throw new InvalidOperationException("O WhatsApp Web mudou de página.");
        return core.CallDevToolsProtocolMethodAsync(method, JsonSerializer.Serialize(parameters, WebJson));
    }

    private Task ReadInteractionsAsync() => RunInteractionAsync(() => interactions.ReadAsync());

    private async Task SimulateBlockAsync()
    {
        if (!Begin()) return;
        try
        {
            var reading = true;
            PageResult preview;
            try
            {
                preview = await interactions.PreviewAsync(session is null, () => reading && !closing && ready && !whatsAppHidden)
                    .WaitAsync(TimeSpan.FromSeconds(6));
            }
            catch (TimeoutException) { preview = new PageResult { State = "interaction-preview-timeout" }; }
            finally { reading = false; }
            if (closing || whatsAppHidden) return;
            if (preview.Interaction is { } view && view.Token != Guid.Empty) interactionsPanel.Present(view, Describe(preview.State));
            string? PreviewNotice(PageResult result) => result.State is "ready" or "no-chat" or "interaction-ready" ? null :
                result.State == "interaction-frame" ? "O formulário abriu, mas a leitura do quadro ainda não retornou campos." : Describe(result.State);
            async Task<(IncomingMessage?, string?)> RefreshPreviewAsync()
            {
                var current = await interactions.PreviewAsync(false, () => !closing && ready && !whatsAppHidden);
                return (current.Latest, PreviewNotice(current));
            }
            Task<BlockTestTarget> PrepareLiveAsync(Func<bool> isCurrent)
            {
                if (session is not null) Stop("Automático pausado para executar o bloco de teste.");
                return blockActions.CaptureAsync(() => isCurrent() && !closing && ready && !whatsAppHidden);
            }
            Task<string> ApplyLiveAsync(BlockTestTarget target, FlowStep step, Func<bool> isCurrent, Action<string> status) =>
                blockActions.ExecuteTestAsync(target, step, () => isCurrent() && !closing && ready && !whatsAppHidden, status);

            using var simulator = new BlockSimulationDialog(editor.Snapshot, editor.SelectedStageId, preview.Latest, simulationDrafts.Current,
                PreviewNotice(preview), RefreshPreviewAsync, simulationDrafts, PrepareLiveAsync, ApplyLiveAsync);
            var closed = new TaskCompletionSource();
            simulator.FormClosed += (_, _) => closed.TrySetResult();
            simulator.Show(this);
            await closed.Task;
        }
        catch (Exception ex)
        {
            if (!closing) SetStatus($"Falha ao abrir o simulador. {ex.Message}");
        }
        finally { End(); }
    }

    private Task UseInteractionAsync(InteractiveView view, InteractiveOption option, string value) =>
        RunInteractionAsync(() => interactions.UseAsync(view, option, value, () => !closing && ready && !whatsAppHidden));

    private async Task RunInteractionAsync(Func<Task<PageResult>> use)
    {
        if (!Begin()) return;
        try
        {
            var result = await use();
            if (closing) return;
            var status = Describe(result.State);
            interactionsPanel.Present(result.Interaction, status);
            SetStatus(status);
        }
        catch (Exception ex)
        {
            if (!closing) SetStatus($"Não foi possível usar a interação. {ex.Message}");
        }
        finally { End(); }
    }

    private async Task PrintConversationAsync()
    {
        if (!Begin()) return;
        try
        {
            var token = Guid.NewGuid();
            var chat = await CallAsync(new { action = "print-messages", token });
            if (closing) return;
            if (chat.State != "ready" || chat.Messages is not { Count: > 0 })
            {
                SetStatus(Describe(chat.State));
                return;
            }
            using var dialog = new ConversationPrint(chat.Title, chat.Messages);
            if (dialog.ShowDialog(this) != DialogResult.OK || web.CoreWebView2 is not { } core) return;
            SetStatus("Capturando a conversa no WhatsApp Web…");
            var capture = new ConversationCapture(core, CallAsync);
            await capture.SaveAsync(token, dialog.FirstId, dialog.OutputPath, percent =>
            {
                if (!closing) SetStatus($"Capturando conversa · {percent}%");
            });
            if (!closing) SetStatus("Print da conversa salvo em PNG.");
        }
        catch (Exception ex)
        {
            if (!closing) SetStatus($"Falha ao capturar a conversa. {ex.Message}");
        }
        finally { End(); }
    }

    private async Task PrepareLatestAsync()
    {
        if (!Begin()) return;
        try
        {
            var run = CreateRun();
            if (run is null) return;
            var chat = await CallAsync(new { action = "read" });
            if (!CanUse(chat)) return;
            if (chat.Latest is not { } message || string.IsNullOrWhiteSpace(message.Text) && message.Options is not { Count: > 0 })
            {
                SetStatus("A última mensagem recebida não tem texto que possa ser lido.");
                return;
            }
            var step = await Task.Run(() => run.ProcessMessage(message.Text, message.Options ?? [])
                .FirstOrDefault(item => item.Commands.Count > 0 || item.Branch is { } branch && WhatsAppBlockActions.NeedsWhatsApp(branch)));
            if (step is null)
            {
                SetStatus("O fluxo não produziu uma resposta para preparar com a última mensagem recebida.");
                return;
            }
            var command = step.Commands.FirstOrDefault();
            var reply = command is null ? (step.Branch?.Action == ReplyAction.Text ? step.Branch.Reply : null)
                : command.Kind == "send" ? command.Text : null;
            if (reply is null)
            {
                SetStatus("Use a aba Interações para escolher a opção ou ative o fluxo para executar essa saída.");
                return;
            }
            var result = await CallAsync(new { action = "stage", token = Guid.NewGuid(), message.Id, reply = reply.Trim() });
            SetStatus(result.State == "prepared"
                ? "A resposta está no campo do WhatsApp."
                : Describe(result.State));
        }
        catch (Exception ex)
        {
            if (!closing) SetStatus($"Falha ao preparar a resposta. {ex.Message}");
        }
        finally { End(); }
    }

    private async Task StartAutomaticAsync()
    {
        if (!Begin()) return;
        try
        {
            var run = CreateRun(allowOpening: true);
            if (run is null) return;
            var token = Guid.NewGuid();
            var chat = await CallAsync(new { action = "watch-start", token });
            if (!CanUse(chat)) return;
            var title = string.IsNullOrWhiteSpace(chat.Title) ? "esta conversa" : $"“{chat.Title}”";
            var opening = run.OpeningMessage;
            var decision = run.SendOpeningImmediately
                ? new FlowOpeningDialog.Activation(true, false)
                : FlowOpeningDialog.Confirm(this, title, opening);
            if (decision is null || !ready || closing) return;

            var current = await CallAsync(new { action = "watch-arm", token, decision.IncludeLatest });
            if (!CanUse(current)) return;
            var active = new MatchSession(token, title, run);
            session = active;
            string? openingStatus = null;
            if (opening is not null && decision.SendOpening)
            {
                UpdateButtons();
                SetStatus($"Enviando a mensagem inicial em {title}…");
                var sent = await SendMessageAsync(opening, active);
                if (session != active) return;
                if (sent.State is not ("sent" or "submitted"))
                {
                    Stop($"Falha na mensagem inicial. {Describe(sent.State)}");
                    return;
                }
                openingStatus = sent.State == "sent" ? "Mensagem inicial enviada." : "Envio inicial acionado. Confirmação pendente.";
            }
            var status = $"Automático ativo em {title}. Próxima entrada: {run.Current.Name}.";
            SetStatus(openingStatus is null ? status : $"{openingStatus} {status}");
            if (run.StartsImmediately && !decision.IncludeLatest)
                await ProcessIncomingAsync(active, new IncomingMessage("", ""));
            if (session == active) timer.Start();
        }
        catch (Exception ex)
        {
            if (!closing) Stop($"Falha ao iniciar o automático. {ex.Message}");
        }
        finally { End(); }
    }

    private async Task TickAsync()
    {
        if (session is not { } active || !Begin()) return;
        try
        {
            var chat = await CallAsync(new { action = "watch-poll", token = active.Token });
            if (session != active) return;
            if (chat.State == "history")
            {
                SetStatus("Automático ativo. Vá ao fim da conversa para aguardar mensagens novas.");
                return;
            }
            if (chat.State != "ready")
            {
                Stop($"Automático pausado. {Describe(chat.State)}");
                return;
            }
            if (chat.Rebase) SetStatus($"Histórico atualizado. Aguardando uma mensagem para “{active.Run.Current.Name}”.");
            if (chat.FlowFrame is not null)
            {
                var embedded = await flowFrames.ReadAsync(chat);
                if (session != active) return;
                if (embedded.Interaction is { FrameSignature: { } signature } view && signature != active.ObservedFrame)
                {
                    active.ObservedFrame = signature;
                    var message = new IncomingMessage($"flow:frame-{++active.FrameSequence}", view.Title, view.Options);
                    await ProcessIncomingAsync(active, message, view);
                }
            }
            else active.ObservedFrame = null;
            foreach (var message in chat.Fresh ?? [])
            {
                if (session != active) return;
                if ((string.IsNullOrWhiteSpace(message.Text) && message.Options is not { Count: > 0 }) || active.Handled.Contains(message.Id)) continue;
                await ProcessIncomingAsync(active, message);
            }
        }
        catch (Exception ex)
        {
            if (!closing) Stop($"Automático pausado. {ex.Message}");
        }
        finally { End(); }
    }

    private async Task ProcessIncomingAsync(MatchSession active, IncomingMessage message, InteractiveView? view = null)
    {
        var run = active.Run;
        var input = run.Normalize(message.Text);
        var originalOptions = message.Options ?? [];
        IReadOnlyList<InteractiveOption> options = originalOptions;
        var formOpenedForReading = false;
        var visited = new HashSet<Guid>();
        bool IsCurrent() => session == active && !closing && ready;

        async Task<bool> DismissContextAsync(bool beforeSendingText = false)
        {
            if (view is null || view.Kind != "menu" && !(beforeSendingText && formOpenedForReading && view.Kind == "flow")) return true;
            var result = await interactions.DismissAsync(view, IsCurrent);
            if (!Accept(result)) return false;
            view = null;
            formOpenedForReading = false;
            return true;
        }

        bool Accept(PageResult result)
        {
            if (!IsCurrent()) return false;
            if (WhatsAppBlockActions.Succeeded(result)) return true;
            Stop($"Automático pausado. {DescribeResult(result)}");
            return false;
        }

        while (IsCurrent())
        {
            run.Visit(visited);
            var stage = run.Current;
            var readsScriptContext = stage.FullScript is not null || stage.PreScript.Length > 0 ||
                stage.Branches.Any(rule => rule.Action == ReplyAction.Script);
            var readMenu = originalOptions.Any(option => option.Kind == "menu") && (readsScriptContext ||
                stage.Branches.Any(rule => rule.Action == ReplyAction.SelectOption ||
                    stage.WaitForInput is not null && rule.Operator == RuleOperator.HasOption));
            var readForm = readsScriptContext && originalOptions.Any(option => option.Kind == "flow");
            if (view is null && message.Id.Length > 0 && (readMenu || readForm))
            {
                var result = await interactions.ReadOptionsAsync(message, active.Token, IsCurrent, openForm: readForm);
                if (!Accept(result)) return;
                view = result.Interaction;
                formOpenedForReading = view?.Kind == "flow";
                options = view?.Options ?? originalOptions;
            }
            if (view is { Kind: "flow" })
            {
                if (view.FrameSignature is { } signature) active.ObservedFrame = signature;
                else await CallAsync(new { action = "watch-consume-flow", token = active.Token, view.Signature });
            }
            var step = await Task.Run(() => run.EvaluateInput(message.Text, input, options));
            if (!IsCurrent()) return;
            if (step.ConsumesInput && message.Id.Length > 0) active.Handled.Add(message.Id);

            var submitted = false;
            async Task<bool> ApplyAsync(Func<Task<PageResult>> action)
            {
                var result = await WhatsAppBlockActions.RunWithRetryAsync(action, IsCurrent, SetStatus);
                if (!Accept(result)) return false;
                if (result.State.StartsWith("interaction-", StringComparison.Ordinal)) formOpenedForReading = false;
                submitted |= result.State == "submitted";
                if (result.Interaction is { } updated)
                {
                    view = updated;
                    options = updated.Options;
                    interactionsPanel.Present(updated, Describe(result.State));
                }
                else if (result.State == "interaction-complete")
                {
                    view = null;
                    options = originalOptions;
                }
                return true;
            }

            foreach (var command in step.Commands)
            {
                if (command.Kind == "send" && !await DismissContextAsync(beforeSendingText: true)) return;
                if (!await ApplyAsync(() => blockActions.CommandAsync(command, view, message, active.Token, IsCurrent))) return;
            }
            if (step.Branch is { } branch && WhatsAppBlockActions.NeedsWhatsApp(branch))
            {
                if (branch.Action == ReplyAction.Text && !await DismissContextAsync(beforeSendingText: true)) return;
                var branchView = branch.Action == ReplyAction.SelectOption ? view : null;
                if (!await ApplyAsync(() => blockActions.BranchAsync(branch, branchView, message, active.Token, IsCurrent))) return;
            }
            var advance = run.Advance(step);
            SetStatus(step.Branch is not { } picked
                ? $"“{stage.Name}” ficou aguardando. Nenhuma saída correspondeu."
                : $"“{RuleEditor.BranchLabel(picked)}” em {active.Title}. {(submitted ? "Confirmação de envio pendente. " : "")}Próximo bloco: {step.Next.Name}.");
            if (!advance)
            {
                await DismissContextAsync();
                return;
            }
            input = step.ScriptOutput ?? step.Input;
        }
    }

    private FlowRun? CreateRun(bool allowOpening = false)
    {
        var run = new FlowRun(editor.Snapshot);
        if ((allowOpening && run.OpeningMessage is not null) || run.Current.FullScript is not null ||
            run.Current.PreScript.Length > 0 || run.Current.Branches.Any(RuleEngine.IsComplete)) return run;
        SetStatus("A entrada inicial precisa de uma saída com condição e resposta ou próxima entrada.");
        return null;
    }

    private bool CanUse(PageResult chat)
    {
        if (chat.State == "ready") return true;
        SetStatus(Describe(chat.State));
        return false;
    }

    private async Task<PageResult> CallAsync(object request)
    {
        var core = web.CoreWebView2;
        if (!ready || closing || core is null || !IsWhatsApp(core.Source))
            return new PageResult { State = "outside" };
        var json = await core.ExecuteScriptAsync($"{script}({JsonSerializer.Serialize(request, WebJson)})");
        return JsonSerializer.Deserialize<PageResult>(json, WebJson) ?? new PageResult { State = "failed" };
    }

    private static bool IsWhatsApp(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.Scheme == "https" && uri.IdnHost == "web.whatsapp.com" && uri.IsDefaultPort;

    private bool Begin()
    {
        if (!ready || busy || closing || whatsAppHidden) return false;
        busy = true;
        UpdateButtons();
        return true;
    }

    private void End()
    {
        busy = false;
        if (!closing) UpdateButtons();
    }

    private void Stop(string status)
    {
        session = null;
        timer.Stop();
        if (closing) return;
        SetStatus(status);
        UpdateButtons();
    }

    private void SetStatus(string value) => activity.Text = value;

    private void UpdateButtons()
    {
        var available = ready && !busy && !whatsAppHidden;
        reload.Enabled = !whatsAppHidden && web.CoreWebView2 is not null;
        print.Enabled = available;
        quickReplies.SetSendAvailable(available);
        interactionsPanel.SetAvailable(available);
        prepare.Enabled = available && session is null;
        activate.Enabled = session is not null || available;
        activate.Text = session is null ? "Ativar automático" : "Pausar automático";
        activate.BackColor = session is null ? Ui.Green : Ui.Alert;
    }

    private static string DescribeResult(PageResult result)
    {
        var message = Describe(result.State);
        return result.State == "interaction-field-error" && result.Title is { Length: > 0 } field
            ? $"{message} Campo “{field}”." : message;
    }

    private static string Describe(string state) => state switch
    {
        "no-chat" => "Vincule a conta e abra uma conversa do WhatsApp Web.",
        "no-messages" => "Abra uma conversa com mensagens visíveis no WhatsApp Web.",
        "history" => "Vá ao fim da conversa para acompanhar as mensagens novas.",
        "chat-changed" => "A conversa ou a mensagem alvo mudou.",
        "unidentified-chat" => "Abra uma conversa para escolher onde enviar a resposta.",
        "draft" => "A conversa já tem um rascunho. Envie ou limpe o rascunho para aplicar a regra.",
        "draft-changed" => "O texto do campo foi alterado antes do envio.",
        "focus-failed" => "Não foi possível dar foco ao campo da conversa.",
        "insert-failed" => "O WhatsApp não confirmou o texto no campo de mensagem.",
        "send-unavailable" => "O botão Enviar não foi identificado. Confira o campo da conversa.",
        "submitted" or "cleared" => "Envio acionado. A confirmação ainda não apareceu na conversa.",
        "sent" => "Mensagem enviada no WhatsApp.",
        "script-wait-complete" => "Pausa concluída.",
        "unconfirmed" => "O campo mudou durante o envio. Confira a conversa antes de tentar novamente.",
        "pending" => "O WhatsApp manteve a resposta no campo. O envio não foi confirmado.",
        "interaction-ready" => "Selecione um dos controles exibidos pelo WhatsApp Web.",
        "interaction-none" => "Nenhum controle interativo foi encontrado na conversa aberta.",
        "interaction-no-options" => "A última mensagem recebida está disponível acima. Nenhum controle interativo foi detectado nela.",
        "interaction-confirm" => "A opção foi escolhida. Confirme o envio na lista de controles.",
        "interaction-menu-confirm-missing" => "O botão de confirmação da lista não ficou disponível após a seleção.",
        "interaction-menu-confirm-obscured" => "O botão de confirmação da lista está coberto.",
        "interaction-menu-selection-changed" => "A opção selecionada mudou antes da confirmação.",
        "interaction-filled" => "Valor aplicado ao formulário.",
        "interaction-complete" => "O WhatsApp concluiu a interação.",
        "interaction-ambiguous" => "Mais de um controle corresponde ao rótulo. Escolha manualmente na aba Interações.",
        "interaction-option-missing" => "O controle configurado não está disponível na mensagem ou na tela atual.",
        "interaction-field-error" => "O formulário não aceitou o valor configurado.",
        "interaction-next-missing" => "O botão para continuar ou enviar está indisponível na tela atual do formulário.",
        "interaction-submit-missing" => "Os campos foram preenchidos. O botão de confirmação não pôde ser identificado.",
        "interaction-frame" => "O formulário abriu, mas os controles do quadro ainda não puderam ser lidos.",
        "interaction-frame-changed" => "A tela do formulário mudou antes de aplicar a resposta.",
        "interaction-flow-no-fields" => "O formulário abriu, mas nenhum campo foi identificado na tela atual.",
        "interaction-flow-too-many-answers" => "O script passou mais respostas do que há campos na tela atual do formulário.",
        "interaction-unconfirmed" => "O WhatsApp Web não confirmou a ação interativa. Confira os controles da conversa.",
        "interaction-preview-timeout" => "O WhatsApp Web demorou a responder. Use Simular bloco para tentar ler a tela de novo.",
        "canceled" => "A operação foi interrompida antes de confirmar o envio.",
        "outside" => "Aguarde o WhatsApp Web carregar.",
        _ => "Não foi possível acessar o campo da conversa. Confira se o WhatsApp Web está aberto.",
    };

    private sealed class MatchSession(Guid token, string title, FlowRun run)
    {
        public Guid Token { get; } = token;
        public string Title { get; } = title;
        public FlowRun Run { get; } = run;
        public string? ObservedFrame { get; set; }
        public int FrameSequence { get; set; }
        public HashSet<string> Handled { get; } = new(StringComparer.Ordinal);
    }

}
