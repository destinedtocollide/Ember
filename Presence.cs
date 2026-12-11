using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Ember;

/// <summary>
/// Game activity detection in the spirit of arRPC: match running programs against Discord's public
/// "detectable applications" list and report the one you're playing to the page.
/// </summary>
sealed class PresenceService : IDisposable
{
    const string ListUrl = "https://discord.com/api/v9/applications/detectable";
    readonly System.Windows.Forms.Timer timer = new() { Interval = 15_000 };
    readonly Dictionary<string, (string Id, string Name)> byExe = new(StringComparer.OrdinalIgnoreCase);

    string? currentExe;
    long startedAt;

    /// <summary>Raised with an activity JSON object, or null to clear.</summary>
    public event Action<string?>? ActivityChanged;
    public string? Current { get; private set; }
    public int KnownPrograms => byExe.Count;

    public async Task StartAsync()
    {
        await LoadListAsync();
        timer.Tick += (_, _) => { if (Settings.Current.GameActivity) Scan(); else Clear(); };
        timer.Start();
        if (Settings.Current.GameActivity) Scan();
    }

    async Task LoadListAsync()
    {
        try
        {
            string json;
            var fresh = File.Exists(Paths.Detectable) && (DateTime.UtcNow - File.GetLastWriteTimeUtc(Paths.Detectable)) < TimeSpan.FromHours(24);
            if (fresh) json = await File.ReadAllTextAsync(Paths.Detectable);
            else
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
                json = await http.GetStringAsync(ListUrl);
                await File.WriteAllTextAsync(Paths.Detectable, json);
            }
            await Task.Run(() => Parse(json));      // ~8 MB of JSON: keep it off the UI thread
        }
        catch
        {
            // Offline or blocked: fall back to a stale copy if we have one.
            try { if (File.Exists(Paths.Detectable)) { var old = await File.ReadAllTextAsync(Paths.Detectable); await Task.Run(() => Parse(old)); } } catch { }
        }
    }

    void Parse(string json)
    {
        byExe.Clear();
        using var doc = JsonDocument.Parse(json);
        foreach (var app in doc.RootElement.EnumerateArray())
        {
            var id = app.GetProperty("id").GetString();
            var name = app.GetProperty("name").GetString();
            if (id == null || name == null || !app.TryGetProperty("executables", out var exes)) continue;
            foreach (var ex in exes.EnumerateArray())
            {
                if (ex.TryGetProperty("os", out var os) && os.GetString() != "win32") continue;
                if (ex.TryGetProperty("is_launcher", out var l) && l.ValueKind == JsonValueKind.True) continue;
                var exe = ex.GetProperty("name").GetString();
                if (string.IsNullOrEmpty(exe)) continue;
                exe = exe.TrimStart('>');
                var tail = exe[(exe.LastIndexOfAny(new[] { '/', '\\' }) + 1)..];
                if (tail.Length > 0) byExe.TryAdd(tail, (id, name));
            }
        }
    }

    void Scan()
    {
        if (byExe.Count == 0) return;
        string? found = null; DateTime? started = null;
        var procs = Process.GetProcesses();
        try
        {
            foreach (var p in procs)
            {
                var exe = p.ProcessName + ".exe";
                if (!byExe.ContainsKey(exe)) continue;
                DateTime? st = null;
                try { st = p.StartTime; } catch { }
                if (found == null || (st != null && (started == null || st < started))) { found = exe; started = st; }
            }
        }
        finally { foreach (var p in procs) p.Dispose(); }

        if (found == currentExe) return;
        currentExe = found;
        if (found == null) { Clear(); return; }
        startedAt = started != null ? new DateTimeOffset(started.Value.ToUniversalTime()).ToUnixTimeMilliseconds()
                                    : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var (id, name) = byExe[found];
        Current = JsonSerializer.Serialize(new
        {
            application_id = id, name, type = 0, flags = 0,
            timestamps = new { start = startedAt }
        });
        ActivityChanged?.Invoke(Current);
    }

    void Clear()
    {
        if (Current == null) return;
        Current = null; currentExe = null;
        ActivityChanged?.Invoke(null);
    }

    public void Dispose() { timer.Stop(); timer.Dispose(); }
}

/// <summary>System-wide key listener so push-to-talk keeps working while another app has focus.</summary>
sealed class PttHook : IDisposable
{
    const int WH_KEYBOARD_LL = 13, WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
    delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, HookProc fn, IntPtr mod, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string? name);

    readonly HookProc proc;
    IntPtr hook;
    bool down;

    /// <summary>Virtual-key code to watch, or 0 for none.</summary>
    public int Vk { get; set; }
    public Func<bool>? SkipWhen { get; set; }
    public event Action<bool>? Changed;

    public PttHook() { proc = Callback; }

    public void Start()
    {
        if (hook != IntPtr.Zero) return;
        hook = SetWindowsHookEx(WH_KEYBOARD_LL, proc, GetModuleHandle(null), 0);
    }

    IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && Vk != 0)
        {
            var vk = Marshal.ReadInt32(lParam);
            if (vk == Vk)
            {
                var msg = (int)wParam;
                var isDown = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
                var isUp = msg is WM_KEYUP or WM_SYSKEYUP;
                if (isDown && !down) { down = true; if (SkipWhen?.Invoke() != true) Changed?.Invoke(true); }
                else if (isUp && down) { down = false; if (SkipWhen?.Invoke() != true) Changed?.Invoke(false); }
            }
        }
        return CallNextHookEx(hook, code, wParam, lParam);
    }

    /// <summary>JS (as a string) that fires a real-looking key event inside the Discord page.</summary>
    public static string Script(string keyName, int vk, bool isDown)
    {
        var key = keyName.Length == 1 ? keyName.ToLowerInvariant() : keyName == "Space" ? " " : keyName == "Return" ? "Enter" : keyName;
        var code = keyName.Length == 1 && char.IsLetter(keyName[0]) ? "Key" + keyName.ToUpperInvariant()
                 : keyName.Length == 1 && char.IsDigit(keyName[0]) ? "Digit" + keyName
                 : keyName == "Return" ? "Enter" : keyName;
        return $"(()=>{{const ev=new KeyboardEvent('{(isDown ? "keydown" : "keyup")}',{{key:{JsonSerializer.Serialize(key)},code:{JsonSerializer.Serialize(code)},bubbles:true,cancelable:true}});" +
               $"Object.defineProperty(ev,'keyCode',{{get:()=>{vk}}});Object.defineProperty(ev,'which',{{get:()=>{vk}}});" +
               "(document.activeElement||document.body).dispatchEvent(ev);})()";
    }

    public void Dispose() { if (hook != IntPtr.Zero) { UnhookWindowsHookEx(hook); hook = IntPtr.Zero; } }
}
