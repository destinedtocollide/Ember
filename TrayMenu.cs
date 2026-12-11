using System.Drawing.Drawing2D;

namespace Ember;

sealed record TrayActions(
    Action Show, Action Reload, Action Settings, Action<bool> SetAutoStart,
    Action CheckUpdates, Action? ApplyUpdate, Action Quit);

/// <summary>Rounded, theme-coloured popup that replaces the plain Windows tray menu.</summary>
sealed class TrayMenu : Form
{
    readonly int W, Pad = Ui.S(8);
    readonly string version;
    readonly string? updateVersion;
    readonly Rectangle headerRect;
    bool autoStart;
    SegmentRow? segment;

    readonly string? unread;

    public TrayMenu(string version, string? updateVersion, bool autoStart, TrayActions a, string? unread = null)
    {
        this.version = version; this.updateVersion = updateVersion; this.autoStart = autoStart; this.unread = unread;
        FormBorderStyle = FormBorderStyle.None; AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false; TopMost = true; StartPosition = FormStartPosition.Manual;
        BackColor = Palette.Surface; DoubleBuffered = true; Font = Ui.Font("Segoe UI", 10f);

        // Wide enough for the longest label (the update row grows with the version number).
        var labels = new List<string> { "Show Ember", "Settings & plugins", "Reload plugins & themes", "Launch with Windows", "Check for updates", "Quit Ember" };
        if (updateVersion != null) labels.Add($"Restart to update to {updateVersion}");
        var widest = labels.Max(l => Ui.TextWidth(l, Font));
        W = Math.Max(Ui.S(272), widest + Ui.S(44) + Ui.S(16) + Pad * 2);
        headerRect = new Rectangle(0, 0, W, Ui.S(64));

        int y = headerRect.Bottom;
        void Add(Control c) { c.SetBounds(Pad, y, W - Pad * 2, c.Height); Controls.Add(c); y += c.Height; }
        void Gap(int h)
        {
            // A thin divider line centred in the gap, so related items read as groups.
            var line = new Panel { BackColor = Palette.Border, Height = 1 };
            line.SetBounds(Pad + Ui.S(8), y + h / 2, W - Pad * 2 - Ui.S(16), 1);
            Controls.Add(line);
            y += h;
        }

        if (updateVersion != null)
            Add(new MenuRow("", $"Restart to update to {updateVersion}", true, () => { Close(); a.ApplyUpdate?.Invoke(); }));
        Add(new MenuRow("", "Show Ember", false, () => { Close(); a.Show(); }));
        Add(new MenuRow("", "Settings & plugins", false, () => { Close(); a.Settings(); }));
        Add(new MenuRow("", "Reload plugins & themes", false, () => { Close(); a.Reload(); }));
        Gap(Ui.S(12));
        segment =new SegmentRow("", "Launch with Windows", new[] { "Manual", "Automatic" }, autoStart ? 1 : 0, i =>
        {
            this.autoStart = i == 1; a.SetAutoStart(i == 1);
        });
        Add(segment);
        Gap(Ui.S(12));
        if (updateVersion == null)
            Add(new MenuRow("", "Check for updates", false, () => { Close(); a.CheckUpdates(); }));
        Add(new MenuRow("", "Quit Ember", false, () => { Close(); a.Quit(); }));
        y += Pad;
        ClientSize = new Size(W, y);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= 0x20000;     // drop shadow
            cp.ExStyle |= 0x80;           // tool window: no Alt-Tab entry
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Dwm.Round(this, Palette.Border);
        // Older Windows without DWM rounding: clip with a region instead.
        if (Environment.OSVersion.Version.Build < 22000)
        {
            using var p = Rounded(new Rectangle(0, 0, W, Height), Ui.S(12));
            Region = new Region(p);
        }
    }

    internal Bitmap Snap()
    {
        StartPosition = FormStartPosition.Manual; Location = new Point(-20000, -20000);
        Show(); Application.DoEvents();
        var bmp = new Bitmap(Width, Height);
        DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
        Hide();
        return bmp;
    }

    public void ShowAt(Point cursor)
    {
        var wa = Screen.FromPoint(cursor).WorkingArea;
        int m = Ui.S(8);
        var x = Math.Clamp(cursor.X - Width + Ui.S(24), wa.Left + m, Math.Max(wa.Left + m, wa.Right - Width - m));
        var y = cursor.Y - Height - Ui.S(10);
        if (y < wa.Top + m) y = Math.Max(wa.Top + m, Math.Min(cursor.Y + Ui.S(10), wa.Bottom - Height - m));
        Location = new Point(x, y);
        Opacity = 0;
        Show();
        Activate();
        NativeFocus.Force(Handle);
        // Quick fade-in (about 100 ms) so the menu doesn't pop.
        var t = new System.Windows.Forms.Timer { Interval = 15 };
        t.Tick += (_, _) => { if (IsDisposed) { t.Dispose(); return; } Opacity = Math.Min(1, Opacity + 0.2); if (Opacity >= 1) { t.Stop(); t.Dispose(); } };
        t.Start();
    }

    // EMBER_DEBUG_UI=menu keeps the menu open so it can be screenshotted (dev only).
    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (!IsDisposed && Environment.GetEnvironmentVariable("EMBER_DEBUG_UI") != "menu") Close();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int ic = Ui.S(32);
        using (var ico = Assets.Load(ic)) g.DrawIcon(ico, new Rectangle(Ui.S(18), Ui.S(14), ic, ic));
        using var title = Ui.Font("Segoe UI Semibold", 12f);
        using var small = Ui.Font("Segoe UI", 9f);
        int tx = Ui.S(58), tw = W - tx - Ui.S(14);
        Ui.Line(g, "Ember", title, Palette.Fg, new Rectangle(tx, Ui.S(10), tw, Ui.S(24)));
        var sub = updateVersion != null ? $"v{version}  ·  update ready"
                : unread != null ? $"{unread}  ·  v{version}"
                : $"v{version}  ·  up to date";
        Ui.Line(g, sub, small, updateVersion != null || unread != null ? Palette.Accent : Palette.Muted,
            new Rectangle(tx, Ui.S(33), tw, Ui.S(18)));
        using var line = new Pen(Palette.Border);
        g.DrawLine(line, Pad, headerRect.Bottom - Ui.S(4), W - Pad, headerRect.Bottom - Ui.S(4));
    }

    internal static GraphicsPath Rounded(Rectangle r, int radius)
    {
        var p = new GraphicsPath(); int d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure(); return p;
    }
}

sealed class MenuRow : Control
{
    readonly string glyph, label; readonly bool accent; readonly Action click;
    bool hover;

    public MenuRow(string glyph, string label, bool accent, Action click)
    {
        this.glyph = glyph; this.label = label; this.accent = accent; this.click = click;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
                 | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent; Height = Ui.S(36); Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnClick(EventArgs e) { base.OnClick(e); click(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        var r = new Rectangle(0, 1, Width - 1, Height - 3);
        if (accent || hover)
        {
            using var path = TrayMenu.Rounded(r, Ui.S(8));
            using var b = new SolidBrush(accent ? (hover ? Color.FromArgb(235, 96, 52) : Palette.Accent) : Palette.Hover);
            g.FillPath(b, path);
        }
        var fg = accent ? Color.White : Palette.Fg;
        using var gf = Ui.Font("Segoe MDL2 Assets", 12f);
        using var tf = Ui.Font("Segoe UI", 10f);
        using var brush = new SolidBrush(fg);
        var sf = new StringFormat { LineAlignment = StringAlignment.Center };
        g.DrawString(glyph, gf, brush, new RectangleF(Ui.S(12), 0, Ui.S(26), Height), sf);
        Ui.Line(g, label, tf, fg, new Rectangle(Ui.S(44), 0, Width - Ui.S(44) - Ui.S(10), Height));
    }
}

/// <summary>Label with a two-option pill switch, e.g. Manual | Automatic.</summary>
sealed class SegmentRow : Control
{
    readonly string glyph, label; readonly string[] options; readonly Action<int> changed;
    int selected; int hoverIdx = -1;

    public SegmentRow(string glyph, string label, string[] options, int selected, Action<int> changed)
    {
        this.glyph = glyph; this.label = label; this.options = options; this.selected = selected; this.changed = changed;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
                 | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent; Height = Ui.S(76); Cursor = Cursors.Hand;
    }

    Rectangle Pill(int i)
    {
        int w = (Width - Ui.S(24) - 4) / options.Length;
        return new Rectangle(Ui.S(12) + 2 + i * w, Ui.S(38), w, Ui.S(28));
    }

    int HitTest(Point p) { for (int i = 0; i < options.Length; i++) if (Pill(i).Contains(p)) return i; return -1; }
    protected override void OnMouseMove(MouseEventArgs e) { var h = HitTest(e.Location); if (h != hoverIdx) { hoverIdx = h; Invalidate(); } base.OnMouseMove(e); }
    protected override void OnMouseLeave(EventArgs e) { hoverIdx = -1; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        var h = HitTest(e.Location);
        if (h >= 0 && h != selected) { selected = h; Invalidate(); changed(h); }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        using var gf = Ui.Font("Segoe MDL2 Assets", 12f);
        using var tf = Ui.Font("Segoe UI", 10f);
        using var sm = Ui.Font("Segoe UI", 9.5f);
        using var fg = new SolidBrush(Palette.Fg);
        var sf = new StringFormat { LineAlignment = StringAlignment.Center };
        int rowH = Ui.S(34);
        g.DrawString(glyph, gf, fg, new RectangleF(Ui.S(12), 0, Ui.S(26), rowH), sf);
        Ui.Line(g, label, tf, Palette.Fg, new Rectangle(Ui.S(44), 0, Width - Ui.S(44) - Ui.S(10), rowH));

        var track = new Rectangle(Ui.S(12), Ui.S(38), Width - Ui.S(24), Ui.S(28));
        using (var tp = TrayMenu.Rounded(track, Ui.S(10))) using (var tb = new SolidBrush(Palette.Bg)) g.FillPath(tb, tp);
        for (int i = 0; i < options.Length; i++)
        {
            var r = Pill(i); r.Inflate(-1, -1);
            if (i == selected)
            {
                using var p = TrayMenu.Rounded(r, Ui.S(9)); using var b = new SolidBrush(Palette.Accent); g.FillPath(b, p);
            }
            else if (i == hoverIdx)
            {
                using var p = TrayMenu.Rounded(r, Ui.S(9)); using var b = new SolidBrush(Palette.Hover); g.FillPath(b, p);
            }
            TextRenderer.DrawText(g, options[i], sm, r, i == selected ? Color.White : Palette.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        }
    }
}

static class NativeFocus
{
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    /// <summary>A popup opened from the tray only gets Deactivate events if it truly owns the foreground.</summary>
    public static void Force(IntPtr h) => SetForegroundWindow(h);
}
