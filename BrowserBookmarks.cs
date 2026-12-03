namespace WhatsBrowser;

internal sealed record BrowserBookmark(string Title, string? Url, Guid Id = default, Guid? ParentId = null)
{
    internal bool IsFolder => Url is null;
}

internal sealed class BrowserBookmarks
{
    private readonly IWin32Window owner;
    private readonly Action<BrowserBookmark, bool> open;
    private readonly List<BrowserBookmark> entries = [];
    private readonly TreeView tree = new()
    {
        Dock = DockStyle.Fill, HideSelection = false, FullRowSelect = true,
        AccessibleName = "Pastas e favoritos",
    };
    internal readonly ToolStrip Bar = new()
    {
        Dock = DockStyle.Fill, GripStyle = ToolStripGripStyle.Hidden, RenderMode = ToolStripRenderMode.System,
        BackColor = Color.FromArgb(239, 247, 242), Padding = new Padding(10, 0, 8, 0),
        CanOverflow = true, AccessibleName = "Barra de favoritos",
    };
    internal readonly Control Manager;
    internal event Action? Changed;
    internal List<BrowserBookmark> Snapshot => [..entries];
    private BrowserBookmark? Selected => tree.SelectedNode?.Tag is BrowserBookmark selected
        ? entries.Find(item => item.Id == selected.Id) : null;

    internal BrowserBookmarks(IWin32Window owner, Action<BrowserBookmark, bool> open, Action showManager)
    {
        this.owner = owner;
        this.open = open;
        Manager = BuildManager();
        var options = new ContextMenuStrip();
        options.Items.Add("Nova pasta…", null, (_, _) => Edit(null, createFolder: true));
        options.Items.Add("Organizar favoritos", null, (_, _) => showManager());
        Bar.ContextMenuStrip = options;
        Bar.Disposed += (_, _) => options.Dispose();
    }

    internal bool Contains(string? url) => url is not null && entries.Any(item => item.Url == url);

    internal void Restore(IEnumerable<BrowserBookmark> data, Func<string, bool> canNavigate)
    {
        entries.Clear();
        var ids = new HashSet<Guid>();
        foreach (var item in data)
        {
            if (item is null || item.Url is { } url && !canNavigate(url)) continue;
            var id = item.Id;
            if (id == Guid.Empty || !ids.Add(id))
            {
                id = Guid.NewGuid();
                ids.Add(id);
            }
            var title = string.IsNullOrWhiteSpace(item.Title)
                ? item.Url is { } site ? new Uri(site).Host : "Pasta"
                : item.Title.Trim();
            entries.Add(item with { Id = id, Title = title });
        }
        var folders = entries.Where(item => item.IsFolder).ToDictionary(item => item.Id);
        for (var i = 0; i < entries.Count; i++)
        {
            var item = entries[i];
            var visited = new HashSet<Guid> { item.Id };
            for (var parent = item.ParentId; parent is { } id;)
            {
                if (!visited.Add(id) || !folders.TryGetValue(id, out var folder))
                {
                    entries[i] = item with { ParentId = null };
                    break;
                }
                parent = folder.ParentId;
            }
        }
        Present();
    }

    internal void Bookmark(string title, string url)
    {
        var existing = entries.FirstOrDefault(item => item.Url == url);
        Edit(existing ?? new BrowserBookmark(title, url, Guid.NewGuid()), createFolder: false);
    }

    private Control BuildManager()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(14) };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        var add = Ui.Button("Nova pasta", primary: true);
        var launch = Ui.Button("Abrir em nova aba");
        var edit = Ui.Button("Editar / mover");
        var remove = Ui.Button("Remover");
        var row = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
        row.Controls.AddRange([add, launch, edit, remove]);
        var address = new Label { Dock = DockStyle.Fill, ForeColor = Ui.Muted, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
        layout.Controls.Add(row, 0, 0);
        layout.Controls.Add(tree, 0, 1);
        layout.Controls.Add(address, 0, 2);
        add.Click += (_, _) => Edit(null, createFolder: true, SelectedFolder());
        launch.Click += (_, _) => OpenSelected();
        edit.Click += (_, _) => { if (Selected is { } selected) Edit(selected, createFolder: selected.IsFolder); };
        remove.Click += (_, _) => RemoveSelected();
        tree.AfterSelect += (_, _) =>
        {
            var selected = Selected;
            edit.Enabled = remove.Enabled = selected is not null;
            launch.Enabled = selected is { Url: not null };
            address.Text = selected?.Url ?? "";
        };
        tree.NodeMouseDoubleClick += (_, e) =>
        {
            if (e.Node?.Tag is BrowserBookmark { Url: not null } bookmark) open(bookmark, true);
        };
        tree.KeyDown += (_, e) =>
        {
            switch (e.KeyCode)
            {
                case Keys.Enter when Selected is { Url: not null }: OpenSelected(); break;
                case Keys.F2 when Selected is { } selected: Edit(selected, createFolder: selected.IsFolder); break;
                case Keys.Delete: RemoveSelected(); break;
                default: return;
            }
            e.SuppressKeyPress = true;
        };
        return layout;
    }

    private Guid? SelectedFolder() => Selected is { } item ? item.IsFolder ? item.Id : item.ParentId : null;

    private void OpenSelected()
    {
        if (Selected is { Url: not null } item) open(item, true);
    }

    private void RemoveSelected()
    {
        if (Selected is not { } item) return;
        var remove = Descendants(item.Id);
        if (remove.Count > 1 && MessageBox.Show(owner, $"Remover a pasta “{item.Title}” e tudo dentro dela?", "Remover pasta",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        entries.RemoveAll(entry => remove.Contains(entry.Id));
        Present(item.ParentId);
        Changed?.Invoke();
    }

    private HashSet<Guid> Descendants(Guid origin)
    {
        var result = new HashSet<Guid> { origin };
        var queue = new Queue<Guid>();
        queue.Enqueue(origin);
        while (queue.TryDequeue(out var parent))
            foreach (var item in entries.Where(item => item.ParentId == parent))
                if (result.Add(item.Id)) queue.Enqueue(item.Id);
        return result;
    }

    private void Edit(BrowserBookmark? item, bool createFolder, Guid? parentId = null)
    {
        var existing = item is not null && entries.Any(bookmark => bookmark.Id == item.Id);
        var blocked = item is not null && item.IsFolder ? Descendants(item.Id) : [];
        using var dialog = new Form
        {
            Text = createFolder ? existing ? "Editar pasta" : "Nova pasta" : existing ? "Editar favorito" : "Adicionar favorito",
            StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(455, 151),
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            ShowInTaskbar = false, BackColor = Color.White,
        };
        var name = new TextBox { Text = item?.Title ?? "", MaxLength = 150, Dock = DockStyle.Fill, AccessibleName = "Nome" };
        var folders = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Pasta de destino" };
        folders.Items.Add(new FolderChoice(null, "Barra de favoritos"));
        var allFolders = entries.Where(bookmark => bookmark.IsFolder).ToDictionary(bookmark => bookmark.Id);
        foreach (var folder in allFolders.Values)
        {
            if (blocked.Contains(folder.Id)) continue;
            var path = new Stack<string>();
            for (BrowserBookmark? current = folder; current is not null;
                current = current.ParentId is { } id && allFolders.TryGetValue(id, out var higher) ? higher : null)
                path.Push(current.Title);
            folders.Items.Add(new FolderChoice(folder.Id, string.Join(" / ", path)));
        }
        folders.SelectedIndex = Math.Max(0, folders.Items.Cast<FolderChoice>().ToList().FindIndex(choice => choice.Id == (item?.ParentId ?? parentId)));
        var save = Ui.Button("Salvar", primary: true);
        save.DialogResult = DialogResult.OK;
        save.Enabled = !string.IsNullOrWhiteSpace(name.Text);
        name.TextChanged += (_, _) => save.Enabled = !string.IsNullOrWhiteSpace(name.Text);
        var cancel = Ui.Button("Cancelar");
        cancel.DialogResult = DialogResult.Cancel;
        dialog.AcceptButton = save;
        dialog.CancelButton = cancel;
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        actions.Controls.AddRange([save, cancel]);
        var fields = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, Padding = new Padding(12) };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 58));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        fields.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        fields.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        fields.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        fields.Controls.Add(new Label { Text = "Nome", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, 0);
        fields.Controls.Add(name, 1, 0);
        fields.Controls.Add(new Label { Text = "Pasta", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, 1);
        fields.Controls.Add(folders, 1, 1);
        fields.Controls.Add(actions, 0, 2);
        fields.SetColumnSpan(actions, 2);
        dialog.Controls.Add(fields);
        if (dialog.ShowDialog(owner) != DialogResult.OK) return;
        var updated = new BrowserBookmark(name.Text.Trim(), item?.Url, item?.Id ?? Guid.NewGuid(),
            (folders.SelectedItem as FolderChoice)?.Id);
        if (existing) entries[entries.FindIndex(bookmark => bookmark.Id == updated.Id)] = updated;
        else entries.Add(updated);
        Present(updated.Id);
        Changed?.Invoke();
    }

    private void Present(Guid? select = null)
    {
        var previous = select ?? Selected?.Id;
        var expanded = new HashSet<Guid>();
        void ReadExpanded(TreeNodeCollection nodes)
        {
            foreach (TreeNode node in nodes)
            {
                if (node.IsExpanded && node.Tag is BrowserBookmark item) expanded.Add(item.Id);
                ReadExpanded(node.Nodes);
            }
        }
        ReadExpanded(tree.Nodes);
        var children = entries.ToLookup(item => item.ParentId);
        TreeNode? current = null;
        void FillTree(TreeNode parent, Guid? id)
        {
            foreach (var item in children[id])
            {
                var node = parent.Nodes.Add(item.IsFolder ? "▸  " + item.Title : item.Title);
                node.Tag = item;
                if (item.Id == previous) current = node;
                FillTree(node, item.Id);
                if (expanded.Contains(item.Id)) node.Expand();
            }
        }

        tree.BeginUpdate();
        tree.Nodes.Clear();
        var root = tree.Nodes.Add("Barra de favoritos");
        FillTree(root, null);
        root.Expand();
        tree.SelectedNode = current ?? root;
        current?.EnsureVisible();
        tree.EndUpdate();

        while (Bar.Items.Count > 0)
        {
            var old = Bar.Items[0];
            Bar.Items.RemoveAt(0);
            old.Dispose();
        }
        foreach (var item in children[null])
        {
            ToolStripItem control;
            if (item.IsFolder)
            {
                var folder = new ToolStripDropDownButton("▸ " + ShortTitle(item.Title));
                FillMenu(folder.DropDownItems, item.Id);
                control = folder;
            }
            else
            {
                control = new ToolStripButton(ShortTitle(item.Title));
                control.Click += (_, _) => open(item, (Control.ModifierKeys & Keys.Control) != 0);
            }
            control.ToolTipText = item.Url ?? item.Title;
            Bar.Items.Add(control);
        }
        if (Bar.Items.Count == 0)
        {
            var add = new ToolStripButton("+ Nova pasta");
            add.Click += (_, _) => Edit(null, createFolder: true);
            Bar.Items.Add(add);
        }

        void FillMenu(ToolStripItemCollection menu, Guid id)
        {
            foreach (var item in children[id])
            {
                var entry = new ToolStripMenuItem(item.Title.Replace("&", "&&")) { ToolTipText = item.Url ?? item.Title };
                if (item.IsFolder) FillMenu(entry.DropDownItems, item.Id);
                else entry.Click += (_, _) => open(item, (Control.ModifierKeys & Keys.Control) != 0);
                menu.Add(entry);
            }
            if (menu.Count == 0) menu.Add(new ToolStripMenuItem("Pasta vazia") { Enabled = false });
        }
    }

    private static string ShortTitle(string title) => (title.Length <= 24 ? title : title[..23] + "…").Replace("&", "&&");

    private sealed record FolderChoice(Guid? Id, string Name)
    {
        public override string ToString() => Name;
    }
}
