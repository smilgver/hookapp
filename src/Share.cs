// Exporting sound folders to one file (an ordinary .zip), and importing or comparing such a file.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using VB = Microsoft.VisualBasic.FileIO;

// One line in the comparison.
class SharedSound : INotifyPropertyChanged {
    public const string New = "New", Differs = "Same name, different sound", Have = "You already have these", OnlyMine = "Only you have these";
    public string Name { get; set; }
    public string Folder { get; set; }
    public string Kind { get; set; }
    public string Note { get; set; }
    public string Theirs, Mine; // files on disk; either can be empty
    public bool CanTake { get { return Theirs != null; } }
    bool take;
    public bool Take { get { return take; } set { take = value; if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs("Take")); } }
    public event PropertyChangedEventHandler PropertyChanged;
}

static class Share {
    // The file may come from someone else, so nothing in it is trusted: only MP3s are read,
    // names are cleaned, and these limits stop a file made to fill up the disk.
    const int MaxSounds = 5000; const long MaxTotal = 4L << 30;

    public static int Export(string target, IEnumerable<string> folders) {
        string half = target + ".part"; int count = 0;
        try {
            using (var zip = new ZipArchive(new FileStream(half, FileMode.Create), ZipArchiveMode.Create))
                foreach (string folder in folders)
                    foreach (Sound s in Library.In(folder)) {
                        using (var from = File.OpenRead(s.Path))
                        using (var to = zip.CreateEntry(folder + "/" + Path.GetFileName(s.Path), CompressionLevel.Fastest).Open()) from.CopyTo(to);
                        count++;
                    }
            if (File.Exists(target)) File.Delete(target);
            File.Move(half, target);
        } finally { File.Delete(half); }
        return count;
    }

    static string Fingerprint(string file) { using (var sha = SHA256.Create()) using (var f = File.OpenRead(file)) return BitConverter.ToString(sha.ComputeHash(f)); }

    static string FolderFor(string path, List<string> mine) {
        string[] parts = path.Split('/');
        string name = parts.Length < 2 ? "" : Library.CleanName(parts[parts.Length - 2]);
        if (name == "" || name.Equals(Library.Windows, StringComparison.OrdinalIgnoreCase)) return Library.Own;
        return mine.FirstOrDefault(f => f.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? name;
    }

    // Unpacks the file into "temp" and works out how it differs from this collection.
    public static List<SharedSound> Read(string file, string temp) {
        var mine = Library.OwnFolders();
        var have = new Dictionary<string, Sound>();
        foreach (Sound s in mine.SelectMany(Library.In)) have[Fingerprint(s.Path)] = s;
        var all = new List<SharedSound>(); var inFile = new HashSet<string>(); var folders = new List<string>();
        long left = MaxTotal; int number = 0;
        Directory.CreateDirectory(temp);
        ZipArchive zip;
        try { zip = ZipFile.OpenRead(file); } catch (InvalidDataException) { throw new Exception("This isn't a file Hookapp can import. Choose one made with \"Export folders\"."); }
        using (zip)
            foreach (ZipArchiveEntry e in zip.Entries) {
                string path = e.FullName.Replace('\\', '/');
                if (!path.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) || path.StartsWith("__MACOSX/")) continue;
                if (++number > MaxSounds) throw new Exception("This file has too many sounds to import at once.");
                string name = Library.CleanName(path.Substring(path.LastIndexOf('/') + 1, path.Length - path.LastIndexOf('/') - 5)), folder = FolderFor(path, mine);
                if (name == "") name = "Sound";
                string unpacked = Path.Combine(temp, number + ".mp3"); // never the name from the file
                using (var from = e.Open()) using (var to = File.Create(unpacked)) {
                    var block = new byte[81920]; int n;
                    while ((n = from.Read(block, 0, block.Length)) > 0) {
                        if ((left -= n) < 0) throw new Exception("This file is too big to import.");
                        to.Write(block, 0, n);
                    }
                }
                string print = Fingerprint(unpacked); Sound same;
                if (!folders.Contains(folder, StringComparer.OrdinalIgnoreCase)) folders.Add(folder);
                if (!inFile.Add(print)) continue; // the same sound twice in one file
                var item = new SharedSound { Name = name, Folder = folder, Theirs = unpacked };
                string clash = Path.Combine(Library.PathOf(folder), name + ".mp3");
                if (have.TryGetValue(print, out same)) { item.Kind = SharedSound.Have; item.Mine = same.Path; item.Note = "in " + same.Folder + (same.Name == name ? "" : " as \"" + same.Name + "\""); }
                else if (File.Exists(clash)) { item.Kind = SharedSound.Differs; item.Mine = clash; item.Note = "in " + folder; item.Take = true; }
                else { item.Kind = SharedSound.New; item.Note = "goes in " + folder; item.Take = true; }
                all.Add(item);
            }
        if (all.Count == 0) throw new Exception("There are no MP3 sounds in this file.");
        // Only folders that both sides have can be compared the other way round.
        foreach (var h in have) {
            Sound s = h.Value;
            if (!inFile.Contains(h.Key) && folders.Contains(s.Folder, StringComparer.OrdinalIgnoreCase) && !all.Any(a => a.Kind == SharedSound.Differs && a.Mine.Equals(s.Path, StringComparison.OrdinalIgnoreCase)))
                all.Add(new SharedSound { Name = s.Name, Folder = s.Folder, Kind = SharedSound.OnlyMine, Mine = s.Path, Note = "in " + s.Folder });
        }
        string[] order = { SharedSound.New, SharedSound.Differs, SharedSound.Have, SharedSound.OnlyMine };
        return all.OrderBy(a => Array.IndexOf(order, a.Kind)).ThenBy(a => a.Folder).ThenBy(a => a.Name).ToList();
    }

    public static void Take(SharedSound s, bool replace) {
        string target;
        if (replace && s.Kind == SharedSound.Differs) {
            target = s.Mine;
            if (File.Exists(target)) VB.FileSystem.DeleteFile(target, VB.UIOption.OnlyErrorDialogs, VB.RecycleOption.SendToRecycleBin);
        } else target = Library.FreePath(s.Folder, s.Name);
        File.Copy(s.Theirs, target);
    }
}

class ExportWindow {
    public readonly Window Window;
    public ExportWindow(Window owner, string selected) {
        Window w = Window = Ui.Load("Export.xaml"); w.Owner = owner;
        var list = (StackPanel)w.FindName("Choices"); var go = (Button)w.FindName("Export");
        foreach (string f in Library.OwnFolders()) {
            int n = Library.In(f).Count;
            var box = new CheckBox { Content = new TextBlock { Text = f + " (" + (n == 0 ? "empty" : n == 1 ? "1 sound" : n + " sounds") + ")" }, Tag = f, IsEnabled = n > 0, IsChecked = n > 0 && f == selected, Margin = new Thickness(0, 3, 0, 3), VerticalContentAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(box, f);
            RoutedEventHandler changed = delegate { go.IsEnabled = Picked(list).Count > 0; };
            box.Checked += changed; box.Unchecked += changed;
            list.Children.Add(box);
        }
        go.IsEnabled = Picked(list).Count > 0;
        go.Click += async delegate {
            var folders = Picked(list);
            var d = new Microsoft.Win32.SaveFileDialog { Filter = "Hookapp sounds (*.zip)|*.zip", FileName = (folders.Count == 1 ? folders[0] : "Hookapp sounds") + ".zip", Title = "Export folders" };
            if (d.ShowDialog(w) != true) return;
            var status = (TextBlock)w.FindName("Status");
            go.IsEnabled = false; status.Text = "Exporting…";
            try {
                int n = await Task.Run(() => Share.Export(d.FileName, folders));
                status.Text = "Exported " + (n == 1 ? "1 sound" : n + " sounds") + " to \"" + Path.GetFileName(d.FileName) + "\". You can send that file to someone, and they can open it with \"Import folders\".";
                Process.Start("explorer.exe", "/select,\"" + d.FileName + "\"");
            } catch (Exception ex) { status.Text = "That didn't work: " + ex.Message; }
            go.IsEnabled = true;
        };
    }
    static List<string> Picked(StackPanel list) { return list.Children.Cast<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList(); }
}

class ImportWindow {
    public readonly Window Window;
    readonly Config cfg; readonly string temp = Path.Combine(Config.Dir, "temp", Guid.NewGuid().ToString("N"));
    List<SharedSound> all = new List<SharedSound>(); bool closed, busy;

    T Find<T>(string n) where T : class { return (T)Window.FindName(n); }

    public ImportWindow(Config cfg, Window owner, string file) {
        this.cfg = cfg;
        Window = Ui.Load("Import.xaml"); Window.Owner = owner;
        var list = Find<ListBox>("Sounds");
        list.GroupStyle.Add(new GroupStyle { ContainerStyle = (Style)Application.Current.FindResource("FolderGroup") });
        Ui.RightClickPlays(list, cfg, o => { var s = o as SharedSound; return s == null ? null : s.Theirs ?? s.Mine; });
        list.SelectionChanged += delegate {
            var s = list.SelectedItem as SharedSound;
            Find<Button>("PlayTheirs").IsEnabled = s != null && s.Theirs != null;
            Find<Button>("PlayMine").IsEnabled = s != null && s.Mine != null;
        };
        Find<Button>("PlayTheirs").Click += delegate { Play(((SharedSound)list.SelectedItem).Theirs); };
        Find<Button>("PlayMine").Click += delegate { Play(((SharedSound)list.SelectedItem).Mine); };
        Find<Button>("Stop").Click += delegate { Player.StopAll(); };
        Find<Button>("Compare").Click += delegate {
            bool show = Find<StackPanel>("Details").Visibility != Visibility.Visible;
            Find<StackPanel>("Details").Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            Find<Button>("Compare").Content = show ? "Hide" : "Compare";
        };
        Find<Button>("Import").Click += async delegate { await Import(); };
        Window.Loaded += async delegate { await Open(file); };
        Window.Closing += (o, e) => { if (busy) e.Cancel = true; }; // don't stop halfway through adding sounds
        Window.Closed += delegate { closed = true; Clean(); };
    }
    void Play(string file) { Ui.Try(Window, delegate { Player.Start(file, cfg.Volume, null, 0); }); }
    void Clean() { Player.StopAll(); try { Directory.Delete(temp, true); } catch (Exception) { } }

    static string Count(int n) { return n == 1 ? "1 sound" : n + " sounds"; }
    int Of(string kind) { return all.Count(s => s.Kind == kind); }

    async Task Open(string file) {
        try {
            all = await Task.Run(() => Share.Read(file, temp));
            if (closed) { Clean(); return; }
            Find<TextBlock>("Summary").Text = "\"" + Path.GetFileName(file) + "\" has " + Count(all.Count(s => s.Theirs != null)) + ": "
                + Of(SharedSound.New) + " new, " + Of(SharedSound.Differs) + " with the same name but a different sound, and " + Of(SharedSound.Have) + " you already have.";
            var view = new ListCollectionView(all);
            view.GroupDescriptions.Add(new PropertyGroupDescription("Kind"));
            Find<ListBox>("Sounds").ItemsSource = view;
            Find<DockPanel>("Clash").Visibility = Of(SharedSound.Differs) > 0 ? Visibility.Visible : Visibility.Collapsed;
            Find<Button>("Compare").IsEnabled = true;
            foreach (SharedSound s in all) s.PropertyChanged += delegate { ShowCount(); };
            ShowCount();
        } catch (Exception ex) {
            while (ex is AggregateException && ex.InnerException != null) ex = ex.InnerException;
            if (closed) { Clean(); return; }
            Find<TextBlock>("Summary").Text = ex.Message;
        }
        Find<ProgressBar>("Progress").Visibility = Visibility.Collapsed;
    }
    void ShowCount() {
        int n = all.Count(s => s.Take);
        Find<Button>("Import").IsEnabled = n > 0;
        Find<Button>("Import").Content = n == 0 ? "Nothing to import" : "Import " + Count(n);
    }

    async Task Import() {
        bool replace = Find<ComboBox>("ClashChoice").SelectedIndex == 1;
        var picked = all.Where(s => s.Take).ToList(); var bad = new List<string>(); int added = 0;
        Player.StopAll();
        busy = true; Find<Button>("Import").IsEnabled = Find<Button>("Compare").IsEnabled = Find<StackPanel>("Details").IsEnabled = Find<ComboBox>("ClashChoice").IsEnabled = false;
        Find<ProgressBar>("Progress").Visibility = Visibility.Visible;
        foreach (SharedSound s in picked) {
            SharedSound one = s;
            // Windows' player only works from the window's own thread, so check there.
            if (!Player.CanPlay(one.Theirs)) { bad.Add(one.Name); continue; }
            try { await Task.Run(() => Share.Take(one, replace)); added++; } catch (Exception) { bad.Add(one.Name); }
        }
        busy = false;
        Find<ProgressBar>("Progress").Visibility = Find<StackPanel>("Details").Visibility = Find<DockPanel>("Clash").Visibility = Visibility.Collapsed;
        Find<TextBlock>("Summary").Text = "Imported " + Count(added) + "." + (bad.Count > 0 ? " These couldn't be added: " + string.Join(", ", bad.Take(10)) + (bad.Count > 10 ? " and " + (bad.Count - 10) + " more" : "") + "." : "");
        Find<Button>("Import").Content = "Done";
    }
}
