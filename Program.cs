using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;
using Velopack;
using Velopack.Sources;

namespace Ember;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // Must run first: handles the installer/updater's own launches (shortcuts, uninstall, etc.).
        VelopackApp.Build()
            // Uninstalling should also remove the "start with Windows" entry.
            .OnBeforeUninstallFastCallback(_ =>
            {
                try
                {
                    using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
                    key?.DeleteValue("Ember", throwOnMissingValue: false);
                }
                catch { }
            })
            .Run();

        var shots = Environment.GetEnvironmentVariable("EMBER_DEBUG_SHOTS");
        if (!string.IsNullOrEmpty(shots)) { ApplicationConfiguration.Initialize(); DevShots.Run(shots); return; }

        // Single instance: a second launch just asks the first one to show itself.
        using var mutex = new Mutex(true, @"Local\Ember.SingleInstance", out var first);
        using var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Ember.Show");
        if (!first) { showEvent.Set(); return; }

        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm(showEvent, startHidden: args.Contains("--startup")));
    }
}

/// <summary>
/// Ember: a slim shell around the official Discord web app. Same idea as Vencord/Vesktop —
/// the real client code runs untouched; we inject user plugins (.js) and themes (.css).
/// </summary>
sealed class MainForm : Form
{
    const string StartUrl = "https://discord.com/app";

    // GitHub repo that hosts Ember's releases, e.g. "https://github.com/yourname/ember".
    // Leave empty to disable update checks. Overridable via %APPDATA%\Ember\update-repo.txt.
    const string UpdateRepoUrl = "https://github.com/destinedtocollide/Ember";

    readonly WebView2 web = new() { Dock = DockStyle.Fill };
    readonly NotifyIcon tray = new();
    readonly EventWaitHandle showEvent;
    readonly bool startHidden;
    readonly TitleBar? titleBar;
    readonly System.Windows.Forms.Timer idleTimer = new() { Interval = 20_000 };
    readonly System.Windows.Forms.Timer trimTimer = new() { Interval = 3_000 };
    readonly System.Windows.Forms.Timer activityRetry = new() { Interval = 5_000 };
    readonly PresenceService presence = new();
    readonly PttHook ptt = new();
    bool reallyExit;
    List<string> bootstrapIds = new();
    UpdateManager? updates;
    UpdateInfo? pendingUpdate;
    TrayMenu? trayMenu;
    SettingsForm? settingsForm;
    CoreWebView2Notification? lastNotification;
    Icon? overlayIcon;
    int unreadCount; bool unreadDot;
    bool activityDirty, activitySent;
    string loadedSig = "", badgeLabel = "";
    static readonly int WmTaskbarButtonCreated = RegisterWindowMessage("TaskbarButtonCreated");
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int RegisterWindowMessage(string name);

    public MainForm(EventWaitHandle showEvent, bool startHidden)
    {
        this.showEvent = showEvent;
        this.startHidden = startHidden;
        Text = "Ember";
        Icon = Assets.Load(SystemInformation.IconSize.Width);
        StartPosition = FormStartPosition.CenterScreen;
        Width = 1200; Height = 800;
        Controls.Add(web);
        // Slim custom title bar (Settings > Appearance can switch back to the standard Windows one).
        if (!Settings.Current.NativeTitleBar) { titleBar = new TitleBar(this); Controls.Add(titleBar); }
        if (startHidden) Opacity = 0;    // launched at login: appear straight in the tray

        Directory.CreateDirectory(Paths.Plugins);
        Directory.CreateDirectory(Paths.Themes);
        SeedDefaults();
        RestoreWindowState();

        tray.Icon = Assets.Load(SystemInformation.SmallIconSize.Width);
        tray.Text = "Ember " + Version;
        tray.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Right) ShowTrayMenu();
            else if (e.Button == MouseButtons.Left) ShowWindow();
        };
        tray.Visible = true;

        idleTimer.Tick += (_, _) => { idleTimer.Stop(); SetMemoryTarget(true); };
        trimTimer.Tick += async (_, _) => { trimTimer.Stop(); await FreeMemoryAsync(); };
        activityRetry.Tick += async (_, _) => { if (activityDirty) await PushActivityAsync(); };
        activityRetry.Start();

        presence.ActivityChanged += activity => { activityDirty = true; _ = PushActivityAsync(); };
        ptt.SkipWhen = () => ActiveForm == this;     // Ember focused: the page already gets the real key
        ptt.Changed += async down => await RunScriptAsync(PttHook.Script(Settings.Current.PushToTalkKey, ptt.Vk, down));
        ptt.Start();
        ApplyPttKey();

        // A later launch signals this event; bring the window forward.
        var waiter = new Thread(() =>
        {
            while (true)
            {
                showEvent.WaitOne();
                try { BeginInvoke(ShowWindow); } catch { return; }
            }
        }) { IsBackground = true };
        waiter.Start();

        // Start the browser engine now, in parallel with the window being created and shown.
        envTask = StartEnvironmentAsync();
        web.DefaultBackgroundColor = Palette.Bg;      // no white flash while Discord loads
        Load += async (_, _) => await InitWebViewAsync();
    }

    static string Version => Application.ProductVersion.Split('+')[0];

    // ---- updates -----------------------------------------------------------------------------

    static string? ResolveUpdateRepo()
    {
        try
        {
            var f = Path.Combine(Paths.Root, "update-repo.txt");
            if (File.Exists(f)) { var t = File.ReadAllText(f).Trim(); if (t.Length > 0) return t; }
        }
        catch { }
        return UpdateRepoUrl.Length > 0 ? UpdateRepoUrl : null;
    }

    /// <summary>Looks for a newer release on GitHub, downloads it quietly, then offers a restart.</summary>
    async Task CheckForUpdatesAsync(bool manual)
    {
        try
        {
            var repo = ResolveUpdateRepo();
            if (repo == null) { if (manual) Balloon("Ember", "No update source is configured yet."); return; }
            updates ??= new UpdateManager(new GithubSource(repo, null, false));
            if (!updates.IsInstalled) { if (manual) Balloon("Ember", "Updates only work in the installed version."); return; }
            var info = await updates.CheckForUpdatesAsync();
            if (info == null) { if (manual) Balloon("Ember", "You're on the latest version."); return; }
            await updates.DownloadUpdatesAsync(info);
            pendingUpdate = info;
            Balloon("Ember update ready",
                $"Version {info.TargetFullRelease.Version} is ready. Click here to restart and apply it.",
                () => ShowTrayMenu());
        }
        catch (Exception ex)
        {
            if (manual) Balloon("Ember", "Update check failed: " + ex.Message);
        }
    }

    void ApplyUpdate()
    {
        if (pendingUpdate == null || updates == null) return;
        reallyExit = true;
        updates.ApplyUpdatesAndRestart(pendingUpdate);
    }

    void Balloon(string title, string text, Action? onClick = null) => Toast.Show(title, text, null, onClick);

    // ---- web view ----------------------------------------------------------------------------

    Task<CoreWebView2Environment>? envTask;

    static Task<CoreWebView2Environment> StartEnvironmentAsync()
    {
        var args = Environment.GetEnvironmentVariable("EMBER_DEBUG_FLAGS") ??
            "--renderer-process-limit=2 " +
            "--disable-features=msSmartScreenProtection,Translate,msEdgeShoppingAssistant " +
            "--disable-background-networking --disable-component-update";
        var options = new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = args };
        // Dev only: set EMBER_DEBUG_PORT=9333 to attach DevTools/CDP from outside.
        var dbg = Environment.GetEnvironmentVariable("EMBER_DEBUG_PORT");
        if (!string.IsNullOrEmpty(dbg) && int.TryParse(dbg, out _))
            options.AdditionalBrowserArguments += " --remote-debugging-port=" + dbg;
        return CoreWebView2Environment.CreateAsync(null, Paths.Data, options);
    }

    async Task InitWebViewAsync()
    {
        try
        {
            var env = await (envTask ??= StartEnvironmentAsync());
            await web.EnsureCoreWebView2Async(env);
        }
        catch (Exception ex)
        {
            // Almost always: the Microsoft Edge WebView2 Runtime is missing or damaged.
            var open = MessageBox.Show(
                "Ember couldn't start its browser engine (Microsoft Edge WebView2 Runtime).\n\n" + ex.Message +
                "\n\nOpen the Microsoft download page for it?", "Ember", MessageBoxButtons.YesNo, MessageBoxIcon.Error);
            if (open == DialogResult.Yes) OpenExternal("https://developer.microsoft.com/microsoft-edge/webview2/");
            reallyExit = true; Close();
            return;
        }
        var core = web.CoreWebView2;

        core.Settings.AreDevToolsEnabled = true;   // F12 for plugin development
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;

        bootstrapIds = await AddBootstrapAsync(core);

        core.WebMessageReceived += (_, e) => OnPageMessage(e.WebMessageAsJson);
        core.NewWindowRequested += (_, e) => { e.Handled = true; OpenExternal(e.Uri); };
        core.NavigationStarting += (_, e) =>
        {
            if (!IsDiscordHost(e.Uri)) { e.Cancel = true; OpenExternal(e.Uri); }
        };
        core.NavigationCompleted += (_, _) => { if (presence.Current != null) activityDirty = true; };

        // Voice, camera, notifications and clipboard for Discord itself; nothing for other sites.
        core.PermissionRequested += (_, e) =>
        {
            if (!IsDiscordHost(e.Uri)) return;
            if (e.PermissionKind is CoreWebView2PermissionKind.Notifications or CoreWebView2PermissionKind.Microphone
                or CoreWebView2PermissionKind.Camera or CoreWebView2PermissionKind.ClipboardRead
                or CoreWebView2PermissionKind.Autoplay)
                e.State = CoreWebView2PermissionState.Allow;
        };
        // Show Discord's notifications ourselves so a click brings Ember to the front.
        core.NotificationReceived += (_, e) =>
        {
            e.Handled = true;
            var n = e.Notification;
            lastNotification = n;
            n.ReportShown();
            if (Visible && ActiveForm == this) return;      // already looking at it
            if (!Settings.Current.ShowToasts) return;
            Toast.Show(Clip(n.Title, 60), Clip(n.Body, 200), n.IconUri, () => { n.ReportClicked(); ShowWindow(); });
        };

        // Requests answered locally with an empty 204 (analytics, crash reports, user blocklist).
        foreach (var pattern in LoadBlocklist())
        {
            // One malformed line in the user's blocklist must not stop Discord from loading.
            try { core.AddWebResourceRequestedFilter(pattern, CoreWebView2WebResourceContext.All); } catch { }
        }
        core.WebResourceRequested += (_, e) =>
            e.Response = core.Environment.CreateWebResourceResponse(null, 204, "No Content", "");

        core.Navigate(StartUrl);

        _ = presence.StartAsync();
        // Update check runs in the background a little after startup so it never slows launch.
        _ = Task.Run(async () => { await Task.Delay(15_000); BeginInvoke(async () => await CheckForUpdatesAsync(manual: false)); });

        // Dev only: open a UI surface at startup so it can be screenshotted.
        switch (Environment.GetEnvironmentVariable("EMBER_DEBUG_UI"))
        {
            case "menu": BeginInvoke(() => ShowTrayMenu(new Point(Left + 700, Top + 700))); break;
            case "settings": BeginInvoke(OpenSettings); break;
            case "bartest": _ = BarTestAsync(); break;
            case "toast":
                BeginInvoke(() => Toast.Show("laced", "i changed the decorations on the site, tell me if u recognize them",
                    "https://cdn.discordapp.com/embed/avatars/1.png", null));
                break;
            case "badges":   // dump badge icons to PNG files for visual checks
                BeginInvoke(() =>
                {
                    var dir = Environment.GetEnvironmentVariable("EMBER_DEBUG_OUT") ?? Path.GetTempPath();
                    foreach (var (n, dot) in new[] { (3, false), (12, false), (0, true) })
                    {
                        using var t = Assets.Badged(32, n, dot); using var o = Assets.Overlay(32, n, dot);
                        using var t16 = Assets.Badged(16, n, dot);
                        t.ToBitmap().Save(Path.Combine(dir, $"tray32-{n}{(dot ? "dot" : "")}.png"));
                        t16.ToBitmap().Save(Path.Combine(dir, $"tray16-{n}{(dot ? "dot" : "")}.png"));
                        o.ToBitmap().Save(Path.Combine(dir, $"overlay-{n}{(dot ? "dot" : "")}.png"));
                    }
                });
                break;
        }
    }

    static string Clip(string? s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        if (s.Length <= max) return s;
        if (char.IsHighSurrogate(s[max - 1])) max--;          // don't cut an emoji in half
        return s[..max] + "…";
    }

    async Task ReloadAsync()
    {
        var core = web.CoreWebView2;
        if (core == null) return;
        // Re-register the bootstrap so edited plugin/theme files are picked up.
        foreach (var id in bootstrapIds) core.RemoveScriptToExecuteOnDocumentCreated(id);
        bootstrapIds = await AddBootstrapAsync(core);
        core.Reload();
    }

    async Task<List<string>> AddBootstrapAsync(CoreWebView2 core)
    {
        loadedSig = ContentSig();
        var ids = new List<string>();
        foreach (var script in BuildScripts())
            ids.Add(await core.AddScriptToExecuteOnDocumentCreatedAsync(script));
        return ids;
    }

    /// <summary>Fingerprint of every enabled plugin and theme file, to tell whether a reload is really needed.</summary>
    static string ContentSig()
    {
        var s = Settings.Current;
        var parts = new List<string>();
        void Add(string dir, string pattern, List<string> disabled)
        {
            foreach (var f in Directory.EnumerateFiles(dir, pattern).OrderBy(x => x))
            {
                var name = Path.GetFileName(f);
                if (disabled.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                var fi = new FileInfo(f);
                parts.Add($"{name}:{fi.Length}:{fi.LastWriteTimeUtc.Ticks}");
            }
        }
        Add(Paths.Plugins, "*.js", s.DisabledPlugins);
        Add(Paths.Themes, "*.css", s.DisabledThemes);
        return string.Join("|", parts);
    }

    async Task<string> RunScriptAsync(string js)
    {
        try { return web.CoreWebView2 == null ? "" : await web.CoreWebView2.ExecuteScriptAsync(js); }
        catch { return ""; }
    }

    static bool IsDiscordHost(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var u)) return false;
        var h = u.Host;
        return h == "discord.com" || h.EndsWith(".discord.com") || h == "discordapp.com"
            || h.EndsWith(".discordapp.com") || u.Scheme == "about";
    }

    static void OpenExternal(string uri)
    {
        if (Uri.TryCreate(uri, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https"))
            Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true });
    }

    // ---- messages from the page --------------------------------------------------------------

    void OnPageMessage(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            switch (root.GetProperty("t").GetString())
            {
                case "theme":
                    // A colour typed into Settings always wins over the sampled theme colour.
                    if (Settings.TryParseColor(Settings.Current.TitleBarColor, out _)) return;
                    ApplyThemeColor(Color.FromArgb(root.GetProperty("r").GetInt32(), root.GetProperty("g").GetInt32(), root.GetProperty("b").GetInt32()));
                    break;
                case "unread":
                    SetUnread(root.GetProperty("n").GetInt32(), root.GetProperty("dot").GetBoolean());
                    break;
            }
        }
        catch { /* ignore malformed messages */ }
    }

    void ApplyThemeColor(Color c)
    {
        Palette.SetBackground(c);
        Dwm.Tint(this, c);
    }

    void ApplyTitleBarOverride()
    {
        if (Settings.TryParseColor(Settings.Current.TitleBarColor, out var c)) ApplyThemeColor(c);
        else { _ = RunScriptAsync("window.__ember&&window.__ember.resample&&window.__ember.resample()"); }
    }

    void SetUnread(int n, bool dot)
    {
        if (n == unreadCount && dot == unreadDot) return;
        unreadCount = n; unreadDot = dot;
        if (titleBar != null) titleBar.Note = n > 0 ? $"{(n > 99 ? "99+" : n.ToString())} unread" : dot ? "Unread messages" : "";
        var oldTray = tray.Icon; var oldOverlay = overlayIcon;
        var size = SystemInformation.SmallIconSize.Width;
        if (n == 0 && !dot)
        {
            tray.Icon = Assets.Load(size); overlayIcon = null;
            TaskbarBadge.Set(Handle, null, null);
            tray.Text = "Ember " + Version;
        }
        else
        {
            tray.Icon = Assets.Badged(size, n, dot); overlayIcon = Assets.Overlay(32, n, dot);
            badgeLabel = n > 0 ? $"{n} unread" : "Unread messages";
            TaskbarBadge.Set(Handle, overlayIcon, badgeLabel);
            tray.Text = $"Ember — {badgeLabel}";
        }
        if (oldTray != null && !ReferenceEquals(oldTray, tray.Icon)) oldTray.Dispose();
        oldOverlay?.Dispose();
    }

    /// <summary>Windows drops the overlay badge whenever the taskbar button is recreated (e.g. after hide to tray).</summary>
    void ReapplyBadge()
    {
        if (overlayIcon != null && IsHandleCreated) TaskbarBadge.Set(Handle, overlayIcon, badgeLabel);
    }

    /// <summary>Developer-only (EMBER_DEBUG_UI=bartest): drives the title bar in-process, with no screen mouse input.</summary>
    async Task BarTestAsync()
    {
        var o = new List<string>();
        async Task Step(string name, Func<string> f) { await Task.Delay(700); o.Add(name + ": " + f()); }
        await Task.Delay(1500);
        var bar = titleBar;
        if (bar == null) { File.WriteAllText(Environment.GetEnvironmentVariable("EMBER_DEBUG_OUT") ?? "bartest.txt", "no slim bar"); return; }
        string[] names = { "CLIENT", "CAPTION" };
        string Ht(int v) => v switch { 1 => "CLIENT(button)", -1 => "TRANSPARENT(drag)", _ => v.ToString() };
        for (int i = 0; i < 3; i++) { var r = bar.DevButtonRect(i); await Step($"bar hit-test on button {i}", () => Ht(bar.HitTest(new Point(r.X + r.Width / 2, r.Height / 2)))); }
        await Step("bar hit-test on empty area", () => Ht(bar.HitTest(new Point(bar.Width / 2, bar.Height / 2))));
        await Step("start state", () => WindowState.ToString());
        bar.Press(1); await Step("after maximize button", () => WindowState.ToString() + $", web top={web.Top}, web bottom={web.Bottom} of client {ClientSize.Height}");
        bar.Press(1); await Step("after restore button", () => WindowState.ToString());
        bar.Press(0); await Step("after minimize button", () => WindowState.ToString());
        WindowState = FormWindowState.Normal; await Step("restored", () => WindowState.ToString());
        bar.Press(2); await Step("after close button", () => $"window visible={Visible}, app still running (tray)");
        File.WriteAllText(Environment.GetEnvironmentVariable("EMBER_DEBUG_OUT") ?? "bartest.txt", string.Join(Environment.NewLine, o));
    }

    // ---- slim title bar plumbing -------------------------------------------------------------
    // The window keeps its normal frame (so resizing, snapping and shadows stay native). We only
    // tell Windows the client area starts at the very top, so our TitleBar paints where the caption was.
    const int WmNcCalcSize = 0x83, WmNcHitTest = 0x84;
    const int HtClient = 1, HtCaption = 2, HtTop = 12, HtTopLeft = 13, HtTopRight = 14;
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetSystemMetricsForDpi(int index, uint dpi);

    int FrameThickness()
    {
        uint dpi = (uint)Math.Max(96, DeviceDpi);
        return GetSystemMetricsForDpi(33 /*SM_CYFRAME*/, dpi) + GetSystemMetricsForDpi(92 /*SM_CXPADDEDBORDER*/, dpi);
    }

    protected override void WndProc(ref Message m)
    {
        if (titleBar != null && m.Msg == WmNcCalcSize && m.WParam != IntPtr.Zero)
        {
            // First int after the left edge is the proposed window top; keep it, and let Windows
            // shrink left/right/bottom as usual. Maximized windows overhang the screen by the frame.
            int origTop = System.Runtime.InteropServices.Marshal.ReadInt32(m.LParam, 4);
            base.WndProc(ref m);
            int top = origTop + (WindowState == FormWindowState.Maximized ? FrameThickness() : 0);
            System.Runtime.InteropServices.Marshal.WriteInt32(m.LParam, 4, top);
            m.Result = IntPtr.Zero;
            return;
        }
        base.WndProc(ref m);
        if (titleBar != null && m.Msg == WmNcHitTest && (int)m.Result == HtClient)
        {
            long lp = m.LParam.ToInt64();
            var pt = new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF));
            var cl = PointToClient(pt);
            if (cl.Y < titleBar.Height)
            {
                int edge = FrameThickness();
                if (WindowState != FormWindowState.Maximized && cl.Y < edge)
                    m.Result = (IntPtr)(cl.X < edge * 2 ? HtTopLeft : cl.X > ClientSize.Width - edge * 2 ? HtTopRight : HtTop);
                else
                    m.Result = (IntPtr)HtCaption;     // drag, double-click to maximize, right-click window menu
            }
        }
        if (m.Msg == WmTaskbarButtonCreated) ReapplyBadge();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        titleBar?.Invalidate();                       // maximize <-> restore icon
        if (WindowState == FormWindowState.Minimized) SetMemoryTarget(true);
    }

    // ---- game activity & push-to-talk --------------------------------------------------------

    async Task PushActivityAsync()
    {
        var json = Settings.Current.GameActivity ? presence.Current : null;
        if (json == null && !activitySent) { activityDirty = false; return; }   // nothing was ever set, nothing to clear
        var ok = await RunScriptAsync($"(window.__ember&&window.__ember.setActivity)?window.__ember.setActivity({json ?? "null"}):false");
        activityDirty = ok != "true";
        if (!activityDirty) activitySent = json != null;
    }

    void ApplyPttKey()
    {
        var name = Settings.Current.PushToTalkKey;
        ptt.Vk = Enum.TryParse<Keys>(name, out var k) ? (int)k & 0xFFFF : 0;
    }

    // ---- tray menu, settings, startup --------------------------------------------------------

    void ShowTrayMenu(Point? at = null)
    {
        trayMenu?.Close();
        var m = new TrayMenu(Version, pendingUpdate?.TargetFullRelease.Version.ToString(), Settings.Current.StartWithWindows,
            new TrayActions(ShowWindow, () => _ = ReloadAsync(), OpenSettings, SetAutoStart,
                () => _ = CheckForUpdatesAsync(true), pendingUpdate != null ? ApplyUpdate : null, QuitApp),
            unreadCount > 0 ? $"{(unreadCount > 99 ? "99+" : unreadCount.ToString())} unread" : unreadDot ? "Unread messages" : null);
        trayMenu = m;
        m.FormClosed += (_, _) => { if (ReferenceEquals(trayMenu, m)) trayMenu = null; };
        m.ShowAt(at ?? Cursor.Position);
    }

    void OpenSettings()
    {
        if (settingsForm != null) { settingsForm.Activate(); return; }
        var f = new SettingsForm(ApplySettings, () => _ = CheckForUpdatesAsync(true), Version);
        // Simple settings apply instantly (reload=false); plugin/theme changes apply on the Apply button.
        settingsForm = f;
        f.FormClosed += (_, _) => settingsForm = null;
        f.Show();
    }

    void ApplySettings(bool allowReload)
    {
        ApplyPttKey();
        ApplyAutostart(Settings.Current.StartWithWindows);
        ApplyTitleBarOverride();
        activityDirty = true;
        // Only reload Discord when the set of enabled plugins/themes really changed, so saving a
        // push-to-talk key or launch mode never drops you out of a voice call.
        if (allowReload && ContentSig() != loadedSig) _ = ReloadAsync();
    }

    void SetAutoStart(bool on)
    {
        Settings.Current.StartWithWindows = on;
        Settings.Current.Save();
        ApplyAutostart(on);
    }

    static string LauncherPath()
    {
        // Velopack keeps a stable stub next to the versioned "current" folder; prefer it so the
        // login entry keeps working after updates.
        var exe = Environment.ProcessPath ?? "";
        var dir = Path.GetDirectoryName(exe) ?? "";
        if (string.Equals(Path.GetFileName(dir), "current", StringComparison.OrdinalIgnoreCase))
        {
            var stub = Path.Combine(Path.GetDirectoryName(dir) ?? "", "Ember.exe");
            if (File.Exists(stub)) return stub;
        }
        return exe;
    }

    static void ApplyAutostart(bool on)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (key == null) return;
            if (on) key.SetValue("Ember", $"\"{LauncherPath()}\" --startup");
            else key.DeleteValue("Ember", throwOnMissingValue: false);
        }
        catch { /* not fatal */ }
    }

    void QuitApp() { reallyExit = true; Close(); }

    // ---- injection ---------------------------------------------------------------------------

    /// <summary>
    /// Ember's own script first, then one script per plugin. Separate scripts mean a plugin with a syntax
    /// error only breaks itself, never the theme sync, unread badge or game activity.
    /// </summary>
    static List<string> BuildScripts()
    {
        var scripts = new List<string> { BuildCore() };
        var s = Settings.Current;
        foreach (var f in Directory.EnumerateFiles(Paths.Plugins, "*.js").OrderBy(x => x))
        {
            var file = Path.GetFileName(f);
            if (s.DisabledPlugins.Contains(file, StringComparer.OrdinalIgnoreCase)) continue;
            string src;
            try { src = File.ReadAllText(f); } catch { continue; }
            var name = Json(Path.GetFileNameWithoutExtension(f));
            scripts.Add($"(() => {{ const E = window.__ember; if (!E) return;\n" +
                        $"  try {{ (function(ember){{\n{src}\n}})(E); E.plugins.push({name}); }}\n" +
                        $"  catch (e) {{ console.error('[Ember] plugin', {name}, 'failed', e); }}\n}})();");
        }
        return scripts;
    }

    static string BuildCore()
    {
        var s = Settings.Current;
        var sb = new StringBuilder();
        sb.AppendLine("(() => {");
        sb.AppendLine("  if (window.__ember) return; window.__ember = { plugins: [] };");
        if (Environment.GetEnvironmentVariable("EMBER_DEBUG_DRYRUN") == "1") sb.AppendLine("  window.__ember._dry = true;");

        var css = new StringBuilder();
        foreach (var f in Directory.EnumerateFiles(Paths.Themes, "*.css").OrderBy(x => x))
        {
            if (s.DisabledThemes.Contains(Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)) continue;
            css.AppendLine($"/* {Path.GetFileName(f)} */\n" + File.ReadAllText(f));
        }
        sb.AppendLine("  const css = " + Json(css.ToString()) + ";");

        // At document-created time there is no <html> yet, so wait for it instead of throwing.
        sb.AppendLine(@"  const applyCss = () => {
    const root = document.head || document.documentElement;
    if (!root || document.getElementById('ember-css')) return !!root;
    const s = document.createElement('style'); s.id = 'ember-css'; s.textContent = css;
    root.appendChild(s);
    return true;
  };
  if (!applyCss()) {
    const mo = new MutationObserver(() => { if (applyCss()) mo.disconnect(); });
    mo.observe(document, { childList: true, subtree: true });
  }
  document.addEventListener('DOMContentLoaded', applyCss);");

        sb.AppendLine(BuiltinJs);

        sb.AppendLine("})();");
        return sb.ToString();
    }

    static string Json(string s) => JsonSerializer.Serialize(s);

    /// <summary>Always-on page code: theme colour sampling, unread counter, activity bridge.</summary>
    const string BuiltinJs = """
  const post = (m) => { try { window.chrome.webview.postMessage(m); } catch (e) {} };

  // 1) Theme colour: report the background at the top of the page so the native title bar can match.
  let lastTheme = '';
  // Chrome reports colours as rgb(), oklab(), color-mix()... A 1x1 canvas turns any of them into sRGB.
  let cx = null;
  const toRgba = (css) => {
    if (!cx) { const cv = document.createElement('canvas'); cv.width = cv.height = 1; cx = cv.getContext('2d', { willReadFrequently: true }); }
    cx.clearRect(0, 0, 1, 1); cx.fillStyle = css; cx.fillRect(0, 0, 1, 1);
    const d = cx.getImageData(0, 0, 1, 1).data; return [d[0], d[1], d[2], d[3]];
  };
  const sample = () => {
    let el = document.elementFromPoint(Math.max(1, Math.floor(innerWidth / 2)), 2) || document.body;
    while (el) {
      const css = getComputedStyle(el).backgroundColor;
      if (css && css !== 'transparent' && css !== 'rgba(0, 0, 0, 0)') {
        const c = toRgba(css);
        if (c[3] > 128) return { t: 'theme', r: c[0], g: c[1], b: c[2] };
      }
      el = el.parentElement;
    }
    return null;
  };
  const reportTheme = (force) => {
    const c = sample(); if (!c) return;
    const k = c.r + ',' + c.g + ',' + c.b;
    if (force || k !== lastTheme) { lastTheme = k; post(c); }
  };
  window.__ember.resample = () => reportTheme(true);
  // Re-sample only when the theme could have changed (class/style edits on <html>/<body>), never on a
  // fixed timer, and never while the window is hidden. One slow fallback catches anything missed.
  let themeTimer = 0;
  const themeSoon = () => { if (themeTimer || document.hidden) return; themeTimer = setTimeout(() => { themeTimer = 0; reportTheme(false); }, 400); };
  document.addEventListener('DOMContentLoaded', () => {
    const mo = new MutationObserver(themeSoon);
    mo.observe(document.documentElement, { attributes: true, attributeFilter: ['class', 'style', 'data-theme'] });
    if (document.body) mo.observe(document.body, { attributes: true, attributeFilter: ['class', 'style'] });
    setTimeout(() => reportTheme(true), 1500);
  });
  document.addEventListener('visibilitychange', () => { if (!document.hidden) reportTheme(false); });
  setInterval(() => { if (!document.hidden) reportTheme(false); }, 20000);

  // 2) Unread counter from the page title: "(3) Discord" or "• Discord". Watches the <title> element
  // for changes instead of polling, so it costs nothing while the title is stable.
  let lastTitle = null;
  const readTitle = () => {
    const t = document.title || '';
    if (t === lastTitle) return; lastTitle = t;
    const m = t.match(/^\((\d+)\)/);
    post({ t: 'unread', n: m ? parseInt(m[1], 10) : 0, dot: !m && t.startsWith('•') });
  };
  const watchTitle = () => {
    const head = document.head || document.documentElement;
    new MutationObserver(readTitle).observe(head, { childList: true, subtree: true, characterData: true });
    readTitle();
  };
  if (document.head) watchTitle(); else document.addEventListener('DOMContentLoaded', watchTitle);
  setInterval(readTitle, 30000);      // safety net only

  // 3) Activity bridge: find Discord's internal event dispatcher and hand it the game being played.
  // Discord runs several webpack instances. Catch each one as it is created (webpack assigns
  // __webpack_require__.m = modules), the same trick Vencord uses.
  const wreqs = (window.__ember._wreqs = []);
  try {
    Object.defineProperty(Function.prototype, 'm', {
      configurable: true,
      set(v) {
        Object.defineProperty(this, 'm', { value: v, writable: true, configurable: true, enumerable: true });
        try { if (typeof this === 'function' && v && typeof v === 'object') wreqs.push(this); } catch (e) {}
      }
    });
  } catch (e) {}
  // The real dispatcher owns _subscriptions and _waitQueue. Many lazy store placeholders also expose
  // dispatch/subscribe/unsubscribe, so those three alone are not enough.
  const isFlux = (c) => c && typeof c === 'object' && typeof c.dispatch === 'function' &&
    typeof c.subscribe === 'function' && typeof c.unsubscribe === 'function' &&
    '_subscriptions' in c && '_waitQueue' in c && !('$$loader' in c);
  window.__ember.flux = () => {
    if (window.__ember._flux) return window.__ember._flux;
    let fallback = null;
    for (const req of wreqs) {
      const cache = req.c; if (!cache) continue;
      for (const id in cache) {
        let ex; try { ex = cache[id] && cache[id].exports; } catch (e) { continue; }
        if (!ex || (typeof ex !== 'object' && typeof ex !== 'function')) continue;
        const cands = [ex];
        try { for (const k of Object.keys(ex)) cands.push(ex[k]); } catch (e) {}
        for (const c of cands) {
          if (!isFlux(c)) continue;
          if (c._actionHandlers) return (window.__ember._flux = c);
          fallback = fallback || c;
        }
      }
    }
    return fallback ? (window.__ember._flux = fallback) : null;
  };
  window.__ember.setActivity = (activity) => {
    if (window.__ember._dry) { window.__ember._lastActivity = activity; return true; }   // dev tests only
    const f = window.__ember.flux();
    if (!f) return false;
    f.dispatch({ type: 'LOCAL_ACTIVITY_UPDATE', activity: activity, pid: 0, socketId: 'ember' });
    return true;
  };
""";

    // ---- defaults ----------------------------------------------------------------------------

    static void SeedDefaults()
    {
        WriteIfMissing(Path.Combine(Paths.Themes, "00-lite.css"), LiteCss);
        WriteIfMissing(Path.Combine(Paths.Plugins, "example-hello.js"), ExamplePlugin);
        WriteIfMissing(Paths.Block, DefaultBlocklist);
        RemoveLegacyOffscreenCss();
    }

    /// <summary>
    /// Version 1.0.x seeded a theme that skipped rendering offscreen messages. It breaks Discord's
    /// scrolling, so remove it, but only if the user never edited it.
    /// </summary>
    static void RemoveLegacyOffscreenCss()
    {
        try
        {
            var f = Path.Combine(Paths.Themes, "10-offscreen.css");
            if (!File.Exists(f)) return;
            static string Norm(string s) => s.Replace("\r\n", "\n").Trim();
            if (Norm(File.ReadAllText(f)) == Norm(LegacyOffscreenCss)) File.Delete(f);
        }
        catch { }
    }

    static void WriteIfMissing(string path, string content)
    {
        if (!File.Exists(path)) File.WriteAllText(path, content);
    }

    static IEnumerable<string> LoadBlocklist()
    {
        try { return File.ReadAllLines(Paths.Block).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).ToList(); }
        catch { return Array.Empty<string>(); }
    }

    const string DefaultBlocklist = @"# One URL pattern per line (* is a wildcard). Matching requests get an empty reply.
# Analytics and crash reporting:
https://*discord.com/api/*/science*
https://*discord.com/api/*/track*
*sentry.io/*
";

    const string LiteCss = @"/* Lite mode: kill animation work and expensive effects. Delete or edit freely. */
*, *::before, *::after {
  animation-duration: 0s !important;
  animation-delay: 0s !important;
  transition-duration: 0s !important;
  transition-delay: 0s !important;
  scroll-behavior: auto !important;
}
* { backdrop-filter: none !important; }
";

    const string LegacyOffscreenCss = @"/* Don't lay out or paint messages that are scrolled out of view. Delete if scrolling feels off. */
li[class*=""messageListItem""] {
  content-visibility: auto;
  contain-intrinsic-size: auto 72px;
}
";

    const string ExamplePlugin = @"// Example plugin. Runs at document start inside Discord's page.
// 'ember' is a shared object; use it to share state between plugins.
const ready = (fn) => document.readyState !== 'loading' ? fn() : document.addEventListener('DOMContentLoaded', fn);
ready(() => console.log('[example-hello] Ember plugin system works'));
";

    // ---- window state ------------------------------------------------------------------------

    record WindowState_(int X, int Y, int W, int H, bool Max);

    void RestoreWindowState()
    {
        try
        {
            var s = JsonSerializer.Deserialize<WindowState_>(File.ReadAllText(Paths.State));
            if (s == null) return;
            var rect = new Rectangle(s.X, s.Y, s.W, s.H);
            // Only restore if it still lands on a connected monitor.
            if (rect.Width < 400 || rect.Height < 300 ||
                !Screen.AllScreens.Any(sc => sc.WorkingArea.IntersectsWith(rect))) return;
            StartPosition = FormStartPosition.Manual;
            Bounds = rect;
            if (s.Max) WindowState = FormWindowState.Maximized;
        }
        catch { /* first run or unreadable file: use defaults */ }
    }

    void SaveWindowState()
    {
        try
        {
            var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            File.WriteAllText(Paths.State, JsonSerializer.Serialize(
                new WindowState_(b.X, b.Y, b.Width, b.Height, WindowState == FormWindowState.Maximized)));
        }
        catch { }
    }

    // ---- window / tray / memory --------------------------------------------------------------

    void ShowWindow()
    {
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        ReapplyBadge();
        SetMemoryTarget(false);
    }

    void SetMemoryTarget(bool low)
    {
        var core = web.CoreWebView2;
        if (core == null) return;
        core.MemoryUsageTargetLevel =
            low ? CoreWebView2MemoryUsageTargetLevel.Low : CoreWebView2MemoryUsageTargetLevel.Normal;
        if (low) { trimTimer.Stop(); trimTimer.Start(); } else trimTimer.Stop();
    }

    /// <summary>While in the background, force a JS garbage collection and drop renderer caches.</summary>
    async Task FreeMemoryAsync()
    {
        var core = web.CoreWebView2;
        if (core == null) return;
        try
        {
            await core.CallDevToolsProtocolMethodAsync("HeapProfiler.collectGarbage", "{}");
            await core.CallDevToolsProtocolMethodAsync("Memory.simulatePressureNotification", "{\"level\":\"moderate\"}");
        }
        catch { /* best effort */ }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Start dark rather than flashing a white title bar while Discord loads.
        if (Settings.TryParseColor(Settings.Current.TitleBarColor, out var c)) ApplyThemeColor(c);
        else Dwm.Tint(this, Palette.Bg);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (startHidden) { Hide(); Opacity = 1; SetMemoryTarget(true); }
    }

    protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); idleTimer.Start(); }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        idleTimer.Stop();
        SetMemoryTarget(false);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        SaveWindowState();
        // Any close (X button, taskbar "Close window", Alt+F4) hides to tray; only the tray's Quit
        // and a real Windows shutdown actually exit.
        if (!reallyExit && e.CloseReason != CloseReason.WindowsShutDown
                        && e.CloseReason != CloseReason.ApplicationExitCall)
        {
            e.Cancel = true;      // close button -> hide to tray, stay connected
            Hide();
            SetMemoryTarget(true);
            return;
        }
        ptt.Dispose();
        presence.Dispose();
        TaskbarBadge.Set(Handle, null, null);
        tray.Visible = false;
        base.OnFormClosing(e);
    }
}
