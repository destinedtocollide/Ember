namespace Ember;

/// <summary>Developer-only: renders Ember's own windows with awkward text to PNG files (EMBER_DEBUG_SHOTS=folder).</summary>
static class DevShots
{
    public static void Run(string dir)
    {
        Directory.CreateDirectory(dir);
        var tag = Environment.GetEnvironmentVariable("EMBER_DEBUG_DPI") ?? "native";

        // ---- toasts ----
        var longWord = new string('A', 220);
        var cases = new (string Title, string Body)[]
        {
            ("laced", "hi"),
            ("laced", "i changed the decorations on the site, tell me if u recognize them"),
            ("Collide (#general-chat-and-memes-and-off-topic-discussion, Some Very Long Server Name Here)", "short message"),
            ("laced", string.Join(" ", Enumerable.Repeat("This message just keeps going and going with plenty of words to wrap.", 8))),
            ("laced", longWord),
            ("laced", "check this https://example.com/" + new string('x', 150)),
            ("laced", "line one\n\n\nline two\nline three\nline four\nline five"),
            ("🔥 Collide", "こんにちは 🎉 مرحبا بالعالم — émoji & ünïcödé ✔"),
            ("laced", ""),
            ("", "message with no sender name"),
        };
        var toastBitmaps = cases.Select(c => Toast.Preview(c.Title, c.Body)).ToList();
        toastBitmaps.Add(Toast.Preview("laced (#general, Collide)", "i changed the decorations on the site"));
        toastBitmaps.Add(Toast.Preview("laced (#general-chat-and-memes-and-off-topic, A Very Long Server Name Indeed)", "third message in a row", 3));
        toastBitmaps.Add(Toast.Preview("laced", "direct message grouped", 12));
        Stack(toastBitmaps, Path.Combine(dir, $"toasts-{tag}.png"));

        // ---- tray menu (normal and with a long update row) ----
        var menus = new List<Bitmap>();
        foreach (var upd in new string?[] { null, "1.10.234-beta.7" })
        {
            using var m = new TrayMenu("1.1.0", upd, false, new TrayActions(() => { }, () => { }, () => { }, _ => { }, () => { }, upd != null ? () => { } : null, () => { }),
                upd == null ? "3 unread" : null);
            menus.Add(m.Snap());
        }
        Side(menus, Path.Combine(dir, $"menu-{tag}.png"));

        // ---- slim title bar: normal, hover each button, long note, narrow ----
        Stack(new List<Bitmap>
        {
            TitleBar.Preview(Ui.S(900), "3 unread", -1), TitleBar.Preview(Ui.S(900), "", 0), TitleBar.Preview(Ui.S(900), "3 unread", 1),
            TitleBar.Preview(Ui.S(900), "99+ unread", 2), TitleBar.Preview(Ui.S(900), "", 1, maximized: true), TitleBar.Preview(Ui.S(300), "99+ unread", -1)
        }, Path.Combine(dir, $"titlebar-{tag}.png"));

        // ---- settings, with a hostile status message ----
        using var s = new SettingsForm(_ => { }, () => { }, "1.1.0");
        s.DevStatus("Couldn't add it: The SSL connection could not be established, see inner exception. Authentication failed because the remote party sent a TLS alert: 'ProtocolVersion'.");
        Side(s.SnapAll(), Path.Combine(dir, $"settings-{tag}.png"));

        // ---- the real Save path (run against a backed-up settings.json) ----
        if (Environment.GetEnvironmentVariable("EMBER_DEBUG_SAVETEST") == "1")
        {
            int applied = 0, reloads = 0;
            using var t = new SettingsForm(reload => { applied++; if (reload) reloads++; }, () => { }, "1.1.0");
            File.WriteAllText(Path.Combine(dir, "savetest.txt"), t.DevSaveTest(() => $"applied={applied} reloads={reloads}"));
        }
    }

    static void Stack(List<Bitmap> bmps, string path)
    {
        int w = bmps.Max(b => b.Width) + 20, h = bmps.Sum(b => b.Height + 10) + 10;
        using var sheet = new Bitmap(w, h);
        using (var g = Graphics.FromImage(sheet))
        {
            g.Clear(Color.FromArgb(90, 90, 100));
            int y = 10;
            foreach (var b in bmps) { g.DrawImage(b, 10, y); y += b.Height + 10; b.Dispose(); }
        }
        sheet.Save(path);
    }

    static void Side(List<Bitmap> bmps, string path)
    {
        int w = bmps.Sum(b => b.Width + 10) + 10, h = bmps.Max(b => b.Height) + 20;
        using var sheet = new Bitmap(w, h);
        using (var g = Graphics.FromImage(sheet))
        {
            g.Clear(Color.FromArgb(90, 90, 100));
            int x = 10;
            foreach (var b in bmps) { g.DrawImage(b, x, 10); x += b.Width + 10; b.Dispose(); }
        }
        sheet.Save(path);
    }
}
