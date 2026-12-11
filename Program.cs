using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Velopack;
using Velopack.Sources;

namespace Ember;

static class Program
{
    [STAThread]
    static void Main()
    {
        // Must run first: handles the installer/updater's own launches (shortcuts, uninstall, etc.).
        VelopackApp.Build().Run();

        // Single instance: a second launch just asks the first one to show itself.
        using var mutex = new Mutex(true, @"Local\Ember.SingleInstance", out var first);
        using var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Ember.Show");
        if (!first) { showEvent.Set(); return; }

        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm(showEvent));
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

    static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ember");
    static readonly string PluginsDir = Path.Combine(Root, "plugins");
    static readonly string ThemesDir = Path.Combine(Root, "themes");
    static readonly string DataDir = Path.Combine(Root, "webview-data");
    static readonly string StateFile = Path.Combine(Root, "window.json");
    static readonly string BlockFile = Path.Combine(Root, "blocklist.txt");

    readonly WebView2 web = new() { Dock = DockStyle.Fill };
    readonly NotifyIcon tray = new();
    readonly EventWaitHandle showEvent;
    readonly System.Windows.Forms.Timer idleTimer = new() { Interval = 20_000 };
    readonly System.Windows.Forms.Timer trimTimer = new() { Interval = 3_000 };
    bool reallyExit;
    string? bootstrapId;
    readonly ToolStripMenuItem updateItem = new();
    UpdateManager? updates;
    UpdateInfo? pendingUpdate;

    static string? ResolveUpdateRepo()
    {
        try
        {
            var f = Path.Combine(Root, "update-repo.txt");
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
            if (repo == null)
            {
                if (manual) tray.ShowBalloonTip(4000, "Ember", "No update source is configured yet.", ToolTipIcon.Info);
                return;
            }
            updates ??= new UpdateManager(new GithubSource(repo, null, false));
            if (!updates.IsInstalled)
            {
                if (manual) tray.ShowBalloonTip(4000, "Ember", "Updates only work in the installed version.", ToolTipIcon.Info);
                return;
            }
            var info = await updates.CheckForUpdatesAsync();
            if (info == null)
            {
                if (manual) tray.ShowBalloonTip(4000, "Ember", "You're on the latest version.", ToolTipIcon.Info);
                return;
            }
            await updates.DownloadUpdatesAsync(info);
            pendingUpdate = info;
            updateItem.Text = $"Restart to update to {info.TargetFullRelease.Version}";
            updateItem.Visible = true;
            tray.ShowBalloonTip(6000, "Ember update ready",
                $"Version {info.TargetFullRelease.Version} downloaded. Right-click the tray icon to restart and apply it.",
                ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            if (manual) tray.ShowBalloonTip(5000, "Ember", "Update check failed: " + ex.Message, ToolTipIcon.Warning);
        }
    }

    public MainForm(EventWaitHandle showEvent)
    {
        this.showEvent = showEvent;
        Text = "Ember";
        Icon = LoadIcon(SystemInformation.IconSize.Width);
        StartPosition = FormStartPosition.CenterScreen;
        Width = 1200; Height = 800;
        Controls.Add(web);

        Directory.CreateDirectory(PluginsDir);
        Directory.CreateDirectory(ThemesDir);
        SeedDefaults();
        RestoreWindowState();

        var menu = new ContextMenuStrip();
        menu.Items.Add("Show Ember", null, (_, _) => ShowWindow());
        menu.Items.Add("Reload (re-read plugins/themes)", null, async (_, _) => await ReloadAsync());
        menu.Items.Add("Open plugins folder", null, (_, _) => Process.Start("explorer.exe", PluginsDir));
        menu.Items.Add("Open themes folder", null, (_, _) => Process.Start("explorer.exe", ThemesDir));
        updateItem.Visible = false;
        updateItem.Click += (_, _) =>
        {
            if (pendingUpdate != null && updates != null)
            {
                reallyExit = true;
                updates.ApplyUpdatesAndRestart(pendingUpdate);
            }
        };
        menu.Items.Add(updateItem);
        menu.Items.Add("Check for updates", null, async (_, _) => await CheckForUpdatesAsync(manual: true));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => { reallyExit = true; Close(); });
        tray.Icon = LoadIcon(SystemInformation.SmallIconSize.Width);
        tray.Text = "Ember " + Application.ProductVersion.Split('+')[0];
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (_, _) => ShowWindow();
        tray.Visible = true;

        idleTimer.Tick += (_, _) => { idleTimer.Stop(); SetMemoryTarget(true); };
        trimTimer.Tick += async (_, _) => { trimTimer.Stop(); await FreeMemoryAsync(); };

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

        Load += async (_, _) => await InitWebViewAsync();
    }

    static Icon LoadIcon(int size)
    {
        using var s = typeof(MainForm).Assembly.GetManifestResourceStream("ember.ico");
        return s == null ? SystemIcons.Application : new Icon(s, new Size(size, size));
    }

    async Task InitWebViewAsync()
    {
        var options = new CoreWebView2EnvironmentOptions
        {
            AdditionalBrowserArguments =
                "--renderer-process-limit=2 " +
                "--disable-features=msSmartScreenProtection,Translate,msEdgeShoppingAssistant " +
                "--disable-background-networking --disable-component-update"
        };
        // Dev only: set EMBER_DEBUG_PORT=9333 to attach DevTools/CDP from outside.
        var dbg = Environment.GetEnvironmentVariable("EMBER_DEBUG_PORT");
        if (!string.IsNullOrEmpty(dbg) && int.TryParse(dbg, out _))
            options.AdditionalBrowserArguments += " --remote-debugging-port=" + dbg;

        var env = await CoreWebView2Environment.CreateAsync(null, DataDir, options);
        await web.EnsureCoreWebView2Async(env);
        var core = web.CoreWebView2;

        core.Settings.AreDevToolsEnabled = true;   // F12 for plugin development
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;

        bootstrapId = await core.AddScriptToExecuteOnDocumentCreatedAsync(BuildBootstrap());

        core.NewWindowRequested += (_, e) => { e.Handled = true; OpenExternal(e.Uri); };
        core.NavigationStarting += (_, e) =>
        {
            if (!IsDiscordHost(e.Uri)) { e.Cancel = true; OpenExternal(e.Uri); }
        };

        // Requests answered locally with an empty 204 (analytics, crash reports, user blocklist).
        foreach (var pattern in LoadBlocklist())
            core.AddWebResourceRequestedFilter(pattern, CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) =>
            e.Response = core.Environment.CreateWebResourceResponse(null, 204, "No Content", "");

        core.Navigate(StartUrl);

        // Update check runs in the background a little after startup so it never slows launch.
        _ = Task.Run(async () => { await Task.Delay(15_000); BeginInvoke(async () => await CheckForUpdatesAsync(manual: false)); });
    }

    async Task ReloadAsync()
    {
        var core = web.CoreWebView2;
        if (core == null) return;
        // Re-register the bootstrap so edited plugin/theme files are picked up.
        if (bootstrapId != null) core.RemoveScriptToExecuteOnDocumentCreated(bootstrapId);
        bootstrapId = await core.AddScriptToExecuteOnDocumentCreatedAsync(BuildBootstrap());
        core.Reload();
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

    // ---- injection ---------------------------------------------------------------------------

    static string BuildBootstrap()
    {
        var sb = new StringBuilder();
        sb.AppendLine("(() => {");
        sb.AppendLine("  if (window.__ember) return; window.__ember = { plugins: [] };");

        var css = new StringBuilder();
        foreach (var f in Directory.EnumerateFiles(ThemesDir, "*.css").OrderBy(x => x))
            css.AppendLine($"/* {Path.GetFileName(f)} */\n" + File.ReadAllText(f));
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

        foreach (var f in Directory.EnumerateFiles(PluginsDir, "*.js").OrderBy(x => x))
        {
            var name = Path.GetFileNameWithoutExtension(f);
            sb.AppendLine($"  try {{ (function(ember){{\n{File.ReadAllText(f)}\n}})(window.__ember); " +
                          $"window.__ember.plugins.push({Json(name)}); }} " +
                          $"catch (e) {{ console.error('[Ember] plugin {name} failed', e); }}");
        }
        sb.AppendLine("  console.log('[Ember] loaded plugins:', window.__ember.plugins);");
        sb.AppendLine("})();");
        return sb.ToString();
    }

    static string Json(string s) => JsonSerializer.Serialize(s);

    // ---- defaults ----------------------------------------------------------------------------

    static void SeedDefaults()
    {
        WriteIfMissing(Path.Combine(ThemesDir, "00-lite.css"), LiteCss);
        WriteIfMissing(Path.Combine(ThemesDir, "10-offscreen.css"), OffscreenCss);
        WriteIfMissing(Path.Combine(PluginsDir, "example-hello.js"), ExamplePlugin);
        WriteIfMissing(BlockFile, DefaultBlocklist);
    }

    static void WriteIfMissing(string path, string content)
    {
        if (!File.Exists(path)) File.WriteAllText(path, content);
    }

    static IEnumerable<string> LoadBlocklist() =>
        File.ReadAllLines(BlockFile).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#'));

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

    const string OffscreenCss = @"/* Don't lay out or paint messages that are scrolled out of view. Delete if scrolling feels off. */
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
            var s = JsonSerializer.Deserialize<WindowState_>(File.ReadAllText(StateFile));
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
            File.WriteAllText(StateFile, JsonSerializer.Serialize(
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

    protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); idleTimer.Start(); }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        idleTimer.Stop();
        SetMemoryTarget(false);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (WindowState == FormWindowState.Minimized) SetMemoryTarget(true);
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
        tray.Visible = false;
        base.OnFormClosing(e);
    }
}
