using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Ember;

static class Paths
{
    public static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ember");
    public static readonly string Plugins = Path.Combine(Root, "plugins");
    public static readonly string Themes = Path.Combine(Root, "themes");
    public static readonly string Data = Path.Combine(Root, "webview-data");
    public static readonly string State = Path.Combine(Root, "window.json");
    public static readonly string Block = Path.Combine(Root, "blocklist.txt");
    public static readonly string SettingsFile = Path.Combine(Root, "settings.json");
    public static readonly string Detectable = Path.Combine(Root, "detectable.json");
}

/// <summary>User preferences, stored as %APPDATA%\Ember\settings.json.</summary>
sealed class Settings
{
    public bool StartWithWindows { get; set; }
    public bool GameActivity { get; set; } = true;
    public bool ShowToasts { get; set; } = true;
    /// <summary>true = keep the standard Windows title bar instead of Ember's slim one (read at start-up).</summary>
    public bool NativeTitleBar { get; set; } = false;
    public string PushToTalkKey { get; set; } = "";
    /// <summary>"" = follow the Discord theme automatically; otherwise "#rrggbb".</summary>
    public string TitleBarColor { get; set; } = "";
    public List<string> DisabledPlugins { get; set; } = new();
    public List<string> DisabledThemes { get; set; } = new();

    public static Settings Current { get; } = Load();

    static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(Paths.SettingsFile)) ?? new(); }
        catch { return new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Paths.Root);
            File.WriteAllText(Paths.SettingsFile,
                JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* settings are best effort */ }
    }

    public static bool TryParseColor(string s, out Color c)
    {
        c = default;
        s = s.Trim().TrimStart('#');
        if (s.Length != 6 || !int.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out var v)) return false;
        c = Color.FromArgb((v >> 16) & 255, (v >> 8) & 255, v & 255);
        return true;
    }
}

/// <summary>Colours Ember's own windows use. Follows whatever Discord theme is on screen.</summary>
static class Palette
{
    public static Color Bg = Color.FromArgb(30, 31, 34);
    public static Color Surface = Color.FromArgb(43, 45, 49);
    public static Color Hover = Color.FromArgb(56, 58, 64);
    public static Color Fg = Color.FromArgb(242, 243, 245);
    public static Color Muted = Color.FromArgb(160, 166, 174);
    public static Color Border = Color.FromArgb(70, 72, 78);
    public static readonly Color Accent = Color.FromArgb(255, 112, 67);
    public static bool Dark = true;
    public static event Action? Changed;

    public static void SetBackground(Color c)
    {
        Bg = c;
        Dark = Luminance(c) < 0.5;
        Surface = Shift(c, Dark ? 0.06 : -0.04);
        Hover = Shift(c, Dark ? 0.13 : -0.09);
        Border = Shift(c, Dark ? 0.22 : -0.17);
        Fg = Dark ? Color.FromArgb(242, 243, 245) : Color.FromArgb(24, 25, 28);
        Muted = Dark ? Color.FromArgb(160, 166, 174) : Color.FromArgb(94, 99, 106);
        Changed?.Invoke();
    }

    public static double Luminance(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;

    /// <summary>amt &gt; 0 lightens toward white, amt &lt; 0 darkens toward black.</summary>
    static Color Shift(Color c, double amt)
    {
        int F(int v) => (int)Math.Clamp(amt > 0 ? v + (255 - v) * amt : v * (1 + amt), 0, 255);
        return Color.FromArgb(F(c.R), F(c.G), F(c.B));
    }
}

/// <summary>Windows 11 title bar / border colouring and rounded corners (silently ignored on older builds).</summary>
static class Dwm
{
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int val, int size);

    const int DarkMode = 20, Corner = 33, Border = 34, Caption = 35, Text = 36;
    static int Rgb(Color c) => c.R | (c.G << 8) | (c.B << 16);
    static void Set(IntPtr h, int attr, int v) => DwmSetWindowAttribute(h, attr, ref v, 4);

    public static void Tint(Form f, Color bg)
    {
        if (!f.IsHandleCreated) return;
        var dark = Palette.Luminance(bg) < 0.5;
        Set(f.Handle, DarkMode, dark ? 1 : 0);
        Set(f.Handle, Caption, Rgb(bg));
        Set(f.Handle, Border, Rgb(bg));
        Set(f.Handle, Text, Rgb(dark ? Color.FromArgb(242, 243, 245) : Color.FromArgb(24, 25, 28)));
    }

    public static void Round(Form f, Color border)
    {
        if (!f.IsHandleCreated) return;
        Set(f.Handle, Corner, 2);
        Set(f.Handle, Border, Rgb(border));
    }

    public static Color? ReadCaption(IntPtr h)
    {
        if (DwmGetWindowAttribute(h, Caption, out var v, 4) != 0) return null;
        return Color.FromArgb(v & 255, (v >> 8) & 255, (v >> 16) & 255);
    }
}

static class Assets
{
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

    public static Icon Load(int size)
    {
        using var s = typeof(Assets).Assembly.GetManifestResourceStream("ember.ico");
        return s == null ? SystemIcons.Application : new Icon(s, new Size(size, size));
    }

    /// <summary>The Ember icon with a red unread counter in the corner (n = 0 and dot = true draws a plain dot).</summary>
    public static Icon Badged(int size, int n, bool dot)
    {
        const int S = 4;                                 // draw at 4x, then shrink: crisp edges at 16-24 px
        using var baseIcon = Load(Math.Min(256, size * S));
        using var big = new Bitmap(size * S, size * S);
        using (var g = Graphics.FromImage(big))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
            g.DrawIcon(baseIcon, new Rectangle(0, 0, size * S, size * S));
            var d = size * S * (n > 0 && !dot ? 0.62f : 0.46f);
            var o = d * 0.10f;                           // dark outline so red doesn't melt into the orange flame
            using (var dark = new SolidBrush(Color.FromArgb(24, 25, 28)))
                g.FillEllipse(dark, size * S - d - o, size * S - d - o, d + o * 2, d + o * 2);
            DrawBadge(g, new RectangleF(size * S - d, size * S - d, d, d), n, dot);
        }
        return FromBitmap(Shrink(big, size));
    }

    /// <summary>Badge alone, for the taskbar overlay (Windows scales it onto the taskbar button).</summary>
    public static Icon Overlay(int size, int n, bool dot)
    {
        const int S = 4;
        using var big = new Bitmap(size * S, size * S);
        using (var g = Graphics.FromImage(big))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
            var inset = dot || n <= 0 ? size * S * 0.18f : size * S * 0.02f;     // plain dot is smaller, like Discord's
            DrawBadge(g, new RectangleF(inset, inset, size * S - inset * 2, size * S - inset * 2), n, dot);
        }
        return FromBitmap(Shrink(big, size));
    }

    static Bitmap Shrink(Bitmap big, int size)
    {
        var small = new Bitmap(size, size);
        using var g = Graphics.FromImage(small);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(big, new Rectangle(0, 0, size, size));
        return small;
    }

    /// <summary>Discord's unread badge: solid red circle, bold white number, "9+" beyond nine.</summary>
    static void DrawBadge(Graphics g, RectangleF r, int n, bool dot)
    {
        using var fill = new SolidBrush(Color.FromArgb(242, 63, 66));          // #F23F42
        g.FillEllipse(fill, r);
        if (n <= 0 || dot) return;
        var text = n > 9 ? "9+" : n.ToString();
        using var font = new Font("Segoe UI", r.Height * (text.Length > 1 ? 0.52f : 0.66f), FontStyle.Bold, GraphicsUnit.Pixel);
        var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        var tr = new RectangleF(r.X, r.Y + r.Height * 0.03f, r.Width, r.Height);
        g.DrawString(text, font, Brushes.White, tr, sf);
    }

    static Icon FromBitmap(Bitmap bmp)
    {
        var h = bmp.GetHicon();
        try { return (Icon)Icon.FromHandle(h).Clone(); } finally { DestroyIcon(h); }
    }
}

/// <summary>Taskbar overlay badge (the red counter on the taskbar button).</summary>
static class TaskbarBadge
{
    [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090"), ClassInterface(ClassInterfaceType.None)]
    class TaskbarListCom { }

    [ComImport, Guid("EA1AFB91-9E28-4B86-90E9-9E9F8A5EEFAF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ITaskbarList3
    {
        void HrInit();
        void AddTab(IntPtr hwnd);
        void DeleteTab(IntPtr hwnd);
        void ActivateTab(IntPtr hwnd);
        void SetActiveAlt(IntPtr hwnd);
        void MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fFullscreen);
        void SetProgressValue(IntPtr hwnd, ulong ullCompleted, ulong ullTotal);
        void SetProgressState(IntPtr hwnd, int tbpFlags);
        void RegisterTab(IntPtr hwndTab, IntPtr hwndMDI);
        void UnregisterTab(IntPtr hwndTab);
        void SetTabOrder(IntPtr hwndTab, IntPtr hwndInsertBefore);
        void SetTabActive(IntPtr hwndTab, IntPtr hwndMDI, uint dwReserved);
        void ThumbBarAddButtons(IntPtr hwnd, uint cButtons, IntPtr pButton);
        void ThumbBarUpdateButtons(IntPtr hwnd, uint cButtons, IntPtr pButton);
        void ThumbBarSetImageList(IntPtr hwnd, IntPtr himl);
        void SetOverlayIcon(IntPtr hwnd, IntPtr hIcon, [MarshalAs(UnmanagedType.LPWStr)] string? pszDescription);
    }

    static ITaskbarList3? list;

    public static void Set(IntPtr hwnd, Icon? icon, string? description)
    {
        try
        {
            if (list == null) { list = (ITaskbarList3)new TaskbarListCom(); list.HrInit(); }
            list.SetOverlayIcon(hwnd, icon?.Handle ?? IntPtr.Zero, description);
        }
        catch { /* taskbar badge is cosmetic */ }
    }
}
