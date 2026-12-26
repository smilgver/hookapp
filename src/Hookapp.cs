// Hookapp. One program, three modes:
//   (no arguments)  the settings window
//   --hook          run by Claude Code on each event; decides whether to play
//   --play          plays one sound in the background, then exits
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;

[assembly: AssemblyTitle("Hookapp")]
[assembly: AssemblyProduct("Hookapp")]

class Rule { public bool On = true; public string Sound; }

class ResponseRule : Rule { public bool AtStart = false; }

class Config {
    public ResponseRule Response = new ResponseRule { Sound = @"C:\Windows\Media\Windows Balloon.wav" };
    public Rule Final = new Rule { Sound = @"C:\Windows\Media\Windows Ding.wav" };
    public Rule Permission = new Rule { Sound = @"C:\Windows\Media\Windows Notify.wav" };
    public Rule Failed = new Rule { Sound = @"C:\Windows\Media\chord.wav" };
    public int Volume = 100;
    public string AddTo = null; // the folder a sound was last added to
    public bool CutLong = false; // stop every sound after 10 seconds

    // Everything lives beside the program, so the window and the hook always see the same files.
    public static readonly string Exe = Assembly.GetExecutingAssembly().Location;
    public static readonly string Dir = Path.GetDirectoryName(Exe);
    public static readonly string Sounds = Path.Combine(Dir, "sounds");
    public static readonly string State = Path.Combine(Dir, "state");
    static readonly string FilePath = Path.Combine(Dir, "settings.json");

    public Rule[] Rules() { return new[] { Response, Final, Permission, Failed }; }
    public static Config Load() {
        try {
            Config c = new JavaScriptSerializer().Deserialize<Config>(File.ReadAllText(FilePath));
            if (c != null && c.Rules().All(r => r != null)) return c;
        } catch (Exception) { }
        return new Config();
    }
    public void Save() { Files.WriteSafely(FilePath, Json.Pretty(new JavaScriptSerializer().Deserialize<object>(new JavaScriptSerializer().Serialize(this)))); }
}

static class Files {
    // Write to a temporary file first, so a crash can't leave a half-written file.
    public static void WriteSafely(string path, string text) {
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, text, new UTF8Encoding(false));
        if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
    }
}

static class Json {
    public static string Pretty(object o) { var sb = new StringBuilder(); Write(sb, o, ""); return sb.Append("\n").ToString(); }
    static string Str(string s) {
        var sb = new StringBuilder("\"");
        foreach (char ch in s) {
            if (ch == '"' || ch == '\\') sb.Append('\\').Append(ch);
            else if (ch == '\n') sb.Append("\\n");
            else if (ch == '\r') sb.Append("\\r");
            else if (ch == '\t') sb.Append("\\t");
            else if (ch < ' ') sb.Append("\\u" + ((int)ch).ToString("x4"));
            else sb.Append(ch);
        }
        return sb.Append('"').ToString();
    }
    static void Write(StringBuilder sb, object o, string pad) {
        string inner = pad + "  ";
        var d = o as IDictionary<string, object>;
        if (d != null) {
            if (d.Count == 0) { sb.Append("{}"); return; }
            sb.Append("{"); int i = 0;
            foreach (var kv in d) { sb.Append(i++ > 0 ? ",\n" : "\n").Append(inner).Append(Str(kv.Key)).Append(": "); Write(sb, kv.Value, inner); }
            sb.Append("\n" + pad + "}"); return;
        }
        if (o is string) { sb.Append(Str((string)o)); return; }
        var list = o as IEnumerable;
        if (list != null) {
            var items = list.Cast<object>().ToList();
            if (items.Count == 0) { sb.Append("[]"); return; }
            sb.Append("[");
            for (int i = 0; i < items.Count; i++) { sb.Append(i > 0 ? ",\n" : "\n").Append(inner); Write(sb, items[i], inner); }
            sb.Append("\n" + pad + "]"); return;
        }
        sb.Append(new JavaScriptSerializer().Serialize(o));
    }
}

static class Player {
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    static extern int mciSendString(string cmd, StringBuilder ret, int len, IntPtr cb);
    const int MaxMs = 10000;

    public static bool CanPlay(string path) {
        bool ok = mciSendString("open \"" + path + "\" type mpegvideo alias t", null, 0, IntPtr.Zero) == 0;
        if (ok) mciSendString("close t", null, 0, IntPtr.Zero);
        return ok;
    }

    // Whichever player wrote its number here last is the one allowed to make noise.
    static readonly string Turn = Path.Combine(Config.State, "playing.txt");
    static string ReadTurn() { try { return File.ReadAllText(Turn); } catch (Exception) { return null; } }
    static void WriteTurn(string s) {
        Directory.CreateDirectory(Config.State);
        for (int i = 0; i < 10; i++) try { File.WriteAllText(Turn, s); return; } catch (IOException) { Thread.Sleep(20); }
    }
    public static void StopAll() { WriteTurn("stop"); }

    public static int Play(string path, int volume) {
        string me = Process.GetCurrentProcess().Id.ToString();
        bool cut = Config.Load().CutLong;
        WriteTurn(me);
        path = Library.Resolve(path);
        int err = mciSendString("open \"" + path + "\" type mpegvideo alias s", null, 0, IntPtr.Zero);
        if (err != 0) return err;
        mciSendString("setaudio s volume to " + volume * 10, null, 0, IntPtr.Zero);
        err = mciSendString("play s", null, 0, IntPtr.Zero);
        var clock = Stopwatch.StartNew();
        var mode = new StringBuilder(64);
        while (err == 0 && !(cut && clock.ElapsedMilliseconds >= MaxMs)) {
            Thread.Sleep(50);
            mciSendString("status s mode", mode, 64, IntPtr.Zero);
            if (mode.ToString() != "playing") break;
            string turn = ReadTurn();
            if (turn != null && turn != "" && turn != me) break; // a newer sound started, or Stop was pressed
        }
        mciSendString("close s", null, 0, IntPtr.Zero);
        return err;
    }

    // Plays in a separate process so Claude never waits for the sound.
    public static Process Start(string sound, int volume, string unlessStopped, long since) {
        string args = "--play \"" + sound + "\" " + volume + (unlessStopped == null ? "" : " \"" + unlessStopped + "\" " + since);
        return Process.Start(new ProcessStartInfo(Config.Exe, args) { UseShellExecute = true });
    }
}

static class Hook {
    // How long an "every response" sound waits to see whether that message was the final one.
    const int WaitMs = 1500;
    // Helpers that make Claude carry on by itself when they finish. Other background jobs
    // (such as a website preview) may run forever, so they don't hold the final sound back.
    static readonly string[] Helpers = { "subagent", "workflow" };

    static string Get(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) && v != null ? v.ToString() : ""; }

    public static void Run() {
        // Claude doesn't wait for this program, so two copies can overlap. Start time keeps their order clear.
        long started = Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks;
        string input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8).ReadToEnd();
        var e = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<Dictionary<string, object>>(input);
        // Helpers working for Claude stay silent, unless one is waiting for your permission.
        string what = Get(e, "hook_event_name");
        if (Get(e, "agent_id") != "" && what != "Notification") return;
        string id = new string(Get(e, "session_id").Where(c => char.IsLetterOrDigit(c) || c == '-').ToArray());
        if (id == "") return;
        string stopped = Path.Combine(Config.State, id + ".stop");
        Config cfg = Config.Load();
        if (what == "Stop") { if (!HelpersRunning(e)) OnEnd(cfg.Final, cfg, stopped, started); }
        else if (what == "StopFailure") OnEnd(cfg.Failed, cfg, stopped, started); // sent instead of Stop
        else if (what == "MessageDisplay") OnMessage(e, cfg, stopped, started);
        else if (what == "Notification" && Get(e, "notification_type") == ClaudeSettings.Permission && cfg.Permission.On)
            Player.Start(cfg.Permission.Sound, cfg.Volume, null, 0);
    }

    static void OnMessage(Dictionary<string, object> e, Config c, string stopped, long started) {
        bool first = Get(e, "index") == "0", last = Get(e, "final") == "True";
        if (c.Response.On && (c.Response.AtStart ? first : last))
            Player.Start(c.Response.Sound, c.Volume, last && (c.Final.On || c.Failed.On) ? stopped : null, started);
    }

    // Claude's turn is over, either finished or failed.
    static void OnEnd(Rule rule, Config c, string stopped, long started) {
        if (!rule.On) return;
        Directory.CreateDirectory(Config.State);
        File.WriteAllText(stopped, started.ToString());
        Player.Start(rule.Sound, c.Volume, null, 0);
        foreach (string f in Directory.GetFiles(Config.State, "*.stop"))
            if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-2)) try { File.Delete(f); } catch (IOException) { }
    }

    static bool HelpersRunning(Dictionary<string, object> e) {
        object tasks;
        if (!e.TryGetValue("background_tasks", out tasks) || !(tasks is IEnumerable)) return false;
        return ((IEnumerable)tasks).OfType<Dictionary<string, object>>().Any(t =>
            Helpers.Contains(Get(t, "type")) && (Get(t, "status") == "running" || Get(t, "status") == "pending"));
    }

    // True if Claude finished or failed right after this message, so that sound covers it.
    public static bool StoppedSince(string file, long since) {
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < WaitMs) {
            try { long t; if (File.Exists(file) && long.TryParse(File.ReadAllText(file), out t) && t >= since) return true; } catch (IOException) { }
            Thread.Sleep(50);
        }
        return false;
    }
}

// Adds and removes this program's entries in Claude Code's own settings file.
static class ClaudeSettings {
    static readonly string FilePath = Path.Combine(Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude"), "settings.json");
    // Notification comes in several kinds. This one means a permission request has been waiting about 6 seconds.
    // (PermissionRequest is instant, but can also fire when Claude refuses by itself without asking: a false alarm.)
    public const string Permission = "permission_prompt";
    static readonly string[] Events = { "MessageDisplay", "Stop", "StopFailure", "Notification" };

    static Dictionary<string, object> Read() {
        if (!File.Exists(FilePath)) return new Dictionary<string, object>();
        return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<Dictionary<string, object>>(File.ReadAllText(FilePath)) ?? new Dictionary<string, object>();
    }
    static string Command(object hook) {
        var d = hook as Dictionary<string, object>; object v;
        return d != null && d.TryGetValue("command", out v) ? v as string ?? "" : "";
    }
    static bool IsOurs(object h) { return Command(h).EndsWith("\\Hookapp.exe", StringComparison.OrdinalIgnoreCase); }
    static bool RunsInBackground(object h) { object v; return ((Dictionary<string, object>)h).TryGetValue("async", out v) && true.Equals(v); }
    static bool IsOldSound(object h) { return Command(h).IndexOf("Media.SoundPlayer", StringComparison.OrdinalIgnoreCase) >= 0; }

    static IEnumerable<object> HooksIn(Dictionary<string, object> s, string ev) {
        object hooks, groups;
        if (!s.TryGetValue("hooks", out hooks) || !((Dictionary<string, object>)hooks).TryGetValue(ev, out groups)) yield break;
        foreach (Dictionary<string, object> g in (IEnumerable)groups) {
            object list;
            if (g.TryGetValue("hooks", out list)) foreach (object h in (IEnumerable)list) yield return h;
        }
    }
    static bool Has(Dictionary<string, object> s, string ev) { return HooksIn(s, ev).Any(h => string.Equals(Command(h), Config.Exe, StringComparison.OrdinalIgnoreCase) && RunsInBackground(h)); }
    public static bool Connected() { var s = Read(); return Events.All(ev => Has(s, ev)); }
    // Connected by an older Hookapp, which didn't know about permission and failure yet.
    public static bool Outdated() { var s = Read(); return Has(s, "Stop") && !Events.All(ev => Has(s, ev)); }
    public static bool HasOldSound() { return HooksIn(Read(), "Stop").Any(IsOldSound); }

    static void Remove(Dictionary<string, object> hooks, string ev, Func<object, bool> match) {
        object groups;
        if (!hooks.TryGetValue(ev, out groups)) return;
        var keep = new List<object>();
        foreach (Dictionary<string, object> g in (IEnumerable)groups) {
            object list;
            if (g.TryGetValue("hooks", out list)) {
                var all = ((IEnumerable)list).Cast<object>().ToList();
                var left = all.Where(h => !match(h)).ToList();
                if (left.Count == 0 && all.Count > 0) continue;
                g["hooks"] = left;
            }
            keep.Add(g);
        }
        if (keep.Count == 0) hooks.Remove(ev); else hooks[ev] = keep;
    }
    public static void Set(bool connect, bool replaceOld) {
        var s = Read();
        object o;
        var hooks = s.TryGetValue("hooks", out o) ? (Dictionary<string, object>)o : new Dictionary<string, object>();
        foreach (string ev in Events) {
            Remove(hooks, ev, IsOurs);
            if (!connect) continue;
            if (ev == "Stop" && replaceOld) Remove(hooks, ev, IsOldSound);
            var groups = hooks.TryGetValue(ev, out o) ? ((IEnumerable)o).Cast<object>().ToList() : new List<object>();
            var group = new Dictionary<string, object>();
            if (ev == "Notification") group["matcher"] = Permission;
            group["hooks"] = new object[] { new Dictionary<string, object> {
                { "type", "command" }, { "command", Config.Exe }, { "args", new[] { "--hook" } }, { "async", true }, { "timeout", 5 } } };
            groups.Add(group);
            hooks[ev] = groups;
        }
        if (hooks.Count > 0) s["hooks"] = hooks; else s.Remove("hooks");
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
        if (File.Exists(FilePath)) File.Copy(FilePath, Path.Combine(Config.Dir, "claude-settings-backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json"), true);
        Files.WriteSafely(FilePath, Json.Pretty(s));
    }
}

static class Ui {
    static Stream Resource(string name) { return Assembly.GetExecutingAssembly().GetManifestResourceStream(name); }
    public static Window Load(string name) {
        if (Application.Current.Resources.Count == 0)
            using (Stream s = Resource("Styles.xaml")) Application.Current.Resources = (ResourceDictionary)XamlReader.Load(s);
        using (Stream s = Resource(name)) return (Window)XamlReader.Load(s);
    }
    public static void Try(Window w, Action a) {
        try { a(); } catch (Exception ex) {
            if (w.IsVisible) MessageBox.Show(w, ex.Message, "Hookapp"); else MessageBox.Show(ex.Message, "Hookapp");
        }
    }
    // Fills a "which folder" box. Its last choice makes a new folder on the spot.
    // Returns a way to refill it when the folders change.
    const string NewFolder = "New folder…";
    public static Action<List<string>, string> FolderChoice(Window w, ComboBox box, List<string> folders, string select, Action<string> chosen) {
        bool busy = false; string current = select;
        Action<string> show = pick => {
            busy = true;
            box.ItemsSource = folders.Concat(new[] { NewFolder }).ToList(); box.SelectedItem = current = pick;
            busy = false;
        };
        show(select);
        box.SelectionChanged += delegate {
            var pick = box.SelectedItem as string;
            if (busy || pick == null) return;
            if (pick != NewFolder) { current = pick; chosen(pick); return; }
            // Let the list close before asking for the name.
            w.Dispatcher.BeginInvoke(new Action(() => {
                string back = current;
                Try(w, delegate {
                    string name = Prompt.Ask(w, "New folder", "");
                    if (name == null) return;
                    name = Library.NewFolder(name);
                    if (!folders.Contains(name)) folders.Add(name);
                    back = name;
                });
                show(back);
                chosen(back);
            }));
        };
        return (list, pick) => { folders = list; show(pick); };
    }
    // Right-clicking a sound in a list plays it without choosing it.
    public static void RightClickPlays(ItemsControl list, Config cfg) { RightClickPlays(list, cfg, o => o is Sound ? ((Sound)o).Path : null); }
    public static void RightClickPlays(ItemsControl list, Config cfg, Func<object, string> fileOf) {
        Type rowType = list is ComboBox ? typeof(ComboBoxItem) : typeof(ListBoxItem);
        var row = new Style(rowType, Application.Current.TryFindResource(rowType) as Style);
        row.Setters.Add(new EventSetter(UIElement.PreviewMouseRightButtonDownEvent, new MouseButtonEventHandler(delegate(object item, MouseButtonEventArgs e) {
            string sound = fileOf(((FrameworkElement)item).DataContext);
            if (sound != null) Try(Window.GetWindow(list), delegate { Player.Start(sound, cfg.Volume, null, 0); });
            e.Handled = true;
        })));
        list.ItemContainerStyle = row;
    }
}

class SettingsWindow {
    readonly Config cfg = Config.Load();
    readonly Window w;
    bool loading;

    T Find<T>(string n) where T : class { return (T)w.FindName(n); }

    public SettingsWindow() {
        w = Ui.Load("Window.xaml");
        Bind("R", cfg.Response);
        Bind("F", cfg.Final);
        Bind("P", cfg.Permission);
        Bind("X", cfg.Failed);
        w.MaxHeight = SystemParameters.WorkArea.Height; // scrolls on small screens
        var when = Find<ComboBox>("RWhen");
        when.Items.Add("When Claude finishes writing it"); when.Items.Add("As soon as Claude starts writing it");
        when.SelectedIndex = cfg.Response.AtStart ? 1 : 0;
        when.SelectionChanged += delegate { cfg.Response.AtStart = when.SelectedIndex == 1; Save(); };
        Try(delegate { Library.Tidy(cfg); ClipWindow.SweepOld(); });
        refillAddTo = Ui.FolderChoice(w, Find<ComboBox>("AddTo"), Library.OwnFolders(), Library.AddTo(cfg, Library.Own), pick => { cfg.AddTo = pick; Save(); });
        FillSounds();
        // Coming back to the window picks up anything changed in the folder on the computer.
        w.Activated += delegate {
            if (new[] { "RSound", "FSound", "PSound", "XSound", "AddTo" }.Any(n => Find<ComboBox>(n).IsDropDownOpen)) return;
            Try(delegate { Library.Tidy(cfg); if (Listing() != listed) FillSounds(); });
        };
        var vol = Find<Slider>("Volume");
        vol.Value = cfg.Volume;
        vol.ValueChanged += delegate { cfg.Volume = (int)vol.Value; Save(); };
        var cut = Find<CheckBox>("CutLong");
        cut.IsChecked = cfg.CutLong;
        RoutedEventHandler cutChanged = delegate { cfg.CutLong = cut.IsChecked == true; Save(); };
        cut.Checked += cutChanged; cut.Unchecked += cutChanged;
        Click("Stop", Player.StopAll);
        Click("Import", ImportSounds);
        Click("YouTube", delegate { new ClipWindow(cfg, w, null, null).Window.ShowDialog(); FillSounds(); });
        Click("Organize", delegate { new OrganizeWindow(cfg, w).Window.ShowDialog(); FillSounds(); });
        Click("Connect", ToggleConnect);
        Try(ShowStatus);
    }
    public Window Window { get { return w; } }

    void Try(Action a) { Ui.Try(w, a); }
    void Click(string name, Action a) { Find<Button>(name).Click += delegate { Try(a); }; }
    void Save() { if (!loading) Try(cfg.Save); }

    void Bind(string p, Rule r) {
        var on = Find<CheckBox>(p + "On"); var box = Find<StackPanel>(p + "Box");
        var sound = Find<ComboBox>(p + "Sound");
        on.IsChecked = box.IsEnabled = r.On;
        RoutedEventHandler toggled = delegate { r.On = box.IsEnabled = on.IsChecked == true; Save(); };
        on.Checked += toggled; on.Unchecked += toggled;
        sound.DisplayMemberPath = "Name"; sound.SelectedValuePath = "Path";
        sound.GroupStyle.Add(new GroupStyle { ContainerStyle = (Style)Application.Current.FindResource("FolderGroup") });
        sound.SelectionChanged += delegate { var picked = sound.SelectedItem as Sound; if (!loading && picked != null) { r.Sound = picked.Path; Save(); } };
        Click(p + "Test", delegate { Player.Start(r.Sound, cfg.Volume, null, 0); });
        Ui.RightClickPlays(sound, cfg);
    }

    Action<List<string>, string> refillAddTo;
    string listed; // what the lists showed last, to notice changes
    static string Listing() { return string.Join("|", Library.OwnFolders().Concat(Library.All().Select(s => s.Path))); }

    void FillSounds() {
        loading = true;
        listed = Listing();
        if (refillAddTo != null) refillAddTo(Library.OwnFolders(), Library.AddTo(cfg, Library.Own));
        foreach (var pair in new Dictionary<string, Rule> { { "R", cfg.Response }, { "F", cfg.Final }, { "P", cfg.Permission }, { "X", cfg.Failed } }) {
            string p = pair.Key; Rule rule = pair.Value;
            if (!Library.Usable(rule.Sound)) rule.Sound = Library.Default;
            var view = new System.Windows.Data.ListCollectionView(Library.All());
            view.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription("Folder"));
            var box = Find<ComboBox>(p + "Sound");
            box.ItemsSource = view;
            box.SelectedValue = rule.Sound;
        }
        loading = false;
    }

    void ImportSounds() {
        var d = new Microsoft.Win32.OpenFileDialog { Filter = "MP3 files (*.mp3)|*.mp3", Multiselect = true, Title = "Import MP3 sounds" };
        if (d.ShowDialog(w) != true) return;
        // One file opens in the editor. Several are added straight away.
        if (d.FileNames.Length == 1) { new ClipWindow(cfg, w, d.FileName, null).Window.ShowDialog(); FillSounds(); return; }
        string folder = Library.AddTo(cfg, Library.Own);
        var added = new List<string>(); var bad = new List<string>();
        foreach (string f in d.FileNames) {
            if (!Player.CanPlay(f)) { bad.Add(Path.GetFileName(f)); continue; }
            string to = Library.FreePath(folder, Path.GetFileNameWithoutExtension(f));
            File.Copy(f, to);
            added.Add(Path.GetFileNameWithoutExtension(to));
        }
        if (added.Count > 0) { cfg.AddTo = folder; Save(); }
        FillSounds();
        string msg = added.Count > 0 ? "Added to \"" + folder + "\": " + string.Join(", ", added) + ".\n\nTo cut one, add fades or change its volume, open Organize, select it and press Edit." : "";
        if (bad.Count > 0) msg += (msg == "" ? "" : "\n\n") + "Windows couldn't play: " + string.Join(", ", bad) + ".";
        MessageBox.Show(w, msg, "Hookapp");
    }

    void ShowStatus() {
        bool on = ClaudeSettings.Connected(), old = ClaudeSettings.Outdated();
        Find<TextBlock>("Status").Text = on ? "Connected to Claude. You can close this window and sounds will keep working." : old ? "Your sounds work, but Claude doesn't tell Hookapp about permission and failure yet. Press Update once to turn that on." : "Not connected to Claude yet.";
        Find<Button>("Connect").Content = on ? "Disconnect" : old ? "Update" : "Connect";
    }
    void ToggleConnect() {
        bool connect = !ClaudeSettings.Connected(), replace = false;
        if (connect && ClaudeSettings.HasOldSound())
            replace = MessageBox.Show(w, "Claude already has a simple sound set up. Replace it, so you don't hear two sounds?", "Hookapp", MessageBoxButton.YesNo) == MessageBoxResult.Yes;
        if (connect) cfg.Save();
        ClaudeSettings.Set(connect, replace);
        ShowStatus();
    }
}

static class Program {
    [STAThread]
    static int Main(string[] a) {
        if (a.Length > 0 && a[0] == "--hook") {
            // Never let a problem here disturb Claude.
            try { Hook.Run(); } catch (Exception) { }
            return 0;
        }
        if (a.Length >= 3 && a[0] == "--play") {
            if (a.Length >= 5 && Hook.StoppedSince(a[3], long.Parse(a[4]))) return 0;
            return Player.Play(a[1], int.Parse(a[2]));
        }
        OpenWindow();
        return 0;
    }
    // Separate method so the hook never loads the window libraries.
    static void OpenWindow() { var app = new Application(); app.Run(new SettingsWindow().Window); }
}
