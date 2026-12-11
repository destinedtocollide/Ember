using System.Drawing.Drawing2D;

namespace Ember;

/// <summary>
/// Ember's own slim title bar: flame + name on the left, minimize / maximize / close on the right,
/// painted in the Discord theme colour. Dragging, double-click-to-maximize, resize edges and the
/// right-click window menu are left to Windows (the main form answers hit-tests with HTCAPTION),
/// so snapping and multi-monitor behaviour stay native.
/// </summary>
sealed class TitleBar : Control
{
    const int WmNcHitTest = 0x84, HtClient = 1, HtTransparent = -1;
    readonly Form? form;
    readonly Font nameFont = Ui.Font("Segoe UI Semibold", 9f), noteFont = Ui.Font("Segoe UI", 9f);
    string note = "";
    int hot = -1, down = -1;       // 0 minimize, 1 maximize/restore, 2 close

    public TitleBar(Form? form)
    {
        this.form = form;
        Dock = DockStyle.Top;
        Height = Ui.S(32);
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        TabStop = false;
        Palette.Changed += OnPalette;
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Note { get => note; set { if (value == note) return; note = value; Invalidate(); } }

    int ButtonW => Ui.S(46);
    Rectangle ButtonRect(int i) => new(Width - ButtonW * (3 - i), 0, ButtonW, Height);
    int ButtonAt(Point p) { for (int i = 0; i < 3; i++) if (ButtonRect(i).Contains(p)) return i; return -1; }

    void OnPalette() { if (!IsDisposed && IsHandleCreated) BeginInvoke(Invalidate); }

    /// <summary>Only the three buttons take the mouse; everywhere else hands the click to the window frame.</summary>
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmNcHitTest)
        {
            long lp = m.LParam.ToInt64();
            var pt = PointToClient(new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF)));
            m.Result = (IntPtr)(ButtonAt(pt) >= 0 ? HtClient : HtTransparent);
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var b = ButtonAt(e.Location);
        if (b != hot) { hot = b; Invalidate(); }
    }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hot = -1; down = -1; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left) { down = ButtonAt(e.Location); Invalidate(); }
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        var b = ButtonAt(e.Location);
        var pressed = down; down = -1; Invalidate();
        if (e.Button != MouseButtons.Left || b < 0 || b != pressed || form == null) return;
        switch (b)
        {
            case 0: form.WindowState = FormWindowState.Minimized; break;
            case 1: form.WindowState = form.WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; break;
            case 2: form.Close(); break;       // the main form turns this into "hide to tray"
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Palette.Bg);

        // flame + name + unread note
        int ic = Ui.S(16), x = Ui.S(12);
        using (var ico = Assets.Load(ic))
            g.DrawIcon(ico, new Rectangle(x, (Height - ic) / 2, ic, ic));
        x += ic + Ui.S(8);
        int nameW = Ui.TextWidth("Ember", nameFont);
        Ui.Line(g, "Ember", nameFont, Palette.Fg, new Rectangle(x, 0, nameW + Ui.S(4), Height));
        if (note.Length > 0)
        {
            x += nameW + Ui.S(10);
            int avail = Math.Max(0, ButtonRect(0).Left - x - Ui.S(8));
            if (avail > Ui.S(30)) Ui.Line(g, "·  " + note, noteFont, Palette.Muted, new Rectangle(x, 0, avail, Height));
        }

        // buttons
        g.SmoothingMode = SmoothingMode.None;
        bool max = form?.WindowState == FormWindowState.Maximized;
        for (int i = 0; i < 3; i++)
        {
            var r = ButtonRect(i);
            bool isHot = hot == i, isDown = down == i && isHot;
            Color fg = Palette.Fg;
            if (isHot)
            {
                Color bg = i == 2 ? Color.FromArgb(isDown ? 190 : 218, 55, 60) : (isDown ? Palette.Border : Palette.Hover);
                using var b = new SolidBrush(bg); g.FillRectangle(b, r);
                if (i == 2) fg = Color.White;
            }
            DrawGlyph(g, i, r, fg, max);
        }
    }

    void DrawGlyph(Graphics g, int i, Rectangle r, Color fg, bool max)
    {
        int s = Math.Max(10, Ui.S(10));
        int cx = r.X + r.Width / 2 - s / 2, cy = r.Y + r.Height / 2 - s / 2;
        using var pen = new Pen(fg, Math.Max(1f, Ui.K));
        pen.Alignment = PenAlignment.Inset;
        switch (i)
        {
            case 0: g.DrawLine(pen, cx, cy + s / 2, cx + s, cy + s / 2); break;
            case 1:
                if (!max) g.DrawRectangle(pen, cx, cy, s - 1, s - 1);
                else
                {
                    int d = Math.Max(2, s / 5);
                    g.DrawRectangle(pen, cx, cy + d, s - d - 1, s - d - 1);
                    g.DrawLine(pen, cx + d, cy + d - 1 - 0, cx + d, cy);
                    g.DrawLine(pen, cx + d, cy, cx + s - 1, cy);
                    g.DrawLine(pen, cx + s - 1, cy, cx + s - 1, cy + s - d - 1);
                    g.DrawLine(pen, cx + s - d - 1, cy + s - d - 1, cx + s - 1, cy + s - d - 1);
                }
                break;
            default:
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.DrawLine(pen, cx, cy, cx + s, cy + s);
                g.DrawLine(pen, cx + s, cy, cx, cy + s);
                g.SmoothingMode = SmoothingMode.None;
                break;
        }
    }

    /// <summary>Developer-only: runs the same action as clicking a button (0 minimize, 1 maximize/restore, 2 close).</summary>
    internal void Press(int button) { down = button; hot = button; OnMouseUp(new MouseEventArgs(MouseButtons.Left, 1, ButtonRect(button).X + 5, 5, 0)); }

    /// <summary>Developer-only: what the bar answers to a hit-test at a point in its own coordinates.</summary>
    internal int HitTest(Point clientPt)
    {
        var s = PointToScreen(clientPt);
        return (int)SendMessage(Handle, WmNcHitTest, IntPtr.Zero, (IntPtr)((s.Y << 16) | (s.X & 0xFFFF)));
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int m, IntPtr w, IntPtr l);
    internal Rectangle DevButtonRect(int i) => ButtonRect(i);

    /// <summary>Developer-only: renders the bar at a given width (hot = hovered button index, or -1).</summary>
    internal static Bitmap Preview(int width, string note, int hot, bool maximized = false)
    {
        using var f = new Form();
        var bar = new TitleBar(maximized ? f : null) { Dock = DockStyle.None };
        bar.Size = new Size(width, Ui.S(32)); bar.hot = hot; bar.note = note;
        bar.CreateControl();
        var bmp = new Bitmap(bar.Width, bar.Height);
        bar.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
        bar.Dispose();
        return bmp;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { Palette.Changed -= OnPalette; nameFont.Dispose(); noteFont.Dispose(); }
        base.Dispose(disposing);
    }
}
