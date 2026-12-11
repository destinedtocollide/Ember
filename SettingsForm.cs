using System.Diagnostics;

namespace Ember;

/// <summary>
/// Settings in a Discord-style window: a sidebar of four pages, each setting explained in plain words.
/// Coloured from the Discord theme, laid out by measuring text so nothing clips at any display scale.
/// </summary>
sealed class SettingsForm : Form
{
    readonly Action<bool> onApplied;
    readonly Action checkUpdates;
    readonly TextBox searchBox = new() { BorderStyle = BorderStyle.FixedSingle, PlaceholderText = "Search settings", MaxLength = 40 };
    readonly Label noMatch = new() { AutoSize = true, Tag = "muted", Text = "No settings match your search.", Visible = false };
    readonly List<(Control C, string Text, int Page)> index = new();
    readonly string version;
    readonly int navW = Ui.S(200), contentW = Ui.S(500);

    readonly Panel nav = new(), footer = new(), host = new();
    readonly List<(NavItem Item, Control Page)> pages = new();
    readonly Label status = new() { AutoSize = true, Tag = "muted" };
    readonly FlatButton saveBtn = new("Apply (reloads Discord)", primary: true), closeBtn = new("Close");

    // General
    readonly Segmented startSeg = new("Manual", "Automatic");
    readonly ToggleSwitch gameToggle = new(), toastToggle = new(), slimToggle = new();
    // Appearance
    readonly Segmented titleSeg = new("Auto", "Custom");
    readonly TextBox titleColor = new() { BorderStyle = BorderStyle.FixedSingle, PlaceholderText = "#1e1f22", MaxLength = 7 };
    readonly Panel swatch = new() { Size = new Size(Ui.S(26), Ui.S(26)) };
    readonly Label colourError = new() { AutoSize = true, Tag = "danger", Text = "Use a colour like #1e1f22" , Visible = false };
    readonly FlowLayoutPanel customColour = new() { AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, Ui.S(6)) };
    readonly ToggleList themeList = new("No themes yet. Add one below, or drop a .css file in the themes folder.");
    readonly TextBox themeUrl = new() { BorderStyle = BorderStyle.FixedSingle, PlaceholderText = "https://…/theme.css" };
    readonly Label importStatus = new() { AutoSize = true, Tag = "muted" };
    // Voice
    readonly FlatButton pttBtn = new("Set key…");
    readonly FlatButton pttClear = new("Clear");
    // Plugins
    readonly ToggleList pluginList = new("No plugins yet. Drop a .js file in the plugins folder.");

    readonly List<Control> allTextBoxes = new();
    string pttKey;
    bool dirty, loading = true;
    Font fTitle = Ui.Font("Segoe UI Semibold", 16f), fSection = Ui.Font("Segoe UI Semibold", 11f),
         fRow = Ui.Font("Segoe UI Semibold", 10f), fBody = Ui.Font("Segoe UI", 9.5f);

    public SettingsForm(Action<bool> onApplied, Action checkUpdates, string version)
    {
        this.onApplied = onApplied; this.checkUpdates = checkUpdates; this.version = version;
        Text = "Ember settings";
        Icon = Assets.Load(32);
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen; AutoScaleMode = AutoScaleMode.None;
        Font = fBody;
        ClientSize = new Size(navW + contentW + Ui.S(28) * 2 + Ui.S(26), Ui.S(580));

        var s = Settings.Current;
        pttKey = s.PushToTalkKey;
        foreach (var f in Directory.EnumerateFiles(Paths.Plugins, "*.js").OrderBy(x => x)) pluginList.Add(Path.GetFileName(f), !s.DisabledPlugins.Contains(Path.GetFileName(f), StringComparer.OrdinalIgnoreCase));
        foreach (var f in Directory.EnumerateFiles(Paths.Themes, "*.css").OrderBy(x => x)) themeList.Add(Path.GetFileName(f), !s.DisabledThemes.Contains(Path.GetFileName(f), StringComparer.OrdinalIgnoreCase));
        pluginList.Done(); themeList.Done();
        startSeg.Selected = s.StartWithWindows ? 1 : 0;
        gameToggle.Checked = s.GameActivity;
        toastToggle.Checked = s.ShowToasts;
        slimToggle.Checked = !s.NativeTitleBar;
        var custom = Settings.TryParseColor(s.TitleBarColor, out _);
        titleSeg.Selected = custom ? 1 : 0;
        titleColor.Text = custom ? s.TitleBarColor : "";

        BuildPages();
        BuildIndex();
        BuildChrome();
        Select(0);
        Theme();
        UpdatePtt();
        UpdateCustomColour();
        loading = false;
        UpdateFooter();
        Palette.Changed += OnPalette;
    }

    // ---- structure ----

    void BuildChrome()
    {
        // The three regions are added fill-first so docking leaves the footer full width and the sidebar full height.
        host.Dock = DockStyle.Fill;
        foreach (var (_, page) in pages) host.Controls.Add(page);

        nav.Dock = DockStyle.Left; nav.Width = navW;
        var header = new Panel { Dock = DockStyle.Top, Height = Ui.S(86) };
        header.Paint += (_, e) =>
        {
            int ic = Ui.S(34);
            using var ico = Assets.Load(ic);
            e.Graphics.DrawIcon(ico, new Rectangle(Ui.S(20), Ui.S(26), ic, ic));
            using var f = Ui.Font("Segoe UI Semibold", 12f); using var f2 = Ui.Font("Segoe UI", 9f);
            Ui.Line(e.Graphics, "Ember", f, Palette.Fg, new Rectangle(Ui.S(62), Ui.S(24), navW - Ui.S(70), Ui.S(22)));
            Ui.Line(e.Graphics, "Settings", f2, Palette.Muted, new Rectangle(Ui.S(62), Ui.S(46), navW - Ui.S(70), Ui.S(18)));
        };
        header.Tag = "navheader";
        // Items are added bottom-up because Dock=Top stacks the last-added control first.
        for (int i = pages.Count - 1; i >= 0; i--) { pages[i].Item.Dock = DockStyle.Top; nav.Controls.Add(pages[i].Item); }
        nav.Controls.Add(header);

        // Search box sits at the bottom of the sidebar.
        var searchHost = new Panel { Dock = DockStyle.Bottom, Height = Ui.S(74), Tag = "navheader" };
        var searchCap = new Label { Text = "Search settings", AutoSize = true, Tag = "muted", Location = new Point(Ui.S(18), Ui.S(10)) };
        searchBox.Width = navW - Ui.S(32); searchBox.Location = new Point(Ui.S(16), Ui.S(34));
        searchHost.Controls.Add(searchCap);
        searchBox.TextChanged += (_, _) => ApplySearch();
        searchHost.Controls.Add(searchBox);
        nav.Controls.Add(searchHost);

        footer.Dock = DockStyle.Bottom; footer.Height = Ui.S(66);
        footer.Controls.Add(status); footer.Controls.Add(saveBtn); footer.Controls.Add(closeBtn);
        footer.Resize += (_, _) => LayoutFooter();
        saveBtn.Click += (_, _) => Save();
        closeBtn.Click += (_, _) => Close();
        footer.Paint += (_, e) => { using var p = new Pen(Palette.Border); e.Graphics.DrawLine(p, 0, 0, footer.Width, 0); };

        host.Controls.Add(noMatch); noMatch.Margin = new Padding(0);
        Controls.Add(host); Controls.Add(nav); Controls.Add(footer);
        LayoutFooter();
    }

    void LayoutFooter()
    {
        int m = Ui.S(24);
        closeBtn.Location = new Point(footer.Width - m - closeBtn.Width, (footer.Height - closeBtn.Height) / 2);
        saveBtn.Location = new Point(closeBtn.Left - Ui.S(10) - saveBtn.Width, closeBtn.Top);
        status.Location = new Point(navW + Ui.S(28), (footer.Height - status.Height) / 2);
    }

    void Select(int index)
    {
        for (int i = 0; i < pages.Count; i++)
        {
            pages[i].Item.Selected = i == index; pages[i].Item.Invalidate();
            pages[i].Page.Visible = i == index;
        }
    }

    // ---- pages ----

    FlowLayoutPanel NewPage(string title, string name)
    {
        var p = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true,
            Padding = new Padding(Ui.S(28), Ui.S(24), Ui.S(12), Ui.S(16)), Visible = false
        };
        p.Controls.Add(new Label { Text = title, Font = fTitle, AutoSize = true, Margin = new Padding(0, 0, 0, Ui.S(10)) });
        var item = new NavItem(name);
        item.Click += (_, _) => Select(pages.FindIndex(x => x.Item == item));
        pages.Add((item, p));
        Ui.DarkScroll(p);
        return p;
    }

    Label Text_(string text, bool muted = true, int bottom = 8) => new()
    {
        Text = text, AutoSize = true, UseMnemonic = false, MaximumSize = new Size(contentW, 0), Font = fBody, Tag = muted ? "muted" : null,
        Margin = new Padding(0, 0, 0, Ui.S(bottom))
    };

    Label Section(string text) => new() { Text = text, Font = fSection, AutoSize = true, Margin = new Padding(0, Ui.S(16), 0, Ui.S(4)) };

    Control Divider() => new Panel { Height = 1, Width = contentW, Tag = "divider", Margin = new Padding(0, Ui.S(4), 0, Ui.S(4)) };

    /// <summary>A setting: bold name and a plain-language explanation on the left, the control on the right.</summary>
    Control Row(string title, string desc, Control right)
    {
        var t = new TableLayoutPanel
        {
            AutoSize = true, ColumnCount = 2, Margin = new Padding(0, Ui.S(8), 0, Ui.S(8)),
            MinimumSize = new Size(contentW, 0), MaximumSize = new Size(contentW, 0)
        };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        // Name and control share the top line; the explanation runs the full width underneath.
        int titleW = contentW - Math.Max(right.PreferredSize.Width, right.Width) - Ui.S(20);
        var name = new Label { Text = title, Font = fRow, AutoSize = true, UseMnemonic = false, MaximumSize = new Size(titleW, 0), Anchor = AnchorStyles.Left, Margin = new Padding(0) };
        var explain = new Label { Text = desc, Font = fBody, AutoSize = true, UseMnemonic = false, MaximumSize = new Size(contentW, 0), Tag = "muted", Margin = new Padding(0, Ui.S(4), 0, 0) };
        right.Margin = new Padding(Ui.S(12), 0, 0, 0); right.Anchor = AnchorStyles.Right;
        t.Controls.Add(name, 0, 0); t.Controls.Add(right, 1, 0);
        t.Controls.Add(explain, 0, 1); t.SetColumnSpan(explain, 2);
        return t;
    }

    void BuildPages()
    {
        // ---------- General ----------
        var general = NewPage("General", "General");
        general.Controls.Add(Row("Start Ember with Windows",
            "Manual: you open Ember yourself. Automatic: Ember starts hidden in the tray when you sign in, so Discord is already connected.", startSeg));
        general.Controls.Add(Divider());
        general.Controls.Add(Row("Show the game I'm playing",
            "When Ember recognises a game running on this PC, friends see \"Playing …\" on your profile.", gameToggle));
        general.Controls.Add(Divider());
        general.Controls.Add(Row("Message pop-ups",
            "Show a small card in the corner when you get a message while Ember isn't in front. Several messages from one place are combined.", toastToggle));
        general.Controls.Add(Divider());
        var check = new FlatButton("Check now");
        check.Click += (_, _) => { checkUpdates(); status.Text = "Checking for updates…"; LayoutFooter(); };
        general.Controls.Add(Row($"Ember {version}",
            "Updates download quietly in the background and install when you restart Ember.", check));

        // ---------- Appearance ----------
        var look = NewPage("Appearance", "Appearance");
        look.Controls.Add(Row("Window title bar",
            "Auto copies the colour of your Discord theme, so it always matches. Custom lets you pick one yourself.", titleSeg));
        customColour.Margin = new Padding(0, 0, 0, Ui.S(4));
        titleColor.Width = Ui.S(110); titleColor.Margin = new Padding(0, Ui.S(3), Ui.S(8), 0);
        swatch.Margin = new Padding(0, 0, Ui.S(10), 0);
        colourError.Margin = new Padding(0, Ui.S(6), 0, 0);
        customColour.Controls.Add(titleColor); customColour.Controls.Add(swatch); customColour.Controls.Add(colourError);
        look.Controls.Add(customColour);
        look.Controls.Add(Divider());
        look.Controls.Add(Row("Slim title bar",
            "Replaces the Windows title bar with a thinner one that blends into Discord. Switch off to go back to the standard Windows bar. Takes effect the next time Ember starts.", slimToggle));
        look.Controls.Add(Divider());
        look.Controls.Add(Section("Themes"));
        look.Controls.Add(Text_("Themes are .css files that restyle Discord. Switch them on or off here."));
        themeList.Size = new Size(contentW, Ui.S(110)); themeList.Margin = new Padding(0, 0, 0, Ui.S(10));
        look.Controls.Add(themeList);

        var addRow = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, MinimumSize = new Size(contentW, 0), MaximumSize = new Size(contentW, 0), Margin = new Padding(0) };
        addRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); addRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        themeUrl.Dock = DockStyle.Fill; themeUrl.Margin = new Padding(0, Ui.S(5), Ui.S(8), 0);
        var add = new FlatButton("Add theme"); add.Click += async (_, _) => await ImportThemeAsync();
        addRow.Controls.Add(themeUrl, 0, 0); addRow.Controls.Add(add, 1, 0);
        look.Controls.Add(Text_("Add a theme from a link", muted: false, bottom: 4));
        look.Controls.Add(addRow);
        importStatus.MaximumSize = new Size(contentW, 0); importStatus.Margin = new Padding(0, Ui.S(6), 0, 0);
        look.Controls.Add(importStatus);
        var openThemes = new FlatButton("Open themes folder"); openThemes.Margin = new Padding(0, Ui.S(12), 0, 0);
        openThemes.Click += (_, _) => Process.Start("explorer.exe", Paths.Themes);
        look.Controls.Add(openThemes);

        // ---------- Voice ----------
        var voice = NewPage("Voice", "Voice");
        var keyBox = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        pttBtn.Margin = new Padding(0, 0, Ui.S(8), 0); pttClear.Margin = new Padding(0);
        pttBtn.Click += (_, _) => { var k = KeyCapture.Ask(this); if (k != null) { pttKey = k; UpdatePtt(); Dirty(); } };
        pttClear.Click += (_, _) => { pttKey = ""; UpdatePtt(); Dirty(); };
        keyBox.Controls.Add(pttBtn); keyBox.Controls.Add(pttClear);
        voice.Controls.Add(Row("Push-to-talk key",
            "Hold this key to talk, even while another app is in front. Also set the same key under Discord's Voice & Video settings.", keyBox));

        // ---------- Plugins ----------
        var plug = NewPage("Plugins", "Plugins");
        plug.Controls.Add(Text_("Plugins are small .js scripts that add features to Discord. Only use plugins you trust, because they run inside Discord."));
        pluginList.Size = new Size(contentW, Ui.S(230)); pluginList.Margin = new Padding(0, 0, 0, Ui.S(10));
        plug.Controls.Add(pluginList);
        var openPlugins = new FlatButton("Open plugins folder");
        openPlugins.Click += (_, _) => Process.Start("explorer.exe", Paths.Plugins);
        plug.Controls.Add(openPlugins);

        // ---------- change tracking ----------
        // Simple settings take effect the moment you change them. Plugins and themes need Discord to
        // reload, so those wait for the Apply button (reloading mid-call would drop voice).
        startSeg.Changed += Dirty; gameToggle.CheckedChanged += Dirty; toastToggle.CheckedChanged += Dirty; slimToggle.CheckedChanged += Dirty; titleSeg.Changed += () => { UpdateCustomColour(); Dirty(); };
        pluginList.Changed += ContentDirty; themeList.Changed += ContentDirty;
        titleColor.TextChanged += (_, _) => { UpdateCustomColour(); Dirty(); };
    }

    // ---- behaviour ----

    /// <summary>A simple setting changed: save and apply right away, without reloading Discord.</summary>
    void Dirty()
    {
        if (loading) return;
        var custom = titleSeg.Selected == 1;
        var hex = titleColor.Text.Trim();
        var s = Settings.Current;
        s.GameActivity = gameToggle.Checked;
        s.ShowToasts = toastToggle.Checked;
        s.NativeTitleBar = !slimToggle.Checked;
        s.StartWithWindows = startSeg.Selected == 1;
        s.PushToTalkKey = pttKey;
        if (!custom) s.TitleBarColor = "";
        else if (Settings.TryParseColor(hex, out _)) s.TitleBarColor = hex.StartsWith('#') ? hex : "#" + hex;
        // else: still typing a colour; keep the previous one until it is valid
        s.Save();
        onApplied(false);
        Flash("Saved");
    }

    /// <summary>A plugin or theme changed: needs an explicit Apply because Discord must reload.</summary>
    void ContentDirty() { if (loading) return; dirty = true; UpdateFooter(); }

    readonly System.Windows.Forms.Timer flashTimer = new() { Interval = 1800 };
    void Flash(string text)
    {
        status.Text = text; LayoutFooter();
        flashTimer.Stop(); flashTimer.Tick -= ClearFlash; flashTimer.Tick += ClearFlash; flashTimer.Start();
    }
    void ClearFlash(object? s, EventArgs e) { flashTimer.Stop(); if (!dirty) { status.Text = ""; LayoutFooter(); } }

    void UpdateFooter()
    {
        saveBtn.Visible = dirty;
        if (dirty) status.Text = "Not applied yet";
        LayoutFooter();
    }

    // ---- search ----

    static string TextOf(Control c)
    {
        var sb = new System.Text.StringBuilder();
        void Walk(Control x) { if (x is Label or FlatButton or Segmented or CheckBox) sb.Append(x.Text).Append(' '); foreach (Control k in x.Controls) Walk(k); }
        Walk(c);
        return sb.ToString().ToLowerInvariant();
    }

    void BuildIndex()
    {
        for (int p = 0; p < pages.Count; p++)
        {
            var kids = pages[p].Page.Controls.Cast<Control>().ToList();
            for (int i = 1; i < kids.Count; i++)       // child 0 is the page title
                index.Add((kids[i], (kids[i].Tag as string) == "divider" ? "" : TextOf(kids[i]), p));
        }
        // Words people might type that are not literally on screen.
        void Alias(string anchor, string words) { for (int i = 0; i < index.Count; i++) if (index[i].Text.Contains(anchor)) index[i] = (index[i].C, index[i].Text + " " + words, index[i].Page); }
        Alias("start ember with windows", "startup boot login autostart launch");
        Alias("show the game", "activity status rich presence playing");
        Alias("message pop-ups", "notifications toast alerts banner");
        Alias("push-to-talk", "ptt mic microphone keybind hotkey");
        Alias("window title bar", "colour color theme header");
        Alias("slim title bar", "frame caption native windows custom minimize maximize close");
    }

    void ApplySearch()
    {
        var q = searchBox.Text.Trim().ToLowerInvariant();
        var matches = new HashSet<int>();
        foreach (var (c, text, page) in index)
        {
            bool isDivider = text.Length == 0;
            bool show = q.Length == 0 ? true : (!isDivider && text.Contains(q));
            c.Visible = show;
            if (q.Length > 0 && show) matches.Add(page);
        }
        UpdateCustomColour();          // the colour box also follows Auto/Custom
        noMatch.Visible = q.Length > 0 && matches.Count == 0;
        // Jump to the first page with a match if the current one has none.
        if (matches.Count > 0 && !matches.Contains(CurrentPage())) Select(matches.Min());
        // Hide pages' own titles' clutter: nothing else to do; the page title stays as context.
        if (noMatch.Visible) { noMatch.Location = new Point(navW + Ui.S(28), Ui.S(70)); noMatch.BringToFront(); }
    }

    int CurrentPage() { for (int i = 0; i < pages.Count; i++) if (pages[i].Page.Visible) return i; return 0; }

    void UpdatePtt() => pttBtn.Text = pttKey.Length == 0 ? "Set key…" : pttKey;

    void UpdateCustomColour()
    {
        bool custom = titleSeg.Selected == 1;
        customColour.Visible = custom;
        var txt = titleColor.Text.Trim();
        bool ok = Settings.TryParseColor(txt, out var c);
        swatch.BackColor = ok ? c : Palette.Surface;
        colourError.Visible = custom && txt.Length > 0 && !ok;
    }

    async Task ImportThemeAsync()
    {
        var url = themeUrl.Text.Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps)
        { importStatus.Text = "Paste a full link that starts with https:// and ends in .css"; return; }
        try
        {
            importStatus.Text = "Downloading…";
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            var css = await http.GetStringAsync(u);
            if (css.Length > 2_000_000) throw new InvalidOperationException("The file is larger than 2 MB.");
            var name = Path.GetFileNameWithoutExtension(u.AbsolutePath);
            name = new string(name.Where(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_').Take(60).ToArray());
            if (name.Length == 0) name = "theme";
            var file = Path.Combine(Paths.Themes, "50-" + name + ".css");
            await File.WriteAllTextAsync(file, css);
            if (!themeList.Contains(Path.GetFileName(file))) themeList.Add(Path.GetFileName(file), true);
            importStatus.Text = $"Added {Path.GetFileName(file)}. Press Apply to use it.";
            themeUrl.Clear();
            ContentDirty();
        }
        catch (Exception ex) { importStatus.Text = "Couldn't add it: " + ex.Message; }
    }

    /// <summary>Apply the plugin/theme choices. This is the only thing that reloads Discord.</summary>
    void Save()
    {
        var s = Settings.Current;
        s.DisabledPlugins = pluginList.OffNames();
        s.DisabledThemes = themeList.OffNames();
        s.Save();
        onApplied(true);
        dirty = false; saveBtn.Visible = false; Flash("Applied");
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (dirty && e.CloseReason == CloseReason.UserClosing &&
            MessageBox.Show(this, "You changed plugins or themes but haven't applied them. Close without applying?", "Ember", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            e.Cancel = true;
        base.OnFormClosing(e);
    }

    // ---- colours ----

    void OnPalette() { if (!IsDisposed) BeginInvoke(Theme); }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        Palette.Changed -= OnPalette;
        fTitle.Dispose(); fSection.Dispose(); fRow.Dispose(); fBody.Dispose();
        base.OnFormClosed(e);
    }

    void Theme()
    {
        BackColor = Palette.Bg; ForeColor = Palette.Fg;
        nav.BackColor = Palette.Surface; footer.BackColor = Palette.Surface; host.BackColor = Palette.Bg;
        Recolor(this);
        searchBox.BackColor = Palette.Bg;
        UpdateCustomColour();
        pluginList.Recolor(); themeList.Recolor();
        Invalidate(true);
        Dwm.Tint(this, Palette.Bg);
    }

    void Recolor(Control parent)
    {
        foreach (Control c in parent.Controls)
        {
            switch (c)
            {
                case ToggleList: break;
                case TextBox t: t.BackColor = Palette.Surface; t.ForeColor = Palette.Fg; break;
                case Label l:
                    l.BackColor = Color.Transparent;
                    l.ForeColor = (l.Tag as string) switch { "muted" => Palette.Muted, "danger" => Color.FromArgb(242, 63, 66), _ => Palette.Fg };
                    break;
                case Panel p when (p.Tag as string) == "divider": p.BackColor = Palette.Border; break;
                case FlatButton or NavItem or Segmented or ToggleSwitch: c.Invalidate(); break;
                default:
                    if (c is FlowLayoutPanel or TableLayoutPanel or Panel)
                    {
                        c.BackColor = parent == nav || c == nav ? Palette.Surface : c == footer ? Palette.Surface : Palette.Bg;
                        if ((c.Tag as string) == "navheader") c.BackColor = Palette.Surface;
                        Recolor(c);
                    }
                    break;
            }
        }
    }

    // ---- developer snapshots ----

    internal List<Bitmap> SnapAll()
    {
        StartPosition = FormStartPosition.Manual; Location = new Point(-20000, -20000);
        Show(); Application.DoEvents();
        var list = new List<Bitmap>();
        for (int i = 0; i < pages.Count; i++)
        {
            Select(i); Application.DoEvents();
            if (i == 1) { titleSeg.Selected = 1; titleColor.Text = "#12ab"; dirty = true; UpdateFooter(); Application.DoEvents(); }
            var bmp = new Bitmap(Width, Height);
            DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
            list.Add(bmp);
        }
        Hide();
        return list;
    }

    internal void DevStatus(string s) => importStatus.Text = s;

    /// <summary>Developer-only: flips settings through the real Save path and reports what happened.</summary>
    internal string DevSaveTest(Func<string> counts)
    {
        var s = Settings.Current;
        var lines = new List<string>();
        Show(); Application.DoEvents();
        bool game0 = s.GameActivity;
        // simple settings apply instantly and never reload
        gameToggle.Checked = !game0; startSeg.Selected = 1; pttKey = "F24"; titleSeg.Selected = 1; titleColor.Text = "zzz"; Dirty();
        lines.Add($"instant save, bad colour held back: {counts()}, game={s.GameActivity} (was {game0}), autostart={s.StartWithWindows}, ptt={s.PushToTalkKey}, titleBar='{s.TitleBarColor}', error shown={colourError.Visible}, apply button visible={saveBtn.Visible}");
        titleColor.Text = "102030";
        lines.Add($"valid colour: {counts()}, titleBar='{s.TitleBarColor}'");
        var file = File.ReadAllText(Paths.SettingsFile);
        lines.Add("settings.json has F24 + #102030: " + (file.Contains("F24") && file.Contains("#102030")));
        titleSeg.Selected = 0; Dirty();
        lines.Add($"back to Auto: titleBar='{s.TitleBarColor}'");
        // plugin/theme changes wait for Apply, then reload once
        var before = string.Join(",", s.DisabledPlugins);
        ContentDirty();
        lines.Add($"after plugin change: apply button visible={saveBtn.Visible}, stored list unchanged={before == string.Join(",", s.DisabledPlugins)}, {counts()}");
        Save();
        lines.Add($"after Apply: apply button visible={saveBtn.Visible}, {counts()}");
        // search
        searchBox.Text = "ptt"; Application.DoEvents();
        lines.Add($"search 'ptt': page={pages[CurrentPage()].Item.Text}, matching rows visible={index.Count(x => x.Page == 2 && x.C.Visible)}");
        searchBox.Text = "startup"; Application.DoEvents();
        lines.Add($"search 'startup': page={pages[CurrentPage()].Item.Text}");
        searchBox.Text = "zzzqq"; Application.DoEvents();
        lines.Add($"search nonsense: 'no match' shown={noMatch.Visible}");
        searchBox.Text = ""; Application.DoEvents();
        lines.Add($"cleared: all rows visible={index.Where(x => x.Page == CurrentPage() && x.Text.Length > 0 && x.C != customColour).All(x => x.C.Visible)} (current page)");
        Select(0); Application.DoEvents();
        searchBox.Text = "notif"; Application.DoEvents();
        lines.Add($"search 'notif' (alias): page={pages[CurrentPage()].Item.Text}, pop-ups row visible={index.Any(x => x.Text.Contains("message pop-ups") && x.C.Visible)}");
        searchBox.Text = "";
        Hide();
        return string.Join(Environment.NewLine, lines);
    }
}

/// <summary>Tiny "press a key" dialog.</summary>
static class KeyCapture
{
    public static string? Ask(IWin32Window owner)
    {
        string? result = null;
        using var f = new Form
        {
            Text = "Set push-to-talk key", FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
            KeyPreview = true, MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, AutoScaleMode = AutoScaleMode.None,
            BackColor = Palette.Bg, ForeColor = Palette.Fg, Font = Ui.Font("Segoe UI", 10f),
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(Ui.S(24))
        };
        f.Controls.Add(new Label
        {
            Text = "Press the key you want to use.\nEsc to cancel.", AutoSize = true,
            MaximumSize = new Size(Ui.S(320), 0), MinimumSize = new Size(Ui.S(280), Ui.S(50))
        });
        f.KeyDown += (_, e) =>
        {
            e.SuppressKeyPress = true; e.Handled = true;
            if (e.KeyCode == Keys.Escape) { f.Close(); return; }
            if (e.KeyCode is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin) return;
            result = e.KeyCode.ToString(); f.Close();
        };
        f.HandleCreated += (_, _) => Dwm.Tint(f, Palette.Bg);
        f.ShowDialog(owner);
        return result;
    }
}
