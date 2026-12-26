// The sound collection. Every folder in the app is a real folder inside "sounds", and every sound is a file in one of them.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using VB = Microsoft.VisualBasic.FileIO;

class Sound { public string Name { get; set; } public string Path { get; set; } public string Folder { get; set; } }

static class Library {
    public const string Own = "My sounds", Windows = "Windows sounds", YouTube = "YouTube";
    const string Media = @"C:\Windows\Media\";
    // Played when a chosen sound is gone.
    public static string Default { get { string copy = System.IO.Path.Combine(PathOf(Windows), "Ding.wav"); return File.Exists(copy) ? copy : Media + "Windows Ding.wav"; } }
    static readonly string[] BuiltIn = { "Windows Ding", "Windows Balloon", "Windows Notify", "Windows Notify Calendar", "Windows Notify Email", "Windows Notify Messaging", "Windows Background", "Windows Foreground", "Windows Message Nudge", "Windows Proximity Notification", "Windows Unlock", "chimes", "chord", "ding", "notify", "tada" };

    // Puts everything in its place: copies the Windows sounds into their own folder, and moves
    // loose files out of "sounds" into "My sounds". Safe to run again and again.
    public static void Tidy(Config cfg) {
        Directory.CreateDirectory(PathOf(Own)); Directory.CreateDirectory(PathOf(Windows));
        foreach (string n in BuiltIn) {
            string from = Media + n + ".wav", to = System.IO.Path.Combine(PathOf(Windows), NiceName(n) + ".wav");
            try { if (!File.Exists(to) && File.Exists(from)) File.Copy(from, to); if (File.Exists(to)) Repoint(cfg, from, to); } catch (IOException) { }
        }
        foreach (string f in Directory.GetFiles(Config.Sounds, "*.mp3")) {
            string to = FreePath(Own, System.IO.Path.GetFileNameWithoutExtension(f));
            try { File.Move(f, to); Repoint(cfg, f, to); } catch (IOException) { } // still being copied: next time
        }
    }

    // The folders a person can put sounds in.
    public static List<string> OwnFolders() {
        var all = new List<string> { Own };
        if (Directory.Exists(Config.Sounds)) all.AddRange(Directory.GetDirectories(Config.Sounds).Select(System.IO.Path.GetFileName)
            .Where(f => !f.Equals(Own, StringComparison.OrdinalIgnoreCase) && !f.Equals(Windows, StringComparison.OrdinalIgnoreCase)).OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase));
        return all;
    }
    // The folder last added to, if it's still there.
    public static string AddTo(Config cfg, string otherwise) {
        return OwnFolders().FirstOrDefault(f => f.Equals(cfg.AddTo, StringComparison.OrdinalIgnoreCase)) ?? otherwise;
    }
    public static string PathOf(string folder) { return System.IO.Path.Combine(Config.Sounds, folder); }

    static string NiceName(string n) {
        if (n.StartsWith("Windows ")) return n.Substring(8);
        n = char.ToUpper(n[0]) + n.Substring(1);
        return n == "Ding" || n == "Notify" ? n + " (classic)" : n;
    }

    public static List<Sound> In(string folder) {
        string dir = PathOf(folder);
        if (!Directory.Exists(dir)) return new List<Sound>();
        return Directory.GetFiles(dir, folder == Windows ? "*.wav" : "*.mp3").OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase)
            .Select(f => new Sound { Name = System.IO.Path.GetFileNameWithoutExtension(f), Path = f, Folder = folder }).ToList();
    }
    // Everything the sound lists offer: each folder's "Random" choice, then its sounds.
    public static List<Sound> All() {
        var all = new List<Sound>();
        foreach (string f in OwnFolders().Concat(new[] { Windows })) {
            var inside = In(f);
            if (inside.Count > 0) all.Add(new Sound { Name = "Random from " + f, Path = Random + f, Folder = f });
            all.AddRange(inside);
        }
        return all;
    }

    // "random:Games" stands for "any sound in the folder Games".
    public const string Random = "random:";
    public static bool IsRandom(string sound) { return sound.StartsWith(Random, StringComparison.OrdinalIgnoreCase); }
    public static bool Usable(string sound) { return IsRandom(sound) ? In(sound.Substring(Random.Length)).Count > 0 : File.Exists(sound); }

    // Turns a choice into the file to play. A folder never gives the same sound twice in a row,
    // unless it only has one. Called just before playing, so only sounds really heard count.
    public static string Resolve(string sound) {
        if (!Usable(sound)) return Default; // moved or deleted outside the app
        if (!IsRandom(sound)) return sound;
        string folder = sound.Substring(Random.Length), memory = System.IO.Path.Combine(Config.State, "last-" + folder + ".txt");
        using (var turn = new System.Threading.Mutex(false, "HookappRandom")) {
            bool mine = false;
            try { mine = turn.WaitOne(1000); } catch (System.Threading.AbandonedMutexException) { mine = true; }
            try {
                string last = "";
                try { last = System.IO.Path.GetFileName(File.ReadAllText(memory)); } catch (IOException) { }
                var inside = In(folder).Select(s => s.Path).ToList();
                var fresh = inside.Where(p => !System.IO.Path.GetFileName(p).Equals(last, StringComparison.OrdinalIgnoreCase)).ToList();
                if (fresh.Count == 0) fresh = inside;
                string pick = fresh[new System.Random(Guid.NewGuid().GetHashCode()).Next(fresh.Count)];
                try { Directory.CreateDirectory(Config.State); File.WriteAllText(memory, System.IO.Path.GetFileName(pick)); } catch (IOException) { }
                return pick;
            } finally { if (mine) turn.ReleaseMutex(); }
        }
    }

    // Turns whatever was typed into a name Windows accepts.
    public static string CleanName(string name) {
        foreach (char c in System.IO.Path.GetInvalidFileNameChars()) name = name.Replace(c, ' ');
        name = string.Join(" ", name.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)).TrimEnd('.', ' ');
        return name.Length > 80 ? name.Substring(0, 80).Trim() : name;
    }
    // A path in the folder that isn't taken yet: "Name.mp3", then "Name (2).mp3"...
    public static string FreePath(string folder, string name) {
        Directory.CreateDirectory(PathOf(folder));
        string to = System.IO.Path.Combine(PathOf(folder), name + ".mp3");
        for (int i = 2; File.Exists(to); i++) to = System.IO.Path.Combine(PathOf(folder), name + " (" + i + ").mp3");
        return to;
    }

    static void Repoint(Config cfg, string from, string to) {
        bool changed = false;
        foreach (Rule r in cfg.Rules()) if (string.Equals(r.Sound, from, StringComparison.OrdinalIgnoreCase)) { r.Sound = to; changed = true; }
        if (changed) cfg.Save();
    }
    public static void Move(Config cfg, Sound s, string folder) {
        if (s.Folder == folder) return;
        string to = FreePath(folder, s.Name);
        File.Move(s.Path, to);
        Repoint(cfg, s.Path, to);
    }
    public static void Rename(Config cfg, Sound s, string name) {
        name = CleanName(name);
        if (name == "" || name == s.Name) return;
        bool onlyCase = string.Equals(name, s.Name, StringComparison.OrdinalIgnoreCase);
        string to = onlyCase ? System.IO.Path.Combine(PathOf(s.Folder), name + ".mp3") : FreePath(s.Folder, name);
        File.Move(s.Path, to);
        Repoint(cfg, s.Path, to);
    }
    // Puts an edited version in place of a sound. The old version goes to the Recycle Bin.
    public static string Replace(Config cfg, Sound s, string made, string folder, string name) {
        bool samePlace = folder == s.Folder && name.Equals(s.Name, StringComparison.OrdinalIgnoreCase);
        string to = samePlace ? System.IO.Path.Combine(PathOf(folder), name + ".mp3") : FreePath(folder, name);
        if (!samePlace) File.Move(made, to);
        VB.FileSystem.DeleteFile(s.Path, VB.UIOption.OnlyErrorDialogs, VB.RecycleOption.SendToRecycleBin);
        if (samePlace) File.Move(made, to);
        Repoint(cfg, s.Path, to);
        return to;
    }
    // Deleted sounds go to the Recycle Bin.
    public static void Delete(Config cfg, Sound s) {
        VB.FileSystem.DeleteFile(s.Path, VB.UIOption.OnlyErrorDialogs, VB.RecycleOption.SendToRecycleBin);
        Repoint(cfg, s.Path, Default);
    }

    public static string CheckFolderName(string name) {
        name = CleanName(name);
        if (name == "") throw new Exception("Please type a folder name.");
        if (name.Equals(Own, StringComparison.OrdinalIgnoreCase) || name.Equals(Windows, StringComparison.OrdinalIgnoreCase) || Directory.Exists(PathOf(name)))
            throw new Exception("There is already a folder called \"" + name + "\".");
        return name;
    }
    public static string NewFolder(string name) { name = CheckFolderName(name); Directory.CreateDirectory(PathOf(name)); return name; }
    public static string RenameFolder(Config cfg, string folder, string name) {
        name = CheckFolderName(name);
        var inside = In(folder);
        Directory.Move(PathOf(folder), PathOf(name));
        foreach (Sound s in inside) Repoint(cfg, s.Path, System.IO.Path.Combine(PathOf(name), System.IO.Path.GetFileName(s.Path)));
        Repoint(cfg, Random + folder, Random + name);
        if (folder.Equals(cfg.AddTo, StringComparison.OrdinalIgnoreCase)) { cfg.AddTo = name; cfg.Save(); }
        return name;
    }
    // Deleting a folder never deletes sounds: they move to "My sounds".
    public static void DeleteFolder(Config cfg, string folder) {
        foreach (Sound s in In(folder)) Move(cfg, s, Own);
        Repoint(cfg, Random + folder, Default);
        VB.FileSystem.DeleteDirectory(PathOf(folder), VB.UIOption.OnlyErrorDialogs, VB.RecycleOption.SendToRecycleBin);
    }
}

// A small "type a name" box.
static class Prompt {
    public static string Ask(Window owner, string title, string start) {
        var box = new TextBox { Text = start, Width = 300 };
        System.Windows.Automation.AutomationProperties.SetName(box, "Name");
        var ok = new Button { Content = "OK", IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(ok); buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(box); panel.Children.Add(buttons);
        var w = new Window { Title = title, Owner = owner, Content = panel, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, Background = owner.Background, FontFamily = owner.FontFamily, FontSize = owner.FontSize };
        ok.Click += delegate { w.DialogResult = true; };
        w.Loaded += delegate { box.Focus(); box.SelectAll(); };
        return w.ShowDialog() == true ? box.Text : null;
    }
}

class OrganizeWindow {
    readonly Config cfg; readonly Window w; readonly ListBox folders, sounds;

    public OrganizeWindow(Config cfg, Window owner) {
        this.cfg = cfg;
        w = Ui.Load("Organize.xaml"); w.Owner = owner;
        folders = (ListBox)w.FindName("Folders"); sounds = (ListBox)w.FindName("Sounds");
        folders.SelectionChanged += delegate { ShowSounds(); };
        sounds.SelectionChanged += delegate { ShowButtons(); };
        Ui.RightClickPlays(sounds, cfg);
        On("NewFolder", delegate {
            string n = Prompt.Ask(w, "New folder", "");
            if (n != null) ShowFolders(Library.NewFolder(n));
        });
        On("RenameFolder", delegate {
            string n = Prompt.Ask(w, "Rename folder", Folder);
            if (n != null && n != Folder) ShowFolders(Library.RenameFolder(cfg, Folder, n));
        });
        On("DeleteFolder", delegate {
            int count = sounds.Items.Count;
            bool used = cfg.Rules().Any(r => r.Sound == Library.Random + Folder);
            if (count > 0 && MessageBox.Show(w, "Delete the folder \"" + Folder + "\"? The sounds in it will move to \"" + Library.Own + "\"." + (used ? "\n\nYou're using random sounds from this folder. The Windows ding will play instead." : ""), "Organize sounds", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            Library.DeleteFolder(cfg, Folder); ShowFolders(Library.Own);
        });
        On("RenameSound", delegate {
            var s = (Sound)sounds.SelectedItem;
            string n = Prompt.Ask(w, "Rename sound", s.Name);
            if (n != null) { Library.Rename(cfg, s, n); ShowSounds(); }
        });
        On("EditSound", delegate {
            var edit = new ClipWindow(cfg, w, null, (Sound)sounds.SelectedItem);
            edit.Window.ShowDialog();
            if (edit.Added == null) return;
            ShowSounds();
            sounds.SelectedItem = sounds.Items.Cast<Sound>().FirstOrDefault(s => s.Path.Equals(edit.Added, StringComparison.OrdinalIgnoreCase));
        });
        On("DeleteSound", delegate {
            var picked = Picked();
            string what = picked.Count == 1 ? "\"" + picked[0].Name + "\"" : picked.Count + " sounds";
            bool used = picked.Any(s => cfg.Rules().Any(r => r.Sound == s.Path));
            if (MessageBox.Show(w, "Move " + what + " to the Recycle Bin?" + (used ? "\n\nYou're using it right now. The Windows ding will play instead." : ""), "Organize sounds", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            foreach (Sound s in picked) Library.Delete(cfg, s);
            ShowSounds();
        });
        On("ExportFolders", delegate { new ExportWindow(w, Folder).Window.ShowDialog(); });
        On("ImportFolders", delegate {
            var d = new Microsoft.Win32.OpenFileDialog { Filter = "Hookapp sounds (*.zip)|*.zip", Title = "Import folders" };
            if (d.ShowDialog(w) != true) return;
            new ImportWindow(cfg, w, d.FileName).Window.ShowDialog();
            ShowFolders(Folder);
        });
        var move = (Button)w.FindName("MoveSound");
        move.Click += delegate {
            var menu = new ContextMenu { PlacementTarget = move, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            foreach (string f in Library.OwnFolders().Where(f => f != Folder)) {
                string to = f;
                var item = new MenuItem { Header = new TextBlock { Text = f } };
                System.Windows.Automation.AutomationProperties.SetName(item, f);
                item.Click += delegate { Ui.Try(w, delegate { foreach (Sound s in Picked()) Library.Move(cfg, s, to); ShowSounds(); }); };
                menu.Items.Add(item);
            }
            if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "Make a new folder first", IsEnabled = false });
            menu.IsOpen = true;
        };
        ShowFolders(Library.Own);
    }
    public Window Window { get { return w; } }
    string Folder { get { return (string)folders.SelectedItem; } }
    List<Sound> Picked() { return sounds.SelectedItems.Cast<Sound>().ToList(); }
    void On(string name, Action a) { ((Button)w.FindName(name)).Click += delegate { Ui.Try(w, a); }; }

    void ShowFolders(string select) {
        folders.ItemsSource = Library.OwnFolders().Concat(new[] { Library.Windows }).ToList();
        folders.SelectedItem = select;
        ShowSounds();
    }
    void ShowSounds() { if (Folder == null) return; sounds.ItemsSource = Library.In(Folder); ShowButtons(); }
    void ShowButtons() {
        bool windows = Folder == Library.Windows, own = Folder != Library.Own && !windows;
        ((Button)w.FindName("RenameFolder")).IsEnabled = ((Button)w.FindName("DeleteFolder")).IsEnabled = own;
        int n = sounds.SelectedItems.Count;
        ((Button)w.FindName("MoveSound")).IsEnabled = ((Button)w.FindName("DeleteSound")).IsEnabled = !windows && n > 0;
        ((Button)w.FindName("RenameSound")).IsEnabled = ((Button)w.FindName("EditSound")).IsEnabled = !windows && n == 1;
        string folder = windows ? "\"" + Library.Windows + "\" can't be renamed or deleted, because Hookapp keeps the sounds that come with Windows here."
            : own ? "To rename this folder, press Rename under the folder list. The folder on your computer is renamed too, and any sound you've chosen from it keeps working."
            : "\"" + Library.Own + "\" can't be renamed or deleted, because Hookapp uses it for sounds that have no other folder. You can rename the folders you make yourself.";
        string sound = windows ? "Right-click a sound to hear it."
            : sounds.Items.Count == 0 ? "This folder is empty. Import a sound, or select sounds in another folder and choose \"Move to…\"."
            : "Right-click a sound to hear it. Press Edit to cut it, add fades or change its volume. Hold Ctrl to select several.";
        ((TextBlock)w.FindName("Tip")).Text = folder + "\n" + sound;
    }
}
