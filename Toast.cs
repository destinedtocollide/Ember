using System.Drawing.Drawing2D;
using System.Text.RegularExpressions;

namespace Ember;

/// <summary>
/// Notification card modelled on Discord's own desktop notifications: dark rounded card in the
/// bottom-right corner with the sender's avatar, a bold title and the message text.
/// Replaces the plain Windows tray balloon. Sizes itself to the text it has to show.
/// </summary>
sealed class Toast : Form
{
    const int Seconds = 7, MaxBodyLines = 3;
    static Toast? current;
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(4) };

    readonly string title, body, context, rawTitle;
    readonly int count;
    readonly Action? onClick;
    readonly Font tagFont = Ui.Font("Segoe UI", 8f), titleFont = Ui.Font("Segoe UI Semibold", 10.5f), bodyFont = Ui.Font("Segoe UI", 9.5f);
    readonly System.Windows.Forms.Timer life = new() { Interval = Seconds * 1000 };
    readonly System.Windows.Forms.Timer fade = new() { Interval = 15 };
    readonly Rectangle avatarR, tagR, titleR, bodyR, closeR;
    readonly int gap = Ui.S(14);
    Image? avatar;
    bool hover, overClose, closing;

    /// <summary>Shows a notification, replacing any that is still on screen.</summary>
    public static void Show(string title, string body, string? iconUri, Action? onClick)
    {
        // Several messages from the same place in a row update one card ("3 new messages")
        // instead of flashing a new card for each.
        var prev = current is { closing: false, IsDisposed: false } p && p.rawTitle == Tidy(title) ? p : null;
        int count = prev == null ? 1 : prev.count + 1;
        current?.Dismiss(immediately: true);
        var t = new Toast(title, body, onClick, count);
        if (prev != null) t.Opacity = 1;
        current = t;
        t.FormClosed += (_, _) => { if (ReferenceEquals(current, t)) current = null; };
        t.Display();
        if (!string.IsNullOrEmpty(iconUri)) _ = t.LoadAvatarAsync(iconUri);
    }

    /// <summary>Developer-only: renders a toast to a bitmap without showing it.</summary>
    internal static Bitmap Preview(string title, string body, int count = 1)
    {
        using var t = new Toast(title, body, null, count);
        t.CreateControl();
        var bmp = new Bitmap(t.Width, t.Height);
        t.DrawToBitmap(bmp, new Rectangle(0, 0, t.Width, t.Height));
        return bmp;
    }

    /// <summary>Collapses newlines/tabs/runs of spaces so a multi-line message reads as one wrapped paragraph.</summary>
    static string Tidy(string? s) => string.IsNullOrWhiteSpace(s) ? "" : Regex.Replace(s, @"\s+", " ").Trim();

    Toast(string title, string body, Action? onClick, int count = 1)
    {
        rawTitle = Tidy(title);
        // Discord titles look like "Sender (#channel, Server)": show the sender big, the place small.
        var full = rawTitle.Length > 0 ? rawTitle : "Discord";
        var m = Regex.Match(full, @"^(?<who>.+?)\s*\((?<where>[^()]+)\)$");
        this.title = m.Success ? m.Groups["who"].Value : full;
        context = m.Success ? m.Groups["where"].Value.Replace(", ", " · ") : "";
        this.count = count;
        this.onClick = onClick;
        if (!m.Success && full.Length == 0) this.title = "Discord";
        int textWidth = Ui.S(364) - (Ui.S(16) + Ui.S(48) + Ui.S(12)) - Ui.S(34);
        this.body = FitLines(Tidy(body), bodyFont, textWidth, MaxBodyLines);
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false; TopMost = true; StartPosition = FormStartPosition.Manual;
        BackColor = Palette.Surface; DoubleBuffered = true; AutoScaleMode = AutoScaleMode.None;
        Cursor = Cursors.Hand; Opacity = 0;

        // ---- layout, measured from the actual text ----
        int pad = Ui.S(16), av = Ui.S(48), textX = pad + av + Ui.S(12), rightPad = Ui.S(34);
        int width = Ui.S(364), textW = width - textX - rightPad;
        int tagH = tagFont.Height, titleH = titleFont.Height, lineH = bodyFont.Height;
        int bodyH = 0;
        if (this.body.Length > 0)
        {
            var natural = TextRenderer.MeasureText(this.body, bodyFont, new Size(textW, 0), BodyFlags).Height;
            bodyH = Math.Min(natural, lineH * MaxBodyLines);
        }
        int textBlock = tagH + titleH + (bodyH > 0 ? Ui.S(2) + bodyH : 0);
        int height = Math.Max(av, textBlock) + pad * 2;
        int top = pad + (height - pad * 2 - textBlock) / 2;
        avatarR = new Rectangle(pad, pad, av, av);
        tagR = new Rectangle(textX, top, textW, tagH);
        titleR = new Rectangle(textX, top + tagH, textW, titleH);
        bodyR = new Rectangle(textX, titleR.Bottom + Ui.S(2), textW + Ui.S(12), bodyH);
        closeR = new Rectangle(width - Ui.S(30), Ui.S(8), Ui.S(20), Ui.S(20));
        ClientSize = new Size(width, height);

        life.Tick += (_, _) => Dismiss(false);
        fade.Tick += (_, _) =>
        {
            if (closing) { Opacity -= 0.12; if (Opacity <= 0.02) { fade.Stop(); Close(); } }
            else if (Opacity < 1) Opacity = Math.Min(1, Opacity + 0.12);
            else fade.Stop();
        };
    }

    /// <summary>
    /// Wraps text into at most <paramref name="maxLines"/> lines; if it doesn't fit, cuts it and ends with "…".
    /// (GDI only puts an ellipsis on a single-line string, so multi-line truncation is done here.)
    /// </summary>
    static string FitLines(string text, Font f, int width, int maxLines)
    {
        if (text.Length == 0) return text;
        var flags = BodyFlags & ~TextFormatFlags.EndEllipsis;
        int maxH = TextRenderer.MeasureText("Ag", f, new Size(width, 0), flags).Height * maxLines;
        bool Fits(string s) => TextRenderer.MeasureText(s, f, new Size(width, 0), flags).Height <= maxH;
        if (Fits(text)) return text;
        int lo = 0, hi = text.Length;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (Fits(text[..mid].TrimEnd() + "…")) lo = mid; else hi = mid - 1;
        }
        if (lo > 0 && char.IsHighSurrogate(text[lo - 1])) lo--;       // don't split an emoji in half
        return text[..lo].TrimEnd() + "…";
    }

    static readonly TextFormatFlags BodyFlags =
        TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis |
        TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

    protected override bool ShowWithoutActivation => true;   // never steal focus from a game or typing

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= 0x20000;                 // drop shadow
            cp.ExStyle |= 0x80 | 0x08000000;          // tool window + no-activate
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Dwm.Round(this, Palette.Border);
        if (Environment.OSVersion.Version.Build < 22000)
        {
            using var p = TrayMenu.Rounded(new Rectangle(0, 0, Width, Height), Ui.S(12));
            Region = new Region(p);
        }
    }

    void Display()
    {
        var wa = (Screen.PrimaryScreen ?? Screen.AllScreens[0]).WorkingArea;
        Location = new Point(wa.Right - Width - gap, wa.Bottom - Height - gap);
        Show();
        fade.Start();
        if (Environment.GetEnvironmentVariable("EMBER_DEBUG_UI") != "toast") life.Start();   // dev: stay up for screenshots
    }

    void Dismiss(bool immediately)
    {
        if (closing || IsDisposed) return;
        closing = true; life.Stop();
        if (immediately) { Close(); return; }
        fade.Start();
    }

    async Task LoadAvatarAsync(string uri)
    {
        try
        {
            // Only Discord's own image hosts, small files only.
            if (!Uri.TryCreate(uri, UriKind.Absolute, out var u) || u.Scheme != "https") return;
            var h = u.Host;
            if (!(h == "cdn.discordapp.com" || h == "media.discordapp.net" || h.EndsWith(".discord.com") || h == "discord.com")) return;
            var bytes = await Http.GetByteArrayAsync(u);
            if (bytes.Length > 1_500_000 || IsDisposed) return;
            using var ms = new MemoryStream(bytes);
            using var raw = Image.FromStream(ms);
            var bmp = new Bitmap(128, 128);
            using (var g = Graphics.FromImage(bmp))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(raw, 0, 0, 128, 128);
            }
            if (IsDisposed) { bmp.Dispose(); return; }
            avatar = bmp;
            Invalidate();
        }
        catch { /* keep the Ember icon */ }
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; life.Stop(); Invalidate(); }
    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e); hover = false; overClose = false;
        if (!closing) { life.Stop(); life.Start(); }
        Invalidate();
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var o = closeR.Contains(e.Location);
        if (o != overClose) { overClose = o; Invalidate(); }
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left || closeR.Contains(e.Location)) { Dismiss(false); return; }
        var cb = onClick;
        Dismiss(true);
        cb?.Invoke();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (hover) { using var b = new SolidBrush(Palette.Hover); g.FillRectangle(b, ClientRectangle); }

        // Avatar: circle, falling back to the Ember flame.
        using (var clip = new GraphicsPath())
        {
            clip.AddEllipse(avatarR);
            var old = g.Clip; g.SetClip(clip);
            if (avatar != null) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(avatar, avatarR); }
            else
            {
                using var bg = new SolidBrush(Palette.Bg); g.FillRectangle(bg, avatarR);
                var s = Ui.S(32);
                using var ico = Assets.Load(s);
                g.DrawIcon(ico, new Rectangle(avatarR.X + (avatarR.Width - s) / 2, avatarR.Y + (avatarR.Height - s) / 2, s, s));
            }
            g.Clip = old;
        }

        // The count comes first so a long server name is what gets cut off, never the count.
        var tag = context.Length > 0 ? context : "EMBER";
        if (count > 1) tag = $"{count} new messages" + (context.Length > 0 ? "  ·  " + context : "");
        Ui.Line(g, tag, tagFont, count > 1 ? Palette.Accent : Palette.Muted, tagR);
        Ui.Line(g, title, titleFont, Palette.Fg, titleR);
        if (bodyR.Height > 0) TextRenderer.DrawText(g, body, bodyFont, bodyR, Palette.Muted, BodyFlags);

        if (hover)
        {
            if (overClose) { using var b = new SolidBrush(Palette.Border); g.FillEllipse(b, closeR); }
            using var pen = new Pen(Palette.Fg, 1.6f);
            var m = closeR.Width * 3 / 10;
            g.DrawLine(pen, closeR.X + m, closeR.Y + m, closeR.Right - m, closeR.Bottom - m);
            g.DrawLine(pen, closeR.Right - m, closeR.Y + m, closeR.X + m, closeR.Bottom - m);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { life.Dispose(); fade.Dispose(); avatar?.Dispose(); tagFont.Dispose(); titleFont.Dispose(); bodyFont.Dispose(); }
        base.Dispose(disposing);
    }
}
