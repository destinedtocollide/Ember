using System.Drawing.Drawing2D;

namespace Ember;

/// <summary>Small on/off switch (like Discord's own toggles).</summary>
sealed class ToggleSwitch : Control
{
    bool on;
    public event Action? CheckedChanged;

    public ToggleSwitch()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.SupportsTransparentBackColor, true);
        TabStop = true; Cursor = Cursors.Hand; BackColor = Color.Transparent;
        Size = new Size(Ui.S(42), Ui.S(24));
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Checked
    {
        get => on;
        set { if (on == value) return; on = value; Invalidate(); CheckedChanged?.Invoke(); }
    }

    protected override void OnClick(EventArgs e) { base.OnClick(e); Checked = !Checked; }
    protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode == Keys.Space) { Checked = !Checked; e.Handled = true; } }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new Rectangle(1, 1, Width - 3, Height - 3);
        using (var p = TrayMenu.Rounded(r, r.Height / 2))
        using (var b = new SolidBrush(on ? Palette.Accent : Palette.Border)) g.FillPath(b, p);
        int d = r.Height - Ui.S(6);
        int x = on ? r.Right - d - Ui.S(3) : r.X + Ui.S(3);
        using (var k = new SolidBrush(Color.White)) g.FillEllipse(k, x, r.Y + Ui.S(3), d, d);
        if (Focused) { using var pen = new Pen(Palette.Fg, 1) { DashStyle = DashStyle.Dot }; g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1); }
    }
}

/// <summary>Pill-shaped "pick one" control, e.g. Manual | Automatic.</summary>
sealed class Segmented : Control
{
    readonly string[] options;
    int selected, hover = -1;
    public event Action? Changed;

    public Segmented(params string[] options)
    {
        this.options = options;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        Font = Ui.Font("Segoe UI", 9.5f); Cursor = Cursors.Hand; BackColor = Color.Transparent;
        int each = options.Max(o => Ui.TextWidth(o, Font)) + Ui.S(28);
        Size = new Size(each * options.Length + 6, Ui.S(32));
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int Selected
    {
        get => selected;
        set { if (selected == value) return; selected = value; Invalidate(); Changed?.Invoke(); }
    }

    Rectangle Seg(int i) { int w = (Width - 6) / options.Length; return new Rectangle(3 + i * w, 3, w, Height - 6); }
    int Hit(Point p) { for (int i = 0; i < options.Length; i++) if (Seg(i).Contains(p)) return i; return -1; }
    protected override void OnMouseMove(MouseEventArgs e) { var h = Hit(e.Location); if (h != hover) { hover = h; Invalidate(); } base.OnMouseMove(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = -1; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseClick(MouseEventArgs e) { base.OnMouseClick(e); var h = Hit(e.Location); if (h >= 0) Selected = h; }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var p = TrayMenu.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), Height / 2))
        using (var b = new SolidBrush(Palette.Surface)) { g.FillPath(b, p); using var pen = new Pen(Palette.Border); g.DrawPath(pen, p); }
        for (int i = 0; i < options.Length; i++)
        {
            var r = Seg(i);
            if (i == selected) { using var p = TrayMenu.Rounded(r, r.Height / 2); using var b = new SolidBrush(Palette.Accent); g.FillPath(b, p); }
            else if (i == hover) { using var p = TrayMenu.Rounded(r, r.Height / 2); using var b = new SolidBrush(Palette.Hover); g.FillPath(b, p); }
            TextRenderer.DrawText(g, options[i], Font, r, i == selected ? Color.White : Palette.Fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }
    }
}

/// <summary>Flat button drawn in the theme colours; the "primary" one is orange.</summary>
sealed class FlatButton : Control
{
    bool hover, down;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Primary { get; set; }
    public FlatButton(string text, bool primary = false)
    {
        Text = text; Primary = primary;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.SupportsTransparentBackColor, true);
        Font = Ui.Font("Segoe UI", 9.5f); Cursor = Cursors.Hand; BackColor = Color.Transparent; TabStop = true;
        Size = new Size(Math.Max(Ui.S(88), Ui.TextWidth(text, Font) + Ui.S(32)), Ui.S(34));
    }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); }
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnClick(EventArgs e) { if (Enabled) base.OnClick(e); }
    protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (Enabled && (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)) { OnClick(EventArgs.Empty); e.Handled = true; } }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        Color fill, fg, line = Palette.Border;
        if (!Enabled) { fill = Palette.Surface; fg = Palette.Muted; }
        else if (Primary) { fill = down ? Color.FromArgb(214, 82, 40) : hover ? Color.FromArgb(235, 96, 52) : Palette.Accent; fg = Color.White; line = fill; }
        else { fill = down ? Palette.Border : hover ? Palette.Hover : Palette.Surface; fg = Palette.Fg; }
        using (var p = TrayMenu.Rounded(r, Ui.S(8))) { using var b = new SolidBrush(fill); g.FillPath(b, p); using var pen = new Pen(line); g.DrawPath(pen, p); }
        TextRenderer.DrawText(g, Text, Font, r, fg,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        if (Focused) { using var pen = new Pen(Palette.Fg, 1) { DashStyle = DashStyle.Dot }; g.DrawRectangle(pen, 2, 2, Width - 5, Height - 5); }
    }
}

/// <summary>Sidebar entry.</summary>
sealed class NavItem : Control
{
    bool hover;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Selected { get; set; }
    public NavItem(string text)
    {
        Text = text;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        Font = Ui.Font("Segoe UI", 10f); Cursor = Cursors.Hand; Height = Ui.S(40); TabStop = true;
    }
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode is Keys.Space or Keys.Enter) { OnClick(EventArgs.Empty); e.Handled = true; } }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Palette.Surface);
        var r = new Rectangle(Ui.S(10), Ui.S(2), Width - Ui.S(20), Height - Ui.S(4));
        if (Selected || hover)
        {
            using var p = TrayMenu.Rounded(r, Ui.S(8));
            using var b = new SolidBrush(Selected ? Palette.Hover : Color.FromArgb(60, Palette.Hover));
            g.FillPath(b, p);
        }
        if (Selected) { using var b = new SolidBrush(Palette.Accent); g.FillRectangle(b, r.X + Ui.S(2), r.Y + r.Height / 4, Ui.S(3), r.Height / 2); }
        Ui.Line(g, Text, Font, Selected ? Palette.Fg : Palette.Muted, new Rectangle(r.X + Ui.S(16), r.Y, r.Width - Ui.S(20), r.Height));
        if (Focused) { using var pen = new Pen(Palette.Muted, 1) { DashStyle = DashStyle.Dot }; g.DrawRectangle(pen, r); }
    }
}

/// <summary>A scrolling list where each entry has its own on/off switch (plugins, themes).</summary>
sealed class ToggleList : Panel
{
    readonly FlowLayoutPanel flow = new()
    {
        Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(Ui.S(4))
    };
    readonly Label empty = new() { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Tag = "muted" };
    readonly List<(string Name, ToggleSwitch Sw)> items = new();
    public event Action? Changed;

    public ToggleList(string emptyText)
    {
        empty.Text = emptyText;
        Padding = new Padding(1);
        Ui.DarkScroll(flow);
        Controls.Add(flow); Controls.Add(empty);
        flow.SizeChanged += (_, _) => LayoutRows();
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Palette.Border);       // 1px border around the list
    }

    public void Recolor() { BackColor = Palette.Border; flow.BackColor = Palette.Surface; empty.BackColor = Palette.Surface; empty.ForeColor = Palette.Muted; foreach (Control r in flow.Controls) r.Invalidate(); }

    public void Add(string name, bool on)
    {
        var sw = new ToggleSwitch { Checked = on };
        sw.CheckedChanged += () => Changed?.Invoke();
        var row = new RowPanel(name, sw);
        items.Add((name, sw));
        flow.Controls.Add(row);
        empty.Visible = false; flow.Visible = true;
        LayoutRows();
    }

    public bool Contains(string name) => items.Any(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase));
    public List<string> OffNames() => items.Where(i => !i.Sw.Checked).Select(i => i.Name).ToList();

    public void Done() { if (items.Count == 0) { flow.Visible = false; empty.Visible = true; } }

    void LayoutRows()
    {
        int w = flow.ClientSize.Width - flow.Padding.Horizontal;
        foreach (Control r in flow.Controls) { r.Width = Math.Max(50, w); r.Margin = new Padding(0); }
    }

    sealed class RowPanel : Control
    {
        readonly string name; readonly ToggleSwitch sw; bool hover;
        public RowPanel(string name, ToggleSwitch sw)
        {
            this.name = name; this.sw = sw;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Height = Ui.S(40); Font = Ui.Font("Segoe UI", 10f);
            Controls.Add(sw);
            sw.MouseEnter += (_, _) => { hover = true; Invalidate(); };
            sw.MouseLeave += (_, _) => { hover = false; Invalidate(); };
        }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnClick(EventArgs e) { base.OnClick(e); sw.Checked = !sw.Checked; }
        protected override void OnLayout(LayoutEventArgs e) { base.OnLayout(e); sw.Location = new Point(Width - sw.Width - Ui.S(10), (Height - sw.Height) / 2); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(Palette.Surface);
            if (hover) { g.SmoothingMode = SmoothingMode.AntiAlias; using var p = TrayMenu.Rounded(new Rectangle(0, 1, Width - 1, Height - 2), Ui.S(6)); using var b = new SolidBrush(Palette.Hover); g.FillPath(b, p); }
            Ui.Line(g, name, Font, sw.Checked ? Palette.Fg : Palette.Muted, new Rectangle(Ui.S(12), 0, Width - sw.Width - Ui.S(36), Height));
        }
    }
}
