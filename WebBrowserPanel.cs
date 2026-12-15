using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace WhatsBrowser;

internal sealed class WebBrowserPanel : UserControl
{
    private const string Blank = "about:blank";
    private readonly string statePath;
    private readonly string profilePath;
    private readonly TabControl tabs = new()
    {
        Dock = DockStyle.Fill, AccessibleName = "Abas da Web", DrawMode = TabDrawMode.OwnerDrawFixed,
        SizeMode = TabSizeMode.Fixed, ItemSize = new Size(157, 31), ShowToolTips = true,
    };
    private readonly TabPage favoritesTab = new("Favoritos") { BackColor = Color.White };
    private readonly TableLayoutPanel favoritesFrame = PageFrame();
    private readonly BrowserBookmarks bookmarks;
    private readonly TableLayoutPanel chrome = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
    private readonly Stack<(TabState State, int Index)> closedPages = new();
    private const int AddressHeight = 46;
    private const int BookmarksHeight = 31;
    private readonly TextBox address = new()
    {
        Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle, AccessibleName = "Endereço ou pesquisa",
        PlaceholderText = "Digite um endereço ou pesquise",
    };
    private readonly Label feedback = new()
    {
        Dock = DockStyle.Fill, ForeColor = Ui.Muted, AutoEllipsis = true, Padding = new Padding(8, 3, 4, 0),
    };
    private readonly Button back = Ui.Button("←");
    private readonly Button forward = Ui.Button("→");
    private readonly Button reload = Ui.Button("↻");
    private readonly Button favorite = Ui.Button("☆");
    private readonly Button expandWorkspace = Ui.Button("⛶");
    private readonly System.Windows.Forms.Timer saveTimer = new() { Interval = 300 };
    private readonly ToolTip tips = new();
    private Task<CoreWebView2Environment>? environment;
    private bool dirty;
    private bool showBookmarks = true;
    private string storageError = "";

    private BrowserTab? Active => tabs.SelectedTab as BrowserTab;

    public event EventHandler? ExpansionRequested;

    public WebBrowserPanel(string directory)
    {
        statePath = Path.Combine(directory, "web.json");
        profilePath = Path.Combine(directory, "BrowserWebView2");
        Dock = DockStyle.Fill;
        BackColor = Color.White;
        ForeColor = Ui.Ink;
        bookmarks = new BrowserBookmarks(this, OpenBookmark, ShowBookmarks);
        bookmarks.Changed += () => { UpdateToolbar(); ScheduleSave(); };
        chrome.RowStyles.Add(new RowStyle(SizeType.Absolute, AddressHeight));
        chrome.RowStyles.Add(new RowStyle(SizeType.Absolute, BookmarksHeight));
        chrome.Controls.Add(CreateToolbar(), 0, 0);
        chrome.Controls.Add(bookmarks.Bar, 0, 1);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(7, 5, 7, 4) };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 23));
        layout.Controls.Add(tabs, 0, 0);
        layout.Controls.Add(feedback, 0, 1);
        Controls.Add(layout);

        favoritesFrame.Controls.Add(bookmarks.Manager, 0, 1);
        favoritesTab.Controls.Add(favoritesFrame);
        tabs.DrawItem += DrawTab;
        tabs.MouseUp += (_, e) =>
        {
            if (e.Button is not (MouseButtons.Left or MouseButtons.Middle)) return;
            for (var i = 1; i < tabs.TabPages.Count; i++)
            {
                var bounds = tabs.GetTabRect(i);
                if (tabs.TabPages[i] is BrowserTab page &&
                    (e.Button == MouseButtons.Middle ? bounds : CloseArea(bounds)).Contains(e.Location))
                {
                    ClosePage(page);
                    break;
                }
            }
        };
        tabs.TabPages.Add(favoritesTab);
        RestoreSession();
        tabs.SelectedIndexChanged += async (_, _) =>
        {
            ScheduleSave();
            await ActivateAsync();
        };
        saveTimer.Tick += (_, _) => SaveSession();
        AttachChrome();
        UpdateToolbar(updateAddress: true);
    }

    private Control CreateToolbar()
    {
        var bar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty,
            Padding = new Padding(8, 4, 4, 3), BackColor = Color.FromArgb(246, 250, 247),
        };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var options = Ui.Button("⋯");
        var add = Ui.Button("+");
        foreach (var button in new[] { back, forward, reload, favorite, options, add, expandWorkspace })
        {
            button.AutoSize = false;
            button.Size = new Size(36, 31);
            button.Padding = Padding.Empty;
        }
        Tip(back, "Voltar · Alt+←");
        Tip(forward, "Avançar · Alt+→");
        Tip(reload, "Recarregar página · Ctrl+R");
        var go = Ui.Button("Ir", primary: true);
        Tip(add, "Nova aba · Ctrl+T");
        Tip(options, "Opções do navegador");
        Tip(expandWorkspace, "Expandir Web");
        bar.Controls.Add(ButtonRow(back, forward, reload), 0, 0);
        address.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        address.Margin = new Padding(5, 0, 7, 0);
        bar.Controls.Add(address, 1, 0);
        bar.Controls.Add(ButtonRow(go, favorite, add, expandWorkspace, options), 2, 0);
        back.Click += (_, _) => WithPage(core => { if (core.CanGoBack) core.GoBack(); });
        forward.Click += (_, _) => WithPage(core => { if (core.CanGoForward) core.GoForward(); });
        reload.Click += (_, _) => ReloadPage();
        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripMenuItem("Organizar favoritos", null, (_, _) => ShowBookmarks()) { ShortcutKeyDisplayString = "Ctrl+Shift+O" });
        var toggle = new ToolStripMenuItem("Mostrar barra de favoritos", null, (_, _) => ToggleBookmarksBar())
            { ShortcutKeyDisplayString = "Ctrl+Shift+B" };
        menu.Items.Add(toggle);
        var reopen = new ToolStripMenuItem("Reabrir aba fechada", null, (_, _) => ReopenPage()) { ShortcutKeyDisplayString = "Ctrl+Shift+T" };
        menu.Items.Add(reopen);
        options.Click += (_, _) =>
        {
            toggle.Checked = showBookmarks;
            reopen.Enabled = closedPages.Count > 0;
            menu.Show(options, 0, options.Height);
        };
        options.Disposed += (_, _) => menu.Dispose();
        go.Click += async (_, _) => await GoAsync();
        favorite.Click += (_, _) => AddFavorite();
        add.Click += (_, _) => NewPage();
        expandWorkspace.Click += (_, _) => ExpansionRequested?.Invoke(this, EventArgs.Empty);
        address.KeyDown += async (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            await GoAsync();
        };
        return bar;
    }

    public void SetWorkspaceExpansion(bool available, bool expanded)
    {
        expandWorkspace.Visible = available;
        expandWorkspace.Text = expanded ? "↔" : "⛶";
        Tip(expandWorkspace, expanded ? "Mostrar WhatsApp ao lado" : "Expandir Web");
    }

    private static TableLayoutPanel PageFrame()
    {
        var frame = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, Margin = Padding.Empty };
        frame.RowStyles.Add(new RowStyle(SizeType.Absolute, AddressHeight + BookmarksHeight));
        frame.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        return frame;
    }

    private void AttachChrome()
    {
        var frame = Active?.Frame ?? favoritesFrame;
        if (chrome.Parent != frame) frame.Controls.Add(chrome, 0, 0);
        frame.RowStyles[0].Height = AddressHeight + (showBookmarks ? BookmarksHeight : 0);
        chrome.RowStyles[1].Height = showBookmarks ? BookmarksHeight : 0;
        bookmarks.Bar.Visible = showBookmarks;
    }

    private static Rectangle CloseArea(Rectangle tab) => new(tab.Right - 21, tab.Top, 19, tab.Height);

    private void DrawTab(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= tabs.TabPages.Count) return;
        var page = tabs.TabPages[e.Index];
        var active = e.Index == tabs.SelectedIndex;
        var bounds = e.Bounds;
        using var baseBrush = new SolidBrush(active ? Color.FromArgb(229, 243, 234) : Color.FromArgb(242, 246, 244));
        e.Graphics.FillRectangle(baseBrush, bounds);
        if (active)
        {
            using var accent = new SolidBrush(Ui.Green);
            e.Graphics.FillRectangle(accent, bounds.X + 2, bounds.Bottom - 2, Math.Max(0, bounds.Width - 4), 2);
        }
        var caption = new Rectangle(bounds.X + 9, bounds.Y, Math.Max(0, bounds.Width - (page is BrowserTab ? 32 : 14)), bounds.Height);
        TextRenderer.DrawText(e.Graphics, page.Text, Font, caption, Ui.Ink,
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        if (page is BrowserTab)
            TextRenderer.DrawText(e.Graphics, "×", Font, CloseArea(bounds), Ui.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    private static FlowLayoutPanel ButtonRow(params Control[] buttons)
    {
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        panel.Controls.AddRange(buttons);
        return panel;
    }

    private void Tip(Button button, string name)
    {
        button.AccessibleName = name;
        tips.SetToolTip(button, name);
    }

    private void RestoreSession()
    {
        try
        {
            var saved = File.Exists(statePath) ? LocalJson.Read<BrowserSession>(statePath, 8) : null;
            if (saved is not null)
            {
                showBookmarks = saved.ShowBookmarks;
                bookmarks.Restore(saved.Favorites ?? [], url => TryWebAddress(url, out _));
                foreach (var state in saved.Tabs ?? [])
                    if (state is not null && (state.Url is null || TryWebAddress(state.Url, out _))) AddPage(state);
                tabs.SelectedIndex = Math.Clamp(saved.ActiveTab, 0, tabs.TabPages.Count - 1);
            }
            else
            {
                bookmarks.Restore([], _ => false);
                tabs.SelectedTab = AddPage();
            }
        }
        catch (Exception)
        {
            storageError = "Não foi possível restaurar as abas e os favoritos da Web.";
            tabs.SelectedTab = AddPage();
        }
    }

    private BrowserTab AddPage(TabState? state = null)
    {
        var page = new BrowserTab(state);
        tabs.TabPages.Add(page);
        return page;
    }

    private void NewPage()
    {
        tabs.SelectedTab = AddPage();
        FocusAddress();
    }

    private void FocusAddress()
    {
        address.Focus();
        address.SelectAll();
    }

    private void ShowBookmarks() => tabs.SelectedTab = favoritesTab;

    private void ToggleBookmarksBar()
    {
        showBookmarks = !showBookmarks;
        AttachChrome();
        ScheduleSave();
    }

    private void ReopenPage()
    {
        if (!closedPages.TryPop(out var entry)) return;
        var page = new BrowserTab(entry.State);
        tabs.TabPages.Insert(Math.Clamp(entry.Index, 1, tabs.TabPages.Count), page);
        tabs.SelectedTab = page;
    }

    private void SwitchTab(int direction)
    {
        var count = tabs.TabPages.Count - 1;
        if (count == 0) return;
        var index = tabs.SelectedIndex - 1;
        if (index < 0) index = direction > 0 ? -1 : 0;
        tabs.SelectedIndex = 1 + ((index + direction + count) % count);
    }

    private void JumpToTab(int index)
    {
        var count = tabs.TabPages.Count - 1;
        if (index == 9 && count > 0) tabs.SelectedIndex = count;
        else if (index <= count) tabs.SelectedIndex = index;
    }

    private Action? Shortcut(Keys keys)
    {
        if ((keys & Keys.Modifiers) == Keys.Control && (keys & Keys.KeyCode) is >= Keys.D1 and <= Keys.D9)
            return () => JumpToTab((keys & Keys.KeyCode) - Keys.D0);
        return keys switch
        {
            Keys.Control | Keys.L or Keys.Control | Keys.E or Keys.Alt | Keys.D or Keys.F6 => FocusAddress,
            Keys.Control | Keys.T => NewPage,
            Keys.Control | Keys.W => () => { if (Active is { } page) ClosePage(page); },
            Keys.Control | Keys.Shift | Keys.T => ReopenPage,
            Keys.Control | Keys.Tab or Keys.Control | Keys.PageDown => () => SwitchTab(1),
            Keys.Control | Keys.Shift | Keys.Tab or Keys.Control | Keys.PageUp => () => SwitchTab(-1),
            Keys.Alt | Keys.Left => () => WithPage(core => { if (core.CanGoBack) core.GoBack(); }),
            Keys.Alt | Keys.Right => () => WithPage(core => { if (core.CanGoForward) core.GoForward(); }),
            Keys.Control | Keys.R or Keys.F5 => () => ReloadPage(),
            Keys.Control | Keys.Shift | Keys.R or Keys.Control | Keys.F5 => () => ReloadPage(ignoreCache: true),
            Keys.Control | Keys.D => AddFavorite,
            Keys.Control | Keys.F => FindInPage,
            Keys.Control | Keys.Shift | Keys.B => ToggleBookmarksBar,
            Keys.Control | Keys.Shift | Keys.O => ShowBookmarks,
            _ => null,
        };
    }

    private async void FindInPage()
    {
        if (Active is not { } page || page.View?.CoreWebView2 is not { } core) return;
        try
        {
            var search = core.Environment.CreateFindOptions();
            search.FindTerm = "";
            await core.Find.StartAsync(search);
        }
        catch (Exception) { Report(page, "Não foi possível abrir a busca nesta página."); }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (Shortcut(keyData) is not { } action) return base.ProcessCmdKey(ref msg, keyData);
        action();
        return true;
    }

    private async void ReloadPage(bool ignoreCache = false)
    {
        if (Active is not { } page) return;
        if (page.PendingUrl is not null)
        {
            await NavigatePendingAsync(page);
            return;
        }
        if (page.View?.CoreWebView2 is not { } core) return;
        try
        {
            if (ignoreCache) await core.CallDevToolsProtocolMethodAsync("Page.reload", """{"ignoreCache":true}""");
            else core.Reload();
        }
        catch (Exception) { Report(page, "A página não respondeu. Tente recarregar."); }
    }

    private void ClosePage(BrowserTab page)
    {
        var index = tabs.TabPages.IndexOf(page);
        if (index < 0) return;
        closedPages.Push((new TabState(page.FullTitle, page.Url, page.Zoom), index));
        if (Active == page)
            tabs.SelectedIndex = index + 1 < tabs.TabPages.Count ? index + 1 : index - 1;
        if (chrome.Parent == page.Frame) AttachChrome();
        tabs.TabPages.Remove(page);
        page.Dispose();
        ScheduleSave();
    }

    public async Task ActivateAsync()
    {
        if (IsDisposed || Disposing) return;
        AttachChrome();
        UpdateToolbar(updateAddress: true);
        if (Active is { } page) await NavigatePendingAsync(page);
    }

    private async Task GoAsync()
    {
        var value = address.Text.Trim();
        if (value.Length == 0) return;
        if (!TryNavigation(value, out var url))
        {
            feedback.Text = "Digite um endereço http ou https válido.";
            return;
        }
        address.Text = url;
        address.Modified = false;
        await OpenAddressAsync(url);
    }

    private async void OpenBookmark(BrowserBookmark bookmark, bool newTab)
    {
        if (!TryWebAddress(bookmark.Url, out var url)) return;
        if (newTab) tabs.SelectedTab = AddPage(new TabState(bookmark.Title, url));
        else await OpenAddressAsync(url);
    }

    private async Task OpenAddressAsync(string url)
    {
        var page = Active;
        if (page is null)
        {
            page = AddPage(new TabState(null, url));
            tabs.SelectedTab = page;
        }
        else
        {
            SetPageAddress(page, url);
            page.PendingUrl = url;
            await NavigatePendingAsync(page);
        }
    }

    private async Task NavigatePendingAsync(BrowserTab page)
    {
        if (page.PendingUrl is null || page.IsDisposed) return;
        try
        {
            var core = await EnsureCoreAsync(page);
            if (page.IsDisposed || IsDisposed || core is null || page.PendingUrl is not { } url) return;
            page.PendingUrl = null;
            core.Navigate(url);
        }
        catch (Exception)
        {
            page.PendingUrl ??= page.Url;
            Report(page, "Não foi possível carregar a página. Use Recarregar para tentar novamente.");
        }
    }

    private async Task<CoreWebView2?> EnsureCoreAsync(BrowserTab page)
    {
        if (page.IsDisposed || IsDisposed || Disposing) return null;
        var initialization = page.Initialization ??= InitializeAsync(page);
        try { return await initialization; }
        catch
        {
            if (page.Initialization == initialization)
            {
                page.Initialization = null;
                page.View?.Dispose();
                page.View = null;
            }
            throw;
        }
    }

    private async Task<CoreWebView2?> InitializeAsync(BrowserTab page)
    {
        var current = environment ??= CoreWebView2Environment.CreateAsync(userDataFolder: profilePath);
        CoreWebView2Environment profile;
        try { profile = await current; }
        catch
        {
            if (environment == current) environment = null;
            throw;
        }
        if (page.IsDisposed || IsDisposed || Disposing) return null;
        var view = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.White };
        page.View = view;
        page.Surface.Controls.Add(view);
        view.BringToFront();
        await view.EnsureCoreWebView2Async(profile);
        if (page.IsDisposed || IsDisposed || Disposing) return null;

        var core = view.CoreWebView2;
        view.ZoomFactor = page.Zoom;
        void RememberZoom()
        {
            if (page.Navigating || page.IsDisposed || view.ZoomFactor == page.Zoom) return;
            page.Zoom = view.ZoomFactor;
            ScheduleSave();
        }
        view.ZoomFactorChanged += (_, _) => RememberZoom();
        view.KeyDown += (_, e) =>
        {
            if (Active == page && e.Control && e.KeyCode is Keys.D0 or Keys.NumPad0)
            {
                e.Handled = e.SuppressKeyPress = true;
                view.ZoomFactor = 1;
                RememberZoom();
                return;
            }
            if (Active != page || Shortcut(e.KeyData) is not { } action) return;
            e.Handled = e.SuppressKeyPress = true;
            if (IsHandleCreated) BeginInvoke(action);
        };
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsWebMessageEnabled = false;
        core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
        core.NavigationStarting += (_, e) =>
        {
            if (TryWebAddress(e.Uri, out var url))
            {
                page.Navigating = true;
                SetPageAddress(page, url);
                Report(page, "Carregando…");
            }
            else if (e.Uri != Blank) e.Cancel = true;
        };
        core.SourceChanged += (_, _) =>
        {
            if (TryWebAddress(core.Source, out var url)) SetPageAddress(page, url);
        };
        core.DocumentTitleChanged += (_, _) =>
        {
            if (page.Url is not { } url) return;
            page.SetTitle(PageTitle(core.DocumentTitle, url));
            ScheduleSave();
        };
        core.HistoryChanged += (_, _) => { if (Active == page) UpdateToolbar(); };
        core.NavigationCompleted += (_, e) =>
        {
            if (view.ZoomFactor != page.Zoom) view.ZoomFactor = page.Zoom;
            page.Navigating = false;
            if (e.IsSuccess && TryWebAddress(core.Source, out var url))
            {
                SetPageAddress(page, url);
                var title = PageTitle(core.DocumentTitle, url);
                if (page.FullTitle != title)
                {
                    page.SetTitle(title);
                    ScheduleSave();
                }
            }
            Report(page, e.IsSuccess || e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled
                ? "" : "A página não carregou. Confira o endereço ou tente recarregar.");
        };
        core.NewWindowRequested += async (_, e) => await OpenWindowAsync(e);
        core.WindowCloseRequested += (_, _) =>
        {
            if (IsHandleCreated) BeginInvoke(() => { if (!IsDisposed && !Disposing) ClosePage(page); });
        };
        core.ProcessFailed += (_, _) => Report(page, "A página foi interrompida. Tente recarregar.");
        return core;
    }

    private async Task OpenWindowAsync(CoreWebView2NewWindowRequestedEventArgs request)
    {
        request.Handled = true;
        if (!request.IsUserInitiated || IsDisposed || Disposing ||
            (!string.IsNullOrEmpty(request.Uri) && request.Uri != Blank && !TryWebAddress(request.Uri, out _))) return;
        using var deferral = request.GetDeferral();
        var page = AddPage();
        try
        {
            var core = await EnsureCoreAsync(page);
            if (core is null || IsDisposed || page.IsDisposed) return;
            request.NewWindow = core;
            tabs.SelectedTab = page;
            ScheduleSave();
        }
        catch (Exception)
        {
            if (!IsDisposed && !Disposing)
            {
                ClosePage(page);
                feedback.Text = "Não foi possível abrir a nova aba.";
            }
        }
    }

    private void SetPageAddress(BrowserTab page, string url)
    {
        if (page.Url != url)
        {
            page.Url = url;
            page.SetTitle(PageTitle(null, url));
            ScheduleSave();
        }
        if (Active == page) UpdateToolbar(updateAddress: !address.Focused || !address.Modified);
    }

    private void WithPage(Action<CoreWebView2> action)
    {
        if (Active is not { } page || page.View?.CoreWebView2 is not { } core) return;
        try { action(core); }
        catch (Exception) { Report(page, "A página não respondeu. Tente recarregar."); }
    }

    private void AddFavorite()
    {
        if (Active is { Url: { } url } page) bookmarks.Bookmark(page.FullTitle, url);
    }

    private void Report(BrowserTab page, string message)
    {
        if (IsDisposed || Disposing || page.IsDisposed) return;
        page.Status = message;
        if (Active == page) UpdateToolbar();
    }

    private void UpdateToolbar(bool updateAddress = false)
    {
        if (IsDisposed || Disposing) return;
        var page = Active;
        var core = page?.View?.CoreWebView2;
        back.Enabled = core?.CanGoBack == true;
        forward.Enabled = core?.CanGoForward == true;
        reload.Enabled = page?.Url is not null;
        favorite.Enabled = page?.Url is not null;
        var bookmarked = bookmarks.Contains(page?.Url);
        favorite.Text = bookmarked ? "★" : "☆";
        Tip(favorite, bookmarked ? "Editar favorito · Ctrl+D" : "Adicionar aos favoritos · Ctrl+D");
        if (updateAddress)
        {
            address.Text = page?.Url ?? "";
            address.Modified = false;
        }
        feedback.Text = string.IsNullOrEmpty(page?.Status) ? storageError : page.Status;
    }

    private void ScheduleSave()
    {
        if (IsDisposed || Disposing) return;
        dirty = true;
        saveTimer.Stop();
        saveTimer.Start();
    }

    public void SaveSession()
    {
        saveTimer.Stop();
        if (!dirty) return;
        var pages = tabs.TabPages.OfType<BrowserTab>().Select(tab => new TabState(tab.FullTitle, tab.Url, tab.Zoom)).ToList();
        try
        {
            LocalJson.Write(statePath, new BrowserSession(pages, tabs.SelectedIndex, bookmarks.Snapshot, showBookmarks));
            dirty = false;
            storageError = "";
        }
        catch (Exception)
        {
            storageError = "Não foi possível salvar as abas e os favoritos da Web.";
            if (!IsDisposed && !Disposing) UpdateToolbar();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SaveSession();
            saveTimer.Dispose();
            tips.Dispose();
        }
        base.Dispose(disposing);
    }

    internal static bool TryNavigation(string input, out string url)
    {
        if (TryWebAddress(input, out url)) return true;
        if (!input.Any(char.IsWhiteSpace) &&
            Uri.TryCreate("https://" + input, UriKind.Absolute, out var host) && host.UserInfo.Length == 0 &&
            (host.Host.Contains('.') || host.Host == "localhost" || host.HostNameType == UriHostNameType.IPv6))
        {
            url = host.AbsoluteUri;
            return true;
        }
        if (Uri.TryCreate(input, UriKind.Absolute, out _) || input.Contains("://")) return false;
        url = "https://www.google.com/search?q=" + Uri.EscapeDataString(input);
        return true;
    }

    private static bool TryWebAddress(string? input, out string url)
    {
        if (Uri.TryCreate(input, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" &&
            uri.Host.Length > 0 && uri.UserInfo.Length == 0)
        {
            url = uri.AbsoluteUri;
            return true;
        }
        url = "";
        return false;
    }

    private static string PageTitle(string? title, string url) => string.IsNullOrWhiteSpace(title) ? new Uri(url).Host : title.Trim();

    private sealed record TabState(string? Title, string? Url, double Zoom = 1);
    private sealed record BrowserSession(List<TabState> Tabs, int ActiveTab, List<BrowserBookmark> Favorites, bool ShowBookmarks = true);

    private sealed class BrowserTab : TabPage
    {
        public string FullTitle { get; private set; } = "";
        internal string? Url;
        internal string? PendingUrl;
        internal string Status = "";
        internal double Zoom;
        internal bool Navigating;
        internal WebView2? View;
        internal Task<CoreWebView2?>? Initialization;
        internal readonly TableLayoutPanel Frame = PageFrame();
        internal readonly Panel Surface = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };

        public BrowserTab(TabState? state)
        {
            BackColor = Color.White;
            Zoom = state?.Zoom is >= .25 and <= 5 and var zoom ? zoom : 1;
            PendingUrl = Url = state?.Url;
            SetTitle(Url is { } url ? PageTitle(state?.Title, url) : "Nova aba");
            Surface.Controls.Add(new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Ui.Muted,
                Text = "Digite um endereço ou pesquise na barra acima." });
            Frame.Controls.Add(Surface, 0, 1);
            Controls.Add(Frame);
        }

        public void SetTitle(string title)
        {
            FullTitle = title;
            Text = title.Length <= 28 ? title : title[..27] + "…";
            ToolTipText = title;
        }
    }
}
