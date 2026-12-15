using System.Drawing.Drawing2D;

namespace WhatsBrowser;

internal sealed record CanvasViewport(float Zoom, float X, float Y);

internal sealed class FlowCanvas : Control
{
    public const int InputPort = -2;
    public const int FullOutput = -1;
    private const int CardWidth = 292;
    private const int HeaderHeight = 42;
    private const int RowsTop = 113;
    private const int RowHeight = 29;
    private const float MinZoom = .06f;
    private const float MaxZoom = 1.8f;
    internal const int GridStep = 24;
    private readonly ContextMenuStrip portMenu = new();
    private readonly ToolTip hints = new();
    private ReplyFlow? flow;
    private IReadOnlyList<FlowStage>? externalDestinations;
    private Guid selected;
    private int branch;
    private (Guid Node, int Output)? pending;
    private PointF offset = new(12, 12);
    private PointF pointer;
    private float zoom = 1;
    private Point mouseStart;
    private PointF originalOffset;
    private Guid? dragStage;
    private Point dragStart;
    private Point dragPosition;
    private bool panning;
    private bool resizeFit;

    public event Action<Guid, int>? StageSelected;
    public event Action<Guid, Point>? StageMoved;
    public event Action<Guid, int, Guid>? ConnectRequested;
    public event Action<Guid, int, PortSide>? PortMoved;
    public event Action<Guid>? WaitToggled;
    public event Action<Guid, bool>? ScriptRequested;
    public event Action? BackgroundClicked;
    public event Action? CopyRequested;
    public event Action? PasteRequested;
    public event Action<CanvasViewport>? ViewportChanged;

    public FlowCanvas()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Ui.Canvas;
        TabStop = true;
        AccessibleName = "Canvas de blocos e conexões";
        hints.SetToolTip(this, "Arraste o título para mover o bloco. Use a roda para aproximar e o botão direito no conector para mudar de face.");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { portMenu.Dispose(); hints.Dispose(); }
        base.Dispose(disposing);
    }

    public void Present(ReplyFlow flow, Guid selected, int branch, IReadOnlyList<FlowStage>? externalDestinations = null)
    {
        this.flow = flow;
        this.externalDestinations = externalDestinations;
        this.selected = selected;
        this.branch = branch;
        Invalidate();
    }

    public void CancelConnection()
    {
        pending = null;
        Invalidate();
    }

    public static bool Waits(ReplyFlow flow, FlowStage stage) => stage.WaitForInput ??
        !flow.Stages.Any(origin => origin.ContinueWithSameInput && origin.Branches.Any(rule => rule.NextStageId == stage.Id));

    public Point NewStagePoint(FlowStage? prototype = null)
    {
        var point = Point.Round(ToWorld(new PointF(ClientSize.Width * .43f, ClientSize.Height * .25f)));
        return FreePoint(point, prototype is null ? null : BoundsOf(prototype).Size);
    }

    public Dictionary<Guid, Point> ArrangeBlocks()
    {
        var result = new Dictionary<Guid, Point>();
        if (flow is null) return result;
        var stages = flow.Stages.ToDictionary(stage => stage.Id);
        var depth = new Dictionary<Guid, int>();
        foreach (var root in flow.Stages.OrderByDescending(stage => stage.Id == flow.StartStageId))
        {
            if (!depth.TryAdd(root.Id, 0)) continue;
            var queue = new Queue<FlowStage>();
            queue.Enqueue(root);
            while (queue.TryDequeue(out var stage))
            {
                IEnumerable<Guid?> targets = stage.FullScript is not null ? [stage.FullScriptTarget] :
                    stage.Branches.Select(branch => branch.NextStageId);
                foreach (var target in targets)
                    if (target is { } id && stages.TryGetValue(id, out var next) && depth.TryAdd(id, depth[stage.Id] + 1))
                        queue.Enqueue(next);
            }
        }
        const int columnWidth = 4800;
        var column = 72;
        var y = 72;
        foreach (var layer in depth.GroupBy(item => item.Value).OrderBy(group => group.Key))
        {
            var x = column;
            var height = 0;
            foreach (var item in layer)
            {
                var bounds = BoundsOf(stages[item.Key]);
                if (x > column && x + bounds.Width > column + columnWidth)
                {
                    x = column;
                    y += height + GridStep * 3;
                    height = 0;
                }
                if (y + Math.Max(height, bounds.Height) >= 90_000)
                {
                    column += columnWidth + GridStep * 6;
                    x = column;
                    y = 72;
                    height = 0;
                }
                result[item.Key] = new Point(x, y);
                x += GridCeiling(bounds.Width) + GridStep * 2;
                height = Math.Max(height, GridCeiling(bounds.Height));
            }
            y += height + GridStep * 4;
        }
        return result;
    }

    private static int GridCeiling(float value) => (int)Math.Ceiling(value / GridStep) * GridStep;

    internal static Point SnapToGrid(Point world) => new(
        (int)Math.Round((double)world.X / GridStep) * GridStep,
        (int)Math.Round((double)world.Y / GridStep) * GridStep);

    public Point TargetPoint(FlowStage source, PortSide side)
    {
        var bounds = BoundsOf(source);
        var point = side switch
        {
            PortSide.Left => new Point((int)bounds.Left - CardWidth - 95, source.Y),
            PortSide.Right => new Point((int)bounds.Right + 95, source.Y),
            PortSide.Top => new Point(source.X, source.Y - RowsTop - RowHeight - 108),
            _ => new Point(source.X, (int)bounds.Bottom + 105),
        };
        return FreePoint(point);
    }

    private Point FreePoint(Point point, SizeF? prototype = null)
    {
        if (flow is null) return point;
        var size = prototype ?? new SizeF(CardWidth, RowsTop + RowHeight);
        var boxes = flow.Stages.Select(BoundsOf).ToArray();
        for (var i = 0; i < boxes.Length; i++)
        {
            var area = new RectangleF(point, size);
            var bottom = boxes.Where(box => box.IntersectsWith(area)).Select(box => box.Bottom).DefaultIfEmpty(point.Y).Max();
            if (bottom <= point.Y) break;
            point.Y = (int)bottom + 36;
        }
        return point;
    }

    public void Fit()
    {
        if (flow is null) return;
        if (ClientSize.Width < 100 || ClientSize.Height < 85) { resizeFit = true; return; }
        var bounds = flow.Stages.Select(BoundsOf).Aggregate(RectangleF.Union);
        zoom = Math.Clamp(Math.Min((Width - 48) / bounds.Width, (Height - 55) / bounds.Height), MinZoom, 1.15f);
        Center(bounds);
    }

    public bool RestoreViewport(CanvasViewport viewport)
    {
        if (!float.IsFinite(viewport.X) || !float.IsFinite(viewport.Y) || viewport.Zoom is not (>= MinZoom and <= MaxZoom)) return false;
        resizeFit = false;
        zoom = viewport.Zoom;
        offset = new PointF(viewport.X, viewport.Y);
        Invalidate();
        return true;
    }

    public void CenterOn(FlowStage stage)
    {
        var bounds = BoundsOf(stage);
        bounds.Height = Math.Min(160, bounds.Height);
        Center(bounds);
    }

    private void Center(RectangleF bounds)
    {
        offset = new PointF((Width - bounds.Width * zoom) / 2 - bounds.X * zoom,
            (Height - bounds.Height * zoom) / 2 - bounds.Y * zoom);
        NotifyViewport();
        Invalidate();
    }

    private void NotifyViewport() => ViewportChanged?.Invoke(new CanvasViewport(zoom, offset.X, offset.Y));

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (resizeFit && Width >= 100 && Height >= 85) { resizeFit = false; Fit(); }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (flow is null) return;
        var graphics = e.Graphics;
        var step = GridStep * zoom;
        var gap = step * Math.Max(1, MathF.Ceiling(13 / step));
        using var dots = new SolidBrush(Color.FromArgb(197, 214, 205));
        for (var x = offset.X % gap; x < Width; x += gap)
            for (var y = offset.Y % gap; y < Height; y += gap)
                graphics.FillEllipse(dots, x, y, 1.6f, 1.6f);

        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var state = graphics.Save();
        graphics.TranslateTransform(offset.X, offset.Y);
        graphics.ScaleTransform(zoom, zoom);
        var nodes = flow.Stages.ToDictionary(stage => stage.Id, stage => (Box: BoundsOf(stage), Ports: GetPorts(stage)));
        using var edge = new Pen(Color.FromArgb(91, 137, 115), 1.8f / Math.Max(zoom, .65f));
        using var picked = new Pen(Ui.Green, 2.8f / Math.Max(zoom, .65f));
        using var dash = new Pen(Ui.Green, 2 / Math.Max(zoom, .65f)) { DashStyle = DashStyle.Dash };
        foreach (var (id, node) in nodes)
            foreach (var outgoing in node.Ports.Where(port => port.Index != InputPort))
                if (outgoing.Target is { } to && nodes.TryGetValue(to, out var target))
                    DrawEdge(graphics, id == selected && (outgoing.Index == branch || outgoing.Index == FullOutput) ? picked : edge,
                        outgoing, target.Ports[0]);
        if (pending is { } wire && nodes.TryGetValue(wire.Node, out var origin))
        {
            var port = origin.Ports.FirstOrDefault(port => port.Index == wire.Output);
            if (port is not null) DrawEdge(graphics, dash, port, null, pointer);
        }

        var start = ToWorld(PointF.Empty);
        var end = ToWorld(new PointF(Width, Height));
        var view = RectangleF.FromLTRB(start.X - 12, start.Y - 12, end.X + 12, end.Y + 12);
        using var title = new Font("Segoe UI", 16, FontStyle.Bold, GraphicsUnit.Pixel);
        using var body = new Font("Segoe UI", 13, FontStyle.Regular, GraphicsUnit.Pixel);
        using var small = new Font("Segoe UI", 12, FontStyle.Regular, GraphicsUnit.Pixel);
        using var ink = new SolidBrush(Ui.Ink);
        using var muted = new SolidBrush(Ui.Muted);
        using var green = new SolidBrush(Ui.Green);
        using var pale = new SolidBrush(Color.FromArgb(224, 241, 231));
        using var soft = new SolidBrush(Color.FromArgb(245, 249, 247));
        using var border = new Pen(Ui.Border);
        using var focus = new Pen(Ui.Green, 2);
        using var text = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        foreach (var stage in flow.Stages)
        {
            var node = nodes[stage.Id];
            var box = node.Box;
            if (!view.IntersectsWith(box)) continue;
            var active = stage.Id == selected;
            var initial = stage.Id == flow.StartStageId;
            using var frame = Rounded(box, 10);
            graphics.FillPath(Brushes.White, frame);
            graphics.DrawPath(active ? focus : border, frame);
            if (zoom >= .25f)
            {
                var header = new RectangleF(box.X + 1, box.Y + 1, box.Width - 2, HeaderHeight);
                using var headerPath = Rounded(header, 9);
                graphics.FillPath(initial || active ? pale : soft, headerPath);
                graphics.DrawString(stage.Name, title, ink, new RectangleF(box.X + 12, box.Y + 10, box.Width - (initial ? 70 : 23), 24), text);
                if (initial) graphics.DrawString("Início", small, green, box.Right - 48, box.Y + 13);
                var check = WaitBounds(box);
                var tick = new RectangleF(check.X, check.Y + 2, 15, 15);
                var waits = Waits(flow, stage);
                graphics.FillRectangle(waits ? green : Brushes.White, tick);
                graphics.DrawRectangle(focus, tick.X, tick.Y, tick.Width, tick.Height);
                if (waits)
                {
                    using var white = new Pen(Color.White, 1.8f);
                    graphics.DrawLines(white, [new PointF(tick.X + 3, tick.Y + 8), new(tick.X + 6, tick.Y + 11), new(tick.X + 12, tick.Y + 4)]);
                }
                graphics.DrawString("Esperar entrada", body, ink, check.X + 23, check.Y);
                DrawButton(ScriptBounds(box, false), "Script pré-saída", stage.PreScript.Length > 0);
                DrawButton(ScriptBounds(box, true), "Script completo", stage.FullScript is not null);
                if (stage.FullScript is not null)
                {
                    var target = flow.Stages.FirstOrDefault(item => item.Id == stage.FullScriptTarget)?.Name ??
                        externalDestinations?.FirstOrDefault(item => item.Id == stage.FullScriptTarget)?.Name ?? "Finalizar";
                    graphics.DrawString($"Destino  ·  {target}", body, ink, RowBounds(box, 0), text);
                }
                else if (stage.Branches.Count == 0)
                    graphics.DrawString("Nenhuma saída", body, muted, RowBounds(box, 0), text);
                else
                    for (var i = 0; i < stage.Branches.Count; i++)
                    {
                        var row = RowBounds(box, i);
                        if (active && i == branch) graphics.FillRectangle(pale, row);
                        var rule = stage.Branches[i];
                        graphics.DrawString(RuleEditor.BranchLabel(rule), body, ink, new RectangleF(row.X + 4, row.Y + 4, row.Width * .57f, 24), text);
                        graphics.DrawString(ActionText(rule.Action), small, muted,
                            new RectangleF(row.X + row.Width * .59f, row.Y + 5, row.Width * .4f, 24), text);
                    }
            }
            foreach (var port in node.Ports)
            {
                var square = new RectangleF(port.Point.X - 5, port.Point.Y - 5, 10, 10);
                if (port.Index == InputPort)
                {
                    graphics.FillRectangle(Brushes.White, square);
                    graphics.DrawRectangle(focus, square.X, square.Y, square.Width, square.Height);
                }
                else
                {
                    graphics.FillEllipse(port.Target is null ? Brushes.White : green, square);
                    graphics.DrawEllipse(focus, square);
                }
            }
        }

        void DrawButton(RectangleF bounds, string label, bool configured)
        {
            using var shape = Rounded(bounds, 5);
            graphics.FillPath(configured ? pale : soft, shape);
            graphics.DrawPath(border, shape);
            graphics.DrawString(label, small, ink, bounds.X + 8, bounds.Y + 5);
        }

        graphics.Restore(state);
        var footer = pending is null ? $"{zoom:P0}  ·  Botão direito no conector para mudar a face" :
            "Selecione o bloco de destino · Esc para cancelar";
        var footerWidth = graphics.MeasureString(footer, Font).Width + 14;
        graphics.FillRectangle(Brushes.White, 6, Height - Font.Height - 11, footerWidth, Font.Height + 7);
        graphics.DrawString(footer, Font, muted, 12, Height - Font.Height - 8);
    }

    private static string ActionText(ReplyAction action) => action switch
    {
        ReplyAction.Text => "Enviar texto",
        ReplyAction.Files => "Enviar arquivos",
        ReplyAction.None => "Não enviar",
        ReplyAction.Script => "JavaScript",
        _ => "Selecionar opção",
    };

    private static GraphicsPath Rounded(RectangleF box, float radius)
    {
        var curve = new GraphicsPath();
        var d = radius * 2;
        curve.AddArc(box.Left, box.Top, d, d, 180, 90);
        curve.AddArc(box.Right - d, box.Top, d, d, 270, 90);
        curve.AddArc(box.Right - d, box.Bottom - d, d, d, 0, 90);
        curve.AddArc(box.Left, box.Bottom - d, d, d, 90, 90);
        curve.CloseFigure();
        return curve;
    }

    private static void DrawEdge(Graphics graphics, Pen pen, Port from, Port? to, PointF free = default)
    {
        var end = to?.Point ?? free;
        var start = from.Point;
        var first = Normal(from.Side);
        var last = to is null ? PointF.Empty : Normal(to.Side);
        var distance = Math.Clamp((Math.Abs(end.X - start.X) + Math.Abs(end.Y - start.Y)) * .38f, 30, 170);
        graphics.DrawBezier(pen, start, new PointF(start.X + first.X * distance, start.Y + first.Y * distance),
            new PointF(end.X + last.X * distance, end.Y + last.Y * distance), end);
        if (to is null) return;
        graphics.DrawLine(pen, end, new PointF(end.X + last.X * 10 - last.Y * 4, end.Y + last.Y * 10 + last.X * 4));
        graphics.DrawLine(pen, end, new PointF(end.X + last.X * 10 + last.Y * 4, end.Y + last.Y * 10 - last.X * 4));
    }

    private static PointF Normal(PortSide side) => side switch
    {
        PortSide.Top => new(0, -1), PortSide.Bottom => new(0, 1), PortSide.Left => new(-1, 0), _ => new(1, 0),
    };

    private RectangleF BoundsOf(FlowStage stage)
    {
        var at = dragStage == stage.Id ? dragPosition : new Point(stage.X, stage.Y);
        var rows = stage.FullScript is null ? Math.Max(1, stage.Branches.Count) : 1;
        var width = stage.FullScript is null ? Math.Max(CardWidth, (stage.Branches.Count + 2) * 17) : CardWidth;
        return new RectangleF(at.X, at.Y, width, RowsTop + rows * RowHeight + 8);
    }

    private static RectangleF WaitBounds(RectangleF box) => new(box.X + 12, box.Y + 52, 155, 22);
    private static RectangleF ScriptBounds(RectangleF box, bool full) => new(box.X + (full ? 145 : 12), box.Y + 77, full ? 126 : 123, 26);
    private static RectangleF RowBounds(RectangleF box, int index) => new(box.X + 10, box.Y + RowsTop + index * RowHeight, box.Width - 20, RowHeight - 2);

    private Port[] GetPorts(FlowStage stage)
    {
        var box = BoundsOf(stage);
        var specs = new List<(int Index, PortSide Side, Guid? Target)> { (InputPort, stage.InputSide, null) };
        if (stage.FullScript is not null) specs.Add((FullOutput, stage.FullScriptOutputSide, stage.FullScriptTarget));
        else for (var i = 0; i < stage.Branches.Count; i++) specs.Add((i, stage.Branches[i].OutputSide, stage.Branches[i].NextStageId));
        var counts = specs.GroupBy(spec => spec.Side).ToDictionary(group => group.Key, group => group.Count());
        var ranks = new int[4];
        return specs.Select(spec =>
        {
            var fraction = (float)++ranks[(int)spec.Side] / (counts[spec.Side] + 1);
            var point = spec.Side switch
            {
                PortSide.Top => new PointF(box.Left + box.Width * fraction, box.Top),
                PortSide.Bottom => new PointF(box.Left + box.Width * fraction, box.Bottom),
                PortSide.Left => new PointF(box.Left, box.Top + box.Height * fraction),
                _ => new PointF(box.Right, box.Top + box.Height * fraction),
            };
            return new Port(spec.Index, spec.Side, point, spec.Target);
        }).ToArray();
    }

    private PointF ToWorld(PointF screen) => new((screen.X - offset.X) / zoom, (screen.Y - offset.Y) / zoom);

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (flow is null) return;
        Focus();
        pointer = ToWorld(e.Location);
        var target = flow.Stages.AsEnumerable().Reverse().FirstOrDefault(stage => BoundsOf(stage).Contains(pointer));
        if (e.Button == MouseButtons.Left && pending is { } wire && target is not null)
        {
            CancelConnection();
            ConnectRequested?.Invoke(wire.Node, wire.Output, target.Id);
            return;
        }
        if (e.Button is MouseButtons.Left or MouseButtons.Right)
            foreach (var stage in flow.Stages.AsEnumerable().Reverse())
            {
                var tolerance = Math.Min(14, 8 / zoom);
                var box = BoundsOf(stage);
                box.Inflate(tolerance, tolerance);
                if (!box.Contains(pointer)) continue;
                var port = GetPorts(stage).FirstOrDefault(port => Math.Abs(port.Point.X - pointer.X) <= tolerance &&
                    Math.Abs(port.Point.Y - pointer.Y) <= tolerance);
                if (port is null) continue;
                if (e.Button == MouseButtons.Right) PickSide(stage, port, e.Location);
                else if (port.Index != InputPort)
                {
                    StageSelected?.Invoke(stage.Id, port.Index);
                    pending = (stage.Id, port.Index);
                    Invalidate();
                }
                else if (pending is { } connector)
                {
                    CancelConnection();
                    ConnectRequested?.Invoke(connector.Node, connector.Output, stage.Id);
                }
                return;
            }

        if (e.Button == MouseButtons.Left && target is not null)
        {
            var box = BoundsOf(target);
            if (zoom >= .25f && WaitBounds(box).Contains(pointer)) { WaitToggled?.Invoke(target.Id); return; }
            if (zoom >= .25f && ScriptBounds(box, false).Contains(pointer)) { ScriptRequested?.Invoke(target.Id, false); return; }
            if (zoom >= .25f && ScriptBounds(box, true).Contains(pointer)) { ScriptRequested?.Invoke(target.Id, true); return; }
            var row = (int)Math.Floor((pointer.Y - box.Top - RowsTop) / RowHeight);
            StageSelected?.Invoke(target.Id, target.FullScript is not null ? FullOutput : Math.Max(row, 0));
            if (zoom >= .25f && pointer.Y > box.Top + HeaderHeight) return;
            dragStage = target.Id;
            dragStart = dragPosition = new Point(target.X, target.Y);
        }
        else if (e.Button is MouseButtons.Left or MouseButtons.Middle) panning = true;
        else return;
        mouseStart = e.Location;
        originalOffset = offset;
        Capture = true;
    }

    private void PickSide(FlowStage stage, Port port, Point location)
    {
        while (portMenu.Items.Count > 0)
        {
            var item = portMenu.Items[0];
            portMenu.Items.RemoveAt(0);
            item.Dispose();
        }
        portMenu.Items.Add(new ToolStripLabel(port.Index == InputPort ? "Entrada do bloco" : "Saída do bloco"));
        var labels = new[] { "Em cima", "Embaixo", "À esquerda", "À direita" };
        foreach (var side in Enum.GetValues<PortSide>())
        {
            var item = new ToolStripMenuItem(labels[(int)side]) { Checked = port.Side == side };
            item.Click += (_, _) => PortMoved?.Invoke(stage.Id, port.Index, side);
            portMenu.Items.Add(item);
        }
        portMenu.Show(this, location);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (dragStage is not null)
        {
            var position = new Point(dragStart.X + (int)((e.X - mouseStart.X) / zoom),
                dragStart.Y + (int)((e.Y - mouseStart.Y) / zoom));
            var snap = (ModifierKeys & Keys.Shift) != 0;
            if (snap) position = SnapToGrid(position);
            var limit = snap ? RuleEngine.MaxCoordinate / GridStep * GridStep : RuleEngine.MaxCoordinate;
            dragPosition = new Point(Math.Clamp(position.X, -limit, limit), Math.Clamp(position.Y, -limit, limit));
        }
        else if (panning)
            offset = new PointF(originalOffset.X + e.X - mouseStart.X, originalOffset.Y + e.Y - mouseStart.Y);
        pointer = ToWorld(e.Location);
        if (pending is not null || dragStage is not null || panning) Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        var moved = dragStage;
        var clickedBackground = panning && e.Button == MouseButtons.Left &&
            Math.Abs(e.X - mouseStart.X) <= 4 && Math.Abs(e.Y - mouseStart.Y) <= 4;
        if (panning && !clickedBackground && originalOffset != offset) NotifyViewport();
        if (clickedBackground) offset = originalOffset;
        dragStage = null;
        panning = false;
        Capture = false;
        if (moved is { } id && dragPosition != dragStart) StageMoved?.Invoke(id, dragPosition);
        if (clickedBackground)
        {
            CancelConnection();
            BackgroundClicked?.Invoke();
        }
        Invalidate();
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (Capture) return;
        dragStage = null;
        panning = false;
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (e.Delta == 0) return;
        var world = ToWorld(e.Location);
        zoom = Math.Clamp(zoom * (e.Delta > 0 ? 1.18f : 1 / 1.18f), MinZoom, MaxZoom);
        offset = new PointF(e.X - world.X * zoom, e.Y - world.Y * zoom);
        NotifyViewport();
        Invalidate();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape && pending is not null) { CancelConnection(); return true; }
        if (keyData == (Keys.Control | Keys.C) && CopyRequested is { } copy) { copy(); return true; }
        if (keyData == (Keys.Control | Keys.V) && PasteRequested is { } paste) { paste(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private sealed record Port(int Index, PortSide Side, PointF Point, Guid? Target);
}
