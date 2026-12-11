using System.Runtime.InteropServices;

namespace Ember;

/// <summary>
/// Display-scale helpers. Layout numbers in Ember's custom-drawn windows were designed at 125% scaling
/// (120 dpi), so <see cref="K"/> is dpi/120. Fonts are in points and already follow the real DPI.
/// EMBER_DEBUG_DPI=96|120|144|192 simulates another display scale for testing.
/// </summary>
static class Ui
{
    [DllImport("user32.dll")] static extern uint GetDpiForSystem();

    static readonly float realDpi = Math.Max(96, GetDpiForSystem());
    static readonly float dpi = int.TryParse(Environment.GetEnvironmentVariable("EMBER_DEBUG_DPI"), out var d) && d >= 72 ? d : realDpi;

    /// <summary>Scale relative to the 120 dpi design.</summary>
    public static float K => dpi / 120f;

    /// <summary>Scales a design-time pixel value.</summary>
    public static int S(int v) => (int)Math.Round(v * K);

    /// <summary>Segoe-style font in points; follows a simulated DPI when one is set.</summary>
    public static Font Font(string family, float pt, FontStyle style = FontStyle.Regular) =>
        new(family, pt * dpi / realDpi, style);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr hwnd, string? appName, string? idList);

    /// <summary>Gives a control's scroll bars the dark look on dark themes (light otherwise).</summary>
    public static void DarkScroll(Control c)
    {
        void Apply() { try { SetWindowTheme(c.Handle, Palette.Dark ? "DarkMode_Explorer" : "Explorer", null); } catch { } }
        if (c.IsHandleCreated) Apply(); else c.HandleCreated += (_, _) => Apply();
    }

    public static readonly TextFormatFlags Single =
        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
        TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;

    /// <summary>Width of one line of text.</summary>
    public static int TextWidth(string text, Font f) =>
        TextRenderer.MeasureText(text, f, new Size(int.MaxValue / 4, 1000), TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;

    /// <summary>Single line, vertically centred, trimmed with an ellipsis if it doesn't fit.</summary>
    public static void Line(Graphics g, string text, Font f, Color c, Rectangle r) =>
        TextRenderer.DrawText(g, text, f, r, c, Single);
}
