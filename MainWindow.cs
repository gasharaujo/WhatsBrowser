using System.Diagnostics;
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
    private readonly Button resume = Ui.Button("Continuar de onde parou");
    private readonly Button detach = Ui.Button("Desacoplar ferramentas");
    private readonly Button showDiagnostics = Ui.Button("Diagnóstico");
    private readonly Button reload = Ui.Button("Recarregar");
    private readonly Button print = Ui.Button("Print da conversa");
    private readonly Label activity = new()
    {
        Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft,
        Padding = new Padding(14, 0, 10, 0), ForeColor = Ui.Muted,
    };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 700 };
    private readonly System.Windows.Forms.Timer diagnosticTimer = new() { Interval = 5000 };
    private readonly string dataDir;
    private double whatsAppZoom = 1;
    private string WhatsAppZoomPath => Path.Combine(dataDir, "whatsapp-zoom.json");
    private readonly AutomationDiagnostics diagnostics;
    private Task diagnosticCapture = Task.CompletedTask;
    private DiagnosticsDialog? diagnosticsDialog;
    private readonly RuleEditor editor;
    private readonly QuickReplyPanel quickReplies;
    private readonly InteractionsPanel interactionsPanel = new();
    private readonly WhatsAppSender sender;
    private readonly FlowAttachmentStore attachments;
    private readonly WhatsAppInteractions interactions;
    private readonly WhatsAppBlockActions blockActions;
    private readonly string script;
    private readonly WhatsAppFlowFrames flowFrames;
    private MatchSession? session;
    private MatchSession? pausedSession;
    private bool ready;
    private bool busy;
    private bool closing;
    private bool whatsAppHidden;
    private readonly SimulationDraftStore simulationDrafts;

    public MainWindow(string? userDataDirectory = null)
    {
        dataDir = userDataDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WhatsBrowser");
        diagnostics = new AutomationDiagnostics(dataDir);
        using (var resource = typeof(MainWindow).Assembly.GetManifestResourceStream("WhatsAppBridge.js")!)
        using (var reader = new StreamReader(resource))
            script = reader.ReadToEnd();
        flowFrames = new WhatsAppFlowFrames(script, diagnostics);

        Text = "WhatsBrowser";
        BackColor = Color.White;
        Font = new Font("Segoe UI", 10);
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(1050, 670);
        Size = new Size(1440, 900);
        AutoScaleMode = AutoScaleMode.Dpi;
        editor = new RuleEditor(dataDir);
        attachments = new FlowAttachmentStore(dataDir);
        simulationDrafts = new SimulationDraftStore(dataDir);
        quickReplies = new QuickReplyPanel(dataDir);
        sender = new WhatsAppSender(CallAsync, DispatchInputAsync);
        interactions = new WhatsAppInteractions(CallAsync, EscapeMenuAsync, flowFrames, DispatchInputAsync, diagnostics);
        blockActions = new WhatsAppBlockActions(interactions,
            (reply, token, message, isCurrent) => SendScopedAsync(reply, token, message, isCurrent), DescribeResult, SendFilesAsync);
        editor.LiveTestRequested += async (flow, start, end) => await StartAutomaticAsync(flow, start, end);
        quickReplies.SendRequested += SendQuickReplyAsync;
        interactionsPanel.ReadRequested += ReadInteractionsAsync;
        interactionsPanel.SimulateRequested += SimulateBlockAsync;
        interactionsPanel.UseRequested += UseInteractionAsync;
        editor.Changed += (_, _) =>
        {
            if (session is not null || pausedSession is not null)
                Stop("O fluxo mudou. Ative o automático para usar a nova configuração.", "configuration-changed");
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

        Form? toolsWindow = null;
        var webExpanded = false;
        void UpdateWorkspace()
        {
            var docked = toolsWindow is null;
            whatsAppHidden = docked && (tabs.SelectedTab == browserTab && webExpanded ||
                tabs.SelectedTab == rulesTab && editor.CanvasExpanded);
            if (!docked) workspace.Panel2Collapsed = false;
            workspace.Panel1Collapsed = !docked;
            workspace.Panel2Collapsed = whatsAppHidden;
            detach.Text = docked ? "Desacoplar ferramentas" : "Acoplar ferramentas";
            browser.SetWorkspaceExpansion(docked, webExpanded);
            UpdateButtons();
        }

        browser.ExpansionRequested += (_, _) =>
        {
            webExpanded = !webExpanded;
            UpdateWorkspace();
            diagnostics.Record("app.layout", new { webExpanded, whatsAppHidden });
        };
        detach.Click += (_, _) =>
        {
            if (toolsWindow is not null)
            {
                toolsWindow.Close();
                return;
            }
            var window = new Form
            {
                Text = "Ferramentas · WhatsBrowser", BackColor = Color.White, Font = Font,
                StartPosition = FormStartPosition.CenterScreen, ClientSize = new Size(760, 670),
                MinimumSize = new Size(510, 420),
            };
            var attach = Ui.Button("Acoplar ao WhatsApp");
            var toolbar = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(7, 0, 0, 0) };
            toolbar.Controls.Add(attach);
            var toolsLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
            toolsLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            toolsLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            toolbar.AutoSize = true;
            toolsLayout.Controls.Add(toolbar, 0, 0);
            toolsLayout.Controls.Add(tabs, 0, 1);
            window.Controls.Add(toolsLayout);
            attach.Click += (_, _) => window.Close();
            window.FormClosing += (_, _) =>
            {
                toolsWindow = null;
                if (closing || IsDisposed) return;
                workspace.Panel1.Controls.Add(tabs);
                UpdateWorkspace();
                diagnostics.Record("app.layout", new { detached = false });
            };
            toolsWindow = window;
            UpdateWorkspace();
            diagnostics.Record("app.layout", new { detached = true });
            window.Show();
        };

        editor.CanvasExpandedChanged += (_, _) => UpdateWorkspace();
        tabs.SelectedIndexChanged += async (_, _) =>
        {
            UpdateWorkspace();
            diagnostics.Record("app.aba", new { tab = tabs.SelectedTab?.Text, whatsAppHidden, detached = toolsWindow is not null });
            if (tabs.SelectedTab == browserTab) await browser.ActivateAsync();
            else if (tabs.SelectedTab == rulesTab) editor.FocusCanvas();
        };

        prepare.Click += async (_, _) => await PrepareLatestAsync();
        print.Click += async (_, _) => await PrintConversationAsync();
        showDiagnostics.Click += (_, _) => ShowDiagnostics();
        activate.Click += async (_, _) =>
        {
            if (session is { } active)
            {
                if (active.Processing)
                {
                    active.PauseRequested = true;
                    timer.Stop();
                    SetStatus("Pausando após a ação atual…");
                    UpdateButtons();
                }
                else Pause(active, "Automático pausado. Use Continuar de onde parou.");
            }
            else await StartAutomaticAsync();
        };
        resume.Click += async (_, _) => await ResumeAutomaticAsync();
        reload.Click += (_, _) =>
        {
            Stop("Recarregando WhatsApp Web…", "reload");
            web.CoreWebView2?.Reload();
        };
        timer.Tick += async (_, _) => await TickAsync();
        diagnosticTimer.Tick += (_, _) => diagnostics.Save();
        FormClosing += (_, _) =>
        {
            closing = true;
            Stop("", "closed");
            diagnostics.Save();
            browser.SaveSession();
            simulationDrafts.Flush();
            toolsWindow?.Close();
        };
        FormClosed += (_, _) =>
        {
            timer.Dispose();
            diagnosticTimer.Dispose();
            simulationDrafts.Dispose();
        };
        Shown += async (_, _) =>
        {
            diagnostics.Record("app.abriu", new { runtime = Environment.Version.ToString(), os = Environment.OSVersion.Version.ToString() });
            diagnosticTimer.Start();
            await InitializeWhatsAppAsync();
        };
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
        actions.Controls.AddRange([showDiagnostics, detach, reload, print, prepare, resume, activate]);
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
            try
            {
                if (File.Exists(WhatsAppZoomPath) && LocalJson.Read<double>(WhatsAppZoomPath, 1) is >= .25 and <= 5 and var saved)
                    whatsAppZoom = saved;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
            web.ZoomFactor = whatsAppZoom;
            void RememberZoom()
            {
                if (!ready || closing || web.ZoomFactor == whatsAppZoom) return;
                whatsAppZoom = web.ZoomFactor;
                try { LocalJson.Write(WhatsAppZoomPath, whatsAppZoom); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { diagnostics.Error("web.zoom", ex); }
            }
            web.ZoomFactorChanged += (_, _) => RememberZoom();
            web.KeyDown += (_, e) =>
            {
                if (!e.Control || e.KeyCode is not (Keys.D0 or Keys.NumPad0)) return;
                e.Handled = e.SuppressKeyPress = true;
                web.ZoomFactor = 1;
                RememberZoom();
            };
            diagnostics.Record("web.runtime", new { version = environment.BrowserVersionString });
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
                Stop("Carregando WhatsApp Web…", "navigating");
            };
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.NavigationCompleted += (_, e) =>
            {
                ready = e.IsSuccess && IsWhatsApp(core.Source);
                if (ready && web.ZoomFactor != whatsAppZoom) web.ZoomFactor = whatsAppZoom;
                diagnostics.Record("web.navegacao", new { ready, status = e.WebErrorStatus.ToString() });
                UpdateButtons();
                SetStatus(ready
                    ? "Vincule sua conta se aparecer o QR Code. Depois, abra uma conversa e configure as regras."
                    : $"O WhatsApp Web não carregou ({e.WebErrorStatus}). Clique em Recarregar.");
            };
            core.ProcessFailed += (_, eventArgs) =>
            {
                ready = false;
                diagnostics.Record("web.processo", new { failure = eventArgs.ProcessFailedKind.ToString() });
                Stop("A WebView foi interrompida. Clique em Recarregar.", "web-process-failed");
            };
            core.Navigate(WhatsAppUrl);
        }
        catch (Exception ex) when (!closing)
        {
            diagnostics.Error("web.inicializar", ex);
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
        SendScopedAsync(reply, active?.Token, message, () => !closing && ready && (active is null || session == active));

    private Task<PageResult> SendScopedAsync(string reply, Guid? token, IncomingMessage? message, Func<bool> isCurrent)
    {
        if (token is null && ActiveForm == this && !whatsAppHidden) web.Focus();
        var id = message?.Id;
        return sender.SendAsync(reply, token, id is "" or "preview" || id?.StartsWith("flow:", StringComparison.Ordinal) == true ? null : id, isCurrent);
    }

    private async Task<PageResult> SendFilesAsync(IReadOnlyList<FlowAttachment> files, Guid token, IncomingMessage message, Func<bool> isCurrent)
    {
        string[]? paths;
        try { paths = attachments.Resolve(files); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            diagnostics.Error("anexos.abrir", ex);
            return new PageResult { State = "attachment-file-missing" };
        }
        if (paths is not { Length: > 0 }) return new PageResult { State = "attachment-file-missing" };
        if (!isCurrent() || web.CoreWebView2 is not { } core) return new PageResult { State = "canceled" };
        var id = message.Id is "" or "preview" || message.Id.StartsWith("flow:", StringComparison.Ordinal) ? null : message.Id;
        return await new WhatsAppFileSender(core, CallAsync, DispatchInputAsync).SendAsync(paths, token, id, isCurrent);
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
        diagnostics.Record("web.entrada", new { method });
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
                preview = await interactions.PreviewAsync(session is null, () => reading && !closing && ready)
                    .WaitAsync(TimeSpan.FromSeconds(6));
            }
            catch (TimeoutException) { preview = new PageResult { State = "interaction-preview-timeout" }; }
            finally { reading = false; }
            if (closing) return;
            if (preview.Interaction is { } view && view.Token != Guid.Empty) interactionsPanel.Present(view, Describe(preview.State));
            string? PreviewNotice(PageResult result) => result.State is "ready" or "no-chat" or "interaction-ready" ? null :
                result.State == "interaction-frame" ? "O formulário abriu, mas a leitura do quadro ainda não retornou campos." : Describe(result.State);
            async Task<(IncomingMessage?, string?)> RefreshPreviewAsync()
            {
                var current = await interactions.PreviewAsync(false, () => !closing && ready);
                return (current.Latest, PreviewNotice(current));
            }
            Task<BlockTestTarget> PrepareLiveAsync(Func<bool> isCurrent)
            {
                if (session is not null) Stop("Automático pausado para executar o bloco de teste.");
                return blockActions.CaptureAsync(() => isCurrent() && !closing && ready);
            }
            Task<string> ApplyLiveAsync(BlockTestTarget target, FlowStep step, Func<bool> isCurrent, Action<string> status) =>
                blockActions.ExecuteTestAsync(target, step, () => isCurrent() && !closing && ready, status);

            using var simulator = new BlockSimulationDialog(editor.Snapshot, editor.SelectedStageId, preview.Latest, simulationDrafts.Current,
                PreviewNotice(preview), RefreshPreviewAsync, simulationDrafts, PrepareLiveAsync, ApplyLiveAsync, attachments);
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
        RunInteractionAsync(() => interactions.UseAsync(view, option, value, () => !closing && ready));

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

    private async Task StartAutomaticAsync(ReplyFlow? testFlow = null, Guid? start = null, Guid? end = null)
    {
        if (!Begin())
        {
            if (testFlow is not null) SetStatus(ready ? "Aguarde a ação atual para testar o trecho." : "Abra o WhatsApp e escolha uma conversa para testar o trecho.");
            return;
        }
        MatchSession? starting = null;
        try
        {
            var run = CreateRun(allowOpening: true, testFlow, start, end);
            if (run is null) return;
            var token = Guid.NewGuid();
            diagnostics.Record("automatico.iniciando", new { run = token, stage = run.Current.Id, opening = run.OpeningMessage is not null, run.StartsImmediately });
            var chat = await CallAsync(new { action = "read" });
            if (!CanUse(chat)) return;
            var title = string.IsNullOrWhiteSpace(chat.Title) ? "esta conversa" : $"“{chat.Title}”";
            var opening = run.OpeningMessage;
            var interval = end is { } last ? $"de “{run.Current.Name}” até “{testFlow!.Stages.First(stage => stage.Id == last).Name}”" : null;
            var decision = run.SendOpeningImmediately
                ? new FlowOpeningDialog.Activation(true, false)
                : FlowOpeningDialog.Confirm(this, title, opening, interval);
            if (decision is null || !ready || closing) return;

            if (session is not null) Stop("Iniciando o teste do trecho…", "range-test");
            pausedSession = null;
            var baseline = await CallAsync(new { action = "watch-start", token });
            if (!CanUse(baseline)) return;
            var current = await CallAsync(new { action = "watch-arm", token, decision.IncludeLatest, includePlain = end is not null });
            if (!CanUse(current)) return;
            var active = starting = new MatchSession(token, title, run) { Processing = true };
            session = active;
            diagnostics.Record("automatico.ativo", new { run = token, stage = run.Current.Id, decision.IncludeLatest, decision.SendOpening });
            string? openingStatus = null;
            if (opening is not null && decision.SendOpening)
            {
                UpdateButtons();
                SetStatus($"Enviando a mensagem inicial em {title}…");
                var sent = await SendMessageAsync(opening, active);
                if (session != active) return;
                if (sent.State is not ("sent" or "submitted"))
                {
                    Stop($"Falha na mensagem inicial. {Describe(sent.State)}", sent.State, capture: true);
                    return;
                }
                openingStatus = sent.State == "sent" ? "Mensagem inicial enviada." : "Envio inicial acionado. Confirmação pendente.";
            }
            var status = $"{(interval is null ? "Automático ativo" : "Teste do trecho ativo")} em {title}. Próxima entrada: {run.Current.Name}.";
            SetStatus(openingStatus is null ? status : $"{openingStatus} {status}");
            if (run.StartsImmediately && !decision.IncludeLatest)
                active.Inbox.Enqueue((new IncomingMessage("", ""), null));
            if (!CanContinue(active)) return;
            await ProcessInboxAsync(active);
            if (CanContinue(active)) timer.Start();
        }
        catch (Exception ex)
        {
            diagnostics.Error("automatico.iniciar", ex);
            if (!closing) Stop($"Falha ao iniciar o automático. {ex.Message}", "exception", capture: true);
        }
        finally
        {
            if (starting is not null)
            {
                starting.Processing = false;
                CanContinue(starting);
            }
            End();
        }
    }

    private async Task TickAsync()
    {
        if (session is not { } active || !Begin()) return;
        try { await PollAutomaticAsync(active); }
        finally { End(); }
    }

    private async Task ResumeAutomaticAsync()
    {
        if (session is not null || pausedSession is not { } active || !Begin()) return;
        try
        {
            var check = await CallAsync(new { action = "watch-check", token = active.Token });
            if (closing || pausedSession != active) return;
            diagnostics.Record("automatico.retomar", new { run = active.Token, stage = active.Run.Current.Id, check.State });
            if (check.State != "ready")
            {
                SetStatus("Volte à conversa da execução pausada para continuar.");
                return;
            }
            pausedSession = null;
            active.PauseRequested = false;
            session = active;
            SetStatus($"Retomando o bloco “{active.Run.Current.Name}”…");
            await PollAutomaticAsync(active);
            if (session == active) timer.Start();
        }
        catch (Exception ex) when (!closing)
        {
            diagnostics.Error("automatico.retomar", ex);
            SetStatus($"Não foi possível continuar. {ex.Message}");
        }
        finally { End(); }
    }

    private async Task PollAutomaticAsync(MatchSession active)
    {
        active.Processing = true;
        try
        {
            if (active.Checkpoint is { } checkpoint) await checkpoint();
            if (!CanContinue(active)) return;
            await ProcessInboxAsync(active);
            if (!CanContinue(active)) return;

            var chat = await CallAsync(new { action = "watch-poll", token = active.Token });
            if (session != active) return;
            if (chat.State == "history")
            {
                SetStatus("Automático ativo. Vá ao fim da conversa para aguardar mensagens novas.");
                return;
            }
            if (chat.State != "ready")
            {
                Pause(active, $"Automático pausado. {Describe(chat.State)}", chat.State);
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
                    active.Inbox.Enqueue((message, view));
                }
            }
            else active.ObservedFrame = null;
            foreach (var message in chat.Fresh ?? [])
            {
                if (string.IsNullOrWhiteSpace(message.Text) && message.Options is not { Count: > 0 }) continue;
                active.Inbox.Enqueue((message, null));
            }
            await ProcessInboxAsync(active);
        }
        catch (Exception ex)
        {
            diagnostics.Error("automatico.executar", ex);
            if (!closing) Stop($"Automático pausado. {ex.Message}", "exception", capture: true);
        }
        finally
        {
            active.Processing = false;
            CanContinue(active);
        }
    }

    private async Task ProcessInboxAsync(MatchSession active)
    {
        while (CanContinue(active) && active.Inbox.TryDequeue(out var next))
        {
            if (!active.Handled.Contains(next.Message.Id))
                await ProcessIncomingAsync(active, next.Message, next.View);
            else diagnostics.Record("automatico.entrada.ignorada", new { run = active.Token, target = diagnostics.Reference(next.Message.Id), reason = "already-handled" });
        }
    }

    private Task ProcessIncomingAsync(MatchSession active, IncomingMessage message, InteractiveView? view = null)
    {
        var run = active.Run;
        var input = run.Normalize(message.Text);
        var originalOptions = message.Options ?? [];
        IReadOnlyList<InteractiveOption> options = originalOptions;
        var formOpenedForReading = false;
        var checkedForLateOptions = false;
        var visited = new HashSet<Guid>();
        FlowStep? step = null;
        var actionIndex = 0;
        var submitted = false;
        Func<Task<PageResult>>? retryAction = null;
        bool IsCurrent() => session == active && !closing && ready;
        active.MessageId = message.Id;
        diagnostics.Record("automatico.entrada", new { run = active.Token, stage = run.Current.Id, message = diagnostics.Message(message), view = diagnostics.View(view) });
        active.Checkpoint = ContinueAsync;
        return ContinueAsync();

        async Task<bool> DismissContextAsync(bool beforeSendingText = false)
        {
            if (view is null || view.Kind != "menu" && !(beforeSendingText && formOpenedForReading && view.Kind == "flow")) return true;
            var result = await interactions.DismissAsync(view, IsCurrent);
            if (!Accept(result)) return false;
            view = null;
            formOpenedForReading = false;
            return true;
        }

        bool Accept(PageResult result, bool reading = false)
        {
            if (!IsCurrent()) return false;
            if (WhatsAppBlockActions.Succeeded(result)) return true;
            var status = $"Automático pausado. {DescribeResult(result)}";
            if (reading || result.Retry is not null || result.State is
                "interaction-flow-opener-missing" or "interaction-option-missing" or "interaction-field-error" or
                "interaction-choice-unconfirmed" or "interaction-next-missing" or "interaction-submit-missing" or "attachment-file-missing")
                Pause(active, status, result.State);
            else Stop(status, result.State, capture: true);
            return false;
        }

        async Task ContinueAsync()
        {
            async Task<bool> ApplyAsync(string kind, Func<Task<PageResult>> action)
            {
                var start = Stopwatch.GetTimestamp();
                diagnostics.Record("automatico.acao", new { run = active.Token, stage = run.Current.Id, actionIndex, kind, resumeRetry = retryAction is not null });
                var result = await WhatsAppBlockActions.RunWithRetryAsync(retryAction ?? action, IsCurrent, status =>
                {
                    diagnostics.Record("automatico.retry", new { run = active.Token, stage = run.Current.Id, actionIndex, kind, seconds = 5 });
                    SetStatus(status);
                });
                diagnostics.Record("automatico.acao.resultado", new { run = active.Token, stage = run.Current.Id, actionIndex, kind, result.State,
                    retriable = result.Retry is not null, ms = (int)Stopwatch.GetElapsedTime(start).TotalMilliseconds, view = diagnostics.View(result.Interaction) });
                retryAction = result.Retry;
                if (!Accept(result)) return false;
                retryAction = null;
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

            while (CanContinue(active))
            {
                var stage = run.Current;
                var expectsOptions = stage.FullScript is null && stage.Branches.Any(rule => rule.Operator == RuleOperator.HasOption ||
                    rule.Action is ReplyAction.SelectOption or ReplyAction.MenuItem or ReplyAction.QuickReply or ReplyAction.OpenFlow);
                if (step is null)
                {
                    if (expectsOptions && !checkedForLateOptions && view is null && originalOptions.Count == 0 &&
                        message.Id.Length > 0 && !message.Id.StartsWith("flow:", StringComparison.Ordinal))
                    {
                        var refreshed = await interactions.WaitForMessageOptionsAsync(message, active.Token,
                            () => IsCurrent() && !active.PauseRequested);
                        if (!CanContinue(active)) return;
                        checkedForLateOptions = true;
                        diagnostics.Record("automatico.opcoes.releitura", new { run = active.Token, stage = stage.Id,
                            target = diagnostics.Reference(message.Id), refreshed.State, view = diagnostics.View(refreshed.Interaction) });
                        if (refreshed.State is not ("interaction-none" or "interaction-no-options") && !Accept(refreshed, reading: true)) return;
                        if (refreshed.Interaction is { Options.Count: > 0 } current)
                        {
                            if (current.Kind == "message") originalOptions = current.Options;
                            else view = current;
                            options = current.Options;
                            message = message with { Options = current.Options };
                        }
                    }
                    var readsScriptContext = stage.FullScript is not null || stage.PreScript.Length > 0 ||
                        stage.Branches.Any(rule => rule.Action == ReplyAction.Script);
                    var readMenu = originalOptions.Any(option => option.Kind == "menu") && (readsScriptContext ||
                        stage.Branches.Any(rule => rule.Action == ReplyAction.SelectOption ||
                            stage.WaitForInput is not null && rule.Operator == RuleOperator.HasOption));
                    var readForm = readsScriptContext && originalOptions.Any(option => option.Kind == "flow");
                    diagnostics.Record("automatico.bloco", new { run = active.Token, stage = stage.Id,
                        target = diagnostics.Reference(message.Id), readsScriptContext, readMenu, readForm, stage.WaitForInput,
                        full = stage.FullScript is not null, pre = stage.PreScript.Length > 0, branchCount = stage.Branches.Count });
                    if (view is null && message.Id.Length > 0 && (readMenu || readForm))
                    {
                        if (readForm) SetStatus("Aguardando o formulário carregar na conversa aberta…");
                        var result = await interactions.ReadOptionsAsync(message, active.Token, IsCurrent, openForm: readForm);
                        if (!Accept(result, reading: true)) return;
                        view = result.Interaction;
                        formOpenedForReading = view?.Kind == "flow";
                        options = view?.Options ?? originalOptions;
                    }
                    if (view is { Kind: "flow" })
                    {
                        if (view.FrameSignature is { } signature) active.ObservedFrame = signature;
                        else await CallAsync(new { action = "watch-consume-flow", token = active.Token, view.Signature });
                    }
                    if (!CanContinue(active)) return;
                    run.Visit(visited);
                    var logs = new List<ScriptLog>();
                    try { step = await Task.Run(() => run.EvaluateInput(message.Text, input, options, logs, includeLogValues: false)); }
                    finally
                    {
                        if (logs.Count > 0) diagnostics.Record("script.console", new { run = active.Token, stage = stage.Id,
                            logs = logs.Where(log => log is { Level: "log" or "info" or "warn" or "error" })
                                .Select(log => new { log.Level, arguments = int.TryParse(log.Text, out var count) ? count : (int?)null }).ToArray() });
                    }
                    if (!IsCurrent()) return;
                    diagnostics.Record("automatico.bloco.avaliado", new { run = active.Token, stage = stage.Id,
                        hasBranch = step.Branch is not null, branchAction = step.Branch?.Action.ToString(), branchCondition = step.Branch?.Operator.ToString(),
                        next = step.Next.Id, step.ConsumesInput, commands = step.Commands.Select(AutomationDiagnostics.Command).ToArray() });
                    if (step.ConsumesInput && message.Id.Length > 0) active.Handled.Add(message.Id);
                    if (!CanContinue(active)) return;
                    if (step.Branch is null && expectsOptions && message.Id.Length > 0 && active.CapturedUnmatchedOptions.Add(stage.Id))
                        _ = CaptureDiagnosticsAsync(active, "options-no-match");
                }
                for (; actionIndex < step.Commands.Count;)
                {
                    var command = step.Commands[actionIndex];
                    if (command.Kind == "send" && !await DismissContextAsync(beforeSendingText: true)) return;
                    if (!CanContinue(active)) return;
                    if (!await ApplyAsync(command.Kind, () => blockActions.CommandAsync(command, view, message, active.Token, IsCurrent))) return;
                    actionIndex++;
                    if (!CanContinue(active)) return;
                }
                if (actionIndex == step.Commands.Count && step.Branch is { } branch && WhatsAppBlockActions.NeedsWhatsApp(branch))
                {
                    if (branch.Action is ReplyAction.Text or ReplyAction.Files && !await DismissContextAsync(beforeSendingText: true)) return;
                    if (!CanContinue(active)) return;
                    var branchView = branch.Action == ReplyAction.SelectOption ? view : null;
                    if (!await ApplyAsync(branch.Action.ToString(), () => blockActions.BranchAsync(branch, branchView, message, active.Token, IsCurrent))) return;
                    actionIndex++;
                }
                var advance = run.Advance(step);
                if (!run.IsComplete) SetStatus(step.Branch is not { } picked
                    ? $"“{stage.Name}” ficou aguardando. {(expectsOptions && options.Count == 0 ? "Nenhuma opção foi identificada na mensagem." : "Nenhuma saída correspondeu.")}"
                    : $"“{RuleEditor.BranchLabel(picked)}” em {active.Title}. {(submitted ? "Confirmação de envio pendente. " : "")}Próximo bloco: {step.Next.Name}.");
                if (!advance)
                {
                    async Task FinishAsync()
                    {
                        if (await DismissContextAsync())
                        {
                            active.Checkpoint = null;
                            active.MessageId = null;
                            if (run.IsComplete)
                            {
                                var finished = run.ReachedEndBlock ? $"Teste concluído em “{stage.Name}”." : run.IsRangeTest
                                    ? $"A rota terminou em “{stage.Name}” antes do bloco final do teste." : $"Fluxo finalizado em “{stage.Name}”.";
                                Stop($"{finished} Automático pausado.{(submitted ? " Confirmação de envio pendente." : "")}", "flow-complete");
                            }
                        }
                    }
                    active.Checkpoint = FinishAsync;
                    await FinishAsync();
                    return;
                }
                input = step.ScriptOutput ?? step.Input;
                step = null;
                actionIndex = 0;
                submitted = false;
            }
        }
    }

    private FlowRun? CreateRun(bool allowOpening = false, ReplyFlow? testFlow = null, Guid? start = null, Guid? end = null)
    {
        var run = new FlowRun(testFlow ?? editor.Snapshot, start, end);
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

    private void ShowDiagnostics()
    {
        if (diagnosticsDialog is { IsDisposed: false })
        {
            diagnosticsDialog.Activate();
            return;
        }
        diagnosticsDialog = new DiagnosticsDialog(diagnostics,
            () => CaptureDiagnosticsAsync(session ?? pausedSession, "manual"), () => diagnosticCapture);
        diagnosticsDialog.Show(this);
    }

    private Task CaptureDiagnosticsAsync(MatchSession? active, string reason)
    {
        var capture = CaptureAsync();
        diagnosticCapture = diagnosticCapture.IsCompleted ? capture : Task.WhenAll(diagnosticCapture, capture);
        return capture;

        async Task CaptureAsync()
        {
            try
            {
                var id = active?.MessageId;
                var page = await CallAsync(new { action = "diagnostic-probe", id, watch = active?.Token })
                    .WaitAsync(TimeSpan.FromSeconds(4));
                diagnostics.Record("web.captura", new
                {
                    reason, run = active?.Token, stage = active?.Run.Current.Id, target = diagnostics.Reference(id),
                    page.State, structure = page.Diagnostic,
                });
            }
            catch (Exception ex) { diagnostics.Error("web.captura", ex); }
            finally { diagnostics.Save(); }
        }
    }

    private async Task<PageResult> CallAsync(object request)
    {
        var parameters = JsonSerializer.SerializeToElement(request, WebJson);
        var action = parameters.GetProperty("action").GetString()!;
        var start = Stopwatch.GetTimestamp();
        try
        {
            var core = web.CoreWebView2;
            PageResult result;
            if (!ready || closing || core is null || !IsWhatsApp(core.Source))
                result = new PageResult { State = "outside" };
            else
            {
                var json = await core.ExecuteScriptAsync($"{script}({parameters.GetRawText()})");
                result = JsonSerializer.Deserialize<PageResult>(json, WebJson) ?? new PageResult { State = "failed" };
            }
            diagnostics.Bridge(parameters, action, result, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            return result;
        }
        catch (Exception ex)
        {
            diagnostics.Error(action, ex);
            throw;
        }
    }

    private static bool IsWhatsApp(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.Scheme == "https" && uri.IdnHost == "web.whatsapp.com" && uri.IsDefaultPort;

    private bool Begin()
    {
        if (!ready || busy || closing) return false;
        busy = true;
        UpdateButtons();
        return true;
    }

    private void End()
    {
        busy = false;
        if (!closing) UpdateButtons();
    }

    private void Stop(string status, string reason = "interrupted", bool capture = false)
    {
        var active = session ?? pausedSession;
        session = null;
        pausedSession = null;
        timer.Stop();
        if (active is not null || capture)
        {
            diagnostics.Record("automatico.encerrado", new { run = active?.Token, stage = active?.Run.Current.Id, reason });
            diagnostics.Save();
        }
        if (capture && !closing) _ = CaptureDiagnosticsAsync(active, reason);
        if (closing) return;
        SetStatus(status);
        UpdateButtons();
    }

    private void Pause(MatchSession active, string status, string reason = "manual")
    {
        if (session != active) return;
        timer.Stop();
        session = null;
        pausedSession = active;
        diagnostics.Record("automatico.pausado", new { run = active.Token, stage = active.Run.Current.Id, reason,
            target = diagnostics.Reference(active.MessageId), hasCheckpoint = active.Checkpoint is not null, queued = active.Inbox.Count });
        diagnostics.Save();
        if (reason != "manual") _ = CaptureDiagnosticsAsync(active, reason);
        SetStatus(status);
        UpdateButtons();
    }

    private bool CanContinue(MatchSession active)
    {
        if (session != active || closing || !ready) return false;
        if (!active.PauseRequested) return true;
        Pause(active, "Automático pausado. Use Continuar de onde parou.");
        return false;
    }

    private void SetStatus(string value) => activity.Text = value;

    private void UpdateButtons()
    {
        var available = ready && !busy;
        reload.Enabled = !whatsAppHidden && web.CoreWebView2 is not null;
        print.Enabled = available && !whatsAppHidden;
        quickReplies.SetSendAvailable(available);
        interactionsPanel.SetAvailable(available);
        prepare.Enabled = available && session is null;
        resume.Enabled = available && pausedSession is not null;
        activate.Enabled = session is { PauseRequested: false } || available && session is null;
        activate.Text = session is null ? "Ativar automático" : session.PauseRequested ? "Pausando…" : "Pausar automático";
        activate.BackColor = session is null ? Ui.Green : Ui.Alert;
    }

    private static string DescribeResult(PageResult result)
    {
        var message = Describe(result.State);
        return result.State is ("interaction-field-error" or "interaction-choice-unconfirmed") && result.Title is { Length: > 0 } field
            ? $"{message} Campo “{field}”." : message;
    }

    private static string Describe(string state) => state switch
    {
        "attachment-file-missing" => "Um arquivo selecionado para a saída não foi encontrado. Confira os arquivos configurados neste computador.",
        "attachment-button-missing" => "O botão Anexar não apareceu no campo da conversa.",
        "attachment-document-missing" or "attachment-chooser-unavailable" => "O seletor de documentos do WhatsApp não ficou disponível.",
        "attachment-multiple-unavailable" => "O seletor do WhatsApp aceitou apenas um arquivo para esta saída.",
        "attachment-could-not-load" => "O WhatsApp não conseguiu carregar os arquivos selecionados.",
        "attachment-preview-missing" => "A tela de prévia dos arquivos não apresentou um botão de envio identificado.",
        "attachment-unconfirmed" => "O WhatsApp não confirmou o envio dos arquivos. Confira a conversa antes de tentar novamente.",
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
        "interaction-choice-unconfirmed" => "O WhatsApp não confirmou a seleção no formulário.",
        "interaction-next-missing" => "O botão para continuar ou enviar está indisponível na tela atual do formulário.",
        "interaction-submit-missing" => "Os campos foram preenchidos. O botão de confirmação não pôde ser identificado.",
        "interaction-frame" => "O formulário abriu, mas os controles do quadro ainda não puderam ser lidos.",
        "interaction-frame-changed" => "A tela do formulário mudou antes de aplicar a resposta.",
        "interaction-flow-no-fields" => "O formulário abriu, mas nenhum campo foi identificado na tela atual.",
        "interaction-flow-opener-missing" => "O botão do formulário não apareceu na mensagem recebida dentro do tempo de espera.",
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
        public string? MessageId { get; set; }
        public int FrameSequence { get; set; }
        public HashSet<string> Handled { get; } = new(StringComparer.Ordinal);
        public HashSet<Guid> CapturedUnmatchedOptions { get; } = [];
        public Queue<(IncomingMessage Message, InteractiveView? View)> Inbox { get; } = new();
        public Func<Task>? Checkpoint { get; set; }
        public bool PauseRequested { get; set; }
        public bool Processing { get; set; }
    }

}
