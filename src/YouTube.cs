// The window for cutting and fading a sound: one from YouTube, an MP3 file, or a sound already in Hookapp.
// For YouTube, yt-dlp.exe fetches the sound; Windows itself cuts it and turns it into an MP3.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Windows.Foundation;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

static class Mp3 {
    static T Wait<T>(IAsyncOperation<T> work) {
        while (work.Status == AsyncStatus.Started) Thread.Sleep(20);
        if (work.Status != AsyncStatus.Completed) throw new Exception("Windows couldn't open this sound.", work.ErrorCode);
        return work.GetResults();
    }

    // The exact length in seconds, or 0 if Windows can't tell.
    public static double Length(string source) {
        try { return Wait(Wait(StorageFile.GetFileFromPathAsync(source)).Properties.GetMusicPropertiesAsync()).Duration.TotalSeconds; }
        catch (Exception) { return 0; }
    }

    // Turns part (or all) of a sound file into another format. Times are in seconds.
    static void Convert(string source, string target, MediaEncodingProfile format, double? from, double? to) {
        var src = Wait(StorageFile.GetFileFromPathAsync(source));
        var dir = Wait(StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(target)));
        var dst = Wait(dir.CreateFileAsync(Path.GetFileName(target), CreationCollisionOption.ReplaceExisting));
        var coder = new MediaTranscoder();
        if (from.HasValue) coder.TrimStartTime = TimeSpan.FromSeconds(from.Value);
        if (to.HasValue) coder.TrimStopTime = TimeSpan.FromSeconds(to.Value);
        var ready = Wait(coder.PrepareFileTranscodeAsync(src, dst, format));
        if (!ready.CanTranscode) { File.Delete(target); throw new Exception("Windows couldn't read this sound."); }
        var work = ready.TranscodeAsync();
        while (work.Status == AsyncStatus.Started) Thread.Sleep(20);
        if (work.Status != AsyncStatus.Completed) throw new Exception("Windows couldn't save this sound.", work.ErrorCode);
    }

    public static void Make(string source, string target, Cut cut) {
        var mp3 = MediaEncodingProfile.CreateMp3(AudioEncodingQuality.High);
        // Go through an uncompressed file: volume and fades need it, and going straight to MP3 drops the last moment of the sound.
        string raw = target + ".wav";
        try {
            Convert(source, raw, MediaEncodingProfile.CreateWav(AudioEncodingQuality.High), cut.From, cut.To);
            if (cut.FadeIn > 0 || cut.FadeOut > 0 || cut.Volume != 1) Shape(raw, cut);
            Convert(raw, target, mp3, null, null);
        } finally { File.Delete(raw); }
    }

    static void Shape(string wav, Cut cut) {
        using (var f = new FileStream(wav, FileMode.Open, FileAccess.ReadWrite)) {
            var read = new BinaryReader(f);
            int channels = 0, rate = 0, bits = 0; long start = 0, size = 0;
            f.Position = 12;
            while (size == 0 && f.Position + 8 <= f.Length) {
                string part = Encoding.ASCII.GetString(read.ReadBytes(4)); long length = read.ReadUInt32(), at = f.Position;
                if (part == "fmt ") { read.ReadUInt16(); channels = read.ReadUInt16(); rate = read.ReadInt32(); f.Position += 6; bits = read.ReadUInt16(); }
                if (part == "data") { start = at; size = Math.Min(length, f.Length - at); }
                f.Position = at + length + length % 2;
            }
            if (size == 0 || bits != 16 || channels == 0) throw new Exception("Windows couldn't change this sound.");
            int step = channels * 2;
            long frames = size / step, up = Math.Min(frames, (long)(cut.FadeIn * rate)), down = Math.Min(frames, (long)(cut.FadeOut * rate));
            if (cut.Volume != 1) Change(f, start, step, frames, (i, v) => Louder(v, cut.Volume));
            Change(f, start, step, up, (i, v) => v * Gentle((double)i / up));
            Change(f, start + (frames - down) * step, step, down, (i, v) => v * Gentle((double)(down - 1 - i) / down));
        }
    }
    static double Gentle(double v) { return v * v * (3 - 2 * v); } // gentle start and finish
    // Above 80% of the loudest a sound can be, extra volume is eased in instead of cut off, so it doesn't crackle.
    static double Louder(double sample, double volume) {
        double v = sample / 32768 * volume, size = Math.Abs(v);
        if (volume > 1 && size > 0.8) v = Math.Sign(v) * (0.8 + 0.19 * Math.Tanh((size - 0.8) / 0.19));
        return v * 32768;
    }
    // Rewrites a stretch of sound; "change" gets the moment's number and its value.
    static void Change(FileStream f, long at, int step, long frames, Func<long, double, double> change) {
        var block = new byte[step * 8192];
        for (long done = 0; done < frames; ) {
            int want = (int)Math.Min(8192, frames - done) * step, got = 0, n;
            f.Position = at + done * step;
            while (got < want && (n = f.Read(block, got, want - got)) > 0) got += n;
            if (got < want) return;
            for (int i = 0; i < want; i += 2) {
                short sample = (short)change(done + i / step, BitConverter.ToInt16(block, i));
                block[i] = (byte)sample; block[i + 1] = (byte)(sample >> 8);
            }
            f.Position = at + done * step;
            f.Write(block, 0, want);
            done += want / step;
        }
    }
}

// What to keep of the sound, in seconds. No From/To means the whole clip.
class Cut { public double? From, To; public double FadeIn, FadeOut, Volume = 1; }

class ClipWindow {
    static readonly string Tool = Path.Combine(Config.Dir, "yt-dlp.exe");
    readonly string temp = Path.Combine(Config.Dir, "temp", Guid.NewGuid().ToString("N"));
    readonly Config cfg; readonly Window w;
    readonly string file; readonly Sound edit; // the MP3 being imported, or the sound being changed; neither means YouTube
    Process running; bool closed; string audio; double length; int listens;
    string saved; // describes the last save, to spot an exact repeat
    public string Added; // the last saved sound, so the main window can refresh

    T Find<T>(string n) where T : class { return (T)w.FindName(n); }

    public ClipWindow(Config cfg, Window owner, string file, Sound edit) {
        this.cfg = cfg; this.edit = edit; this.file = edit != null ? edit.Path : file;
        w = Ui.Load("YouTube.xaml"); w.Owner = owner;
        // Starts on the folder last added to. The first time, that's a "YouTube" folder, made when it's needed.
        var folders = Library.OwnFolders();
        string start = edit != null ? edit.Folder : this.file != null ? Library.AddTo(cfg, Library.Own) : Library.AddTo(cfg, null) ?? folders.FirstOrDefault(f => f.Equals(Library.YouTube, StringComparison.OrdinalIgnoreCase)) ?? Library.YouTube;
        if (!folders.Contains(start)) folders.Insert(1, start);
        Ui.FolderChoice(w, Find<ComboBox>("Folder"), folders, start, pick => { });
        var range = Find<StackPanel>("Range"); range.IsEnabled = false;
        Find<RadioButton>("Part").Checked += delegate { range.IsEnabled = true; };
        Find<RadioButton>("Whole").Checked += delegate { range.IsEnabled = false; };
        foreach (string n in new[] { "FadeIn", "FadeOut" }) {
            var on = Find<CheckBox>(n); var box = Find<TextBox>(n + "Time");
            box.IsEnabled = false;
            on.Checked += delegate { box.IsEnabled = true; };
            on.Unchecked += delegate { box.IsEnabled = false; };
        }
        var loud = Find<Slider>("Loudness");
        loud.ValueChanged += delegate { Find<TextBlock>("LoudnessText").Text = Math.Round(loud.Value) + "%"; };
        // Check a box when you leave it; clear its warning as soon as you type.
        Find<TextBox>("From").LostFocus += delegate { Check(delegate { ReadFrom(); }); };
        Find<TextBox>("To").LostFocus += delegate { Check(delegate { ReadTo(ReadFrom()); }); };
        Find<TextBox>("FadeInTime").LostFocus += delegate { Check(delegate { FadeTime("FadeIn"); }); };
        Find<TextBox>("FadeOutTime").LostFocus += delegate { Check(delegate { FadeTime("FadeOut"); }); };
        foreach (string n in new[] { "From", "To" }) Find<TextBox>(n).TextChanged += delegate { Clear("RangeProblem", "From", "To"); };
        foreach (string n in new[] { "FadeInTime", "FadeOutTime" }) Find<TextBox>(n).TextChanged += delegate { Clear("FadeProblem", "FadeInTime", "FadeOutTime"); };
        Find<TextBox>("SoundName").TextChanged += delegate { Clear("NameProblem", "SoundName"); };
        Find<RadioButton>("Whole").Checked += delegate { Clear("RangeProblem", "From", "To"); };
        foreach (string n in new[] { "FadeIn", "FadeOut" }) Find<CheckBox>(n).Unchecked += delegate { Clear("FadeProblem", "FadeInTime", "FadeOutTime"); };
        // Enter saves the sound, except in the link box, where it gets the video.
        Find<TextBox>("Link").GotKeyboardFocus += delegate { EnterSaves(false); };
        Find<TextBox>("Link").LostKeyboardFocus += delegate { EnterSaves(true); };
        EnterSaves(false);
        Find<Button>("Paste").Click += delegate {
            string copied;
            try { copied = Clipboard.GetText(); } catch (Exception) { Say("Windows is busy with the clipboard. Please try again."); return; }
            PasteLink(copied);
        };
        Find<Button>("Get").Click += async delegate { await Busy(Get); };
        Find<Button>("Listen").Click += async delegate { await Busy(Listen); };
        Find<Button>("Stop").Click += delegate { Player.StopAll(); };
        Find<Button>("SaveSound").Click += async delegate { await Busy(() => Save(false)); };
        Find<Button>("Update").Click += async delegate { await Busy(Update); };
        Find<Button>("SaveCopy").Click += async delegate { await Busy(() => Save(true)); };
        if (this.file != null) {
            w.Title = edit != null ? "Edit sound" : "Import MP3";
            Find<StackPanel>("LinkPart").Visibility = Find<Button>("Update").Visibility = Visibility.Collapsed;
            if (edit != null) { Find<Button>("SaveSound").Content = "Save changes"; Find<Button>("SaveCopy").Visibility = Visibility.Visible; }
            Say("Opening the sound…");
            w.Loaded += async delegate { await Busy(OpenFile); };
        }
        w.Closed += delegate { closed = true; Player.StopAll(); StopTool(); CleanUp(temp); };
    }
    public Window Window { get { return w; } }

    // Windows can hold on to a sound for a moment after working on it, so this keeps trying for a few seconds.
    static void CleanUp(string folder) {
        Task.Run(() => {
            for (int i = 0; i < 20 && Directory.Exists(folder); i++) {
                GC.Collect(); GC.WaitForPendingFinalizers();
                try { Directory.Delete(folder, true); } catch (Exception) { Thread.Sleep(250); }
            }
        });
    }
    // Clears anything left from another day, for example after the PC was switched off mid-way.
    public static void SweepOld() {
        string all = Path.Combine(Config.Dir, "temp");
        if (!Directory.Exists(all)) return;
        foreach (string d in Directory.GetDirectories(all)) if (Directory.GetLastWriteTime(d) < DateTime.Now.AddDays(-1)) CleanUp(d);
    }
    void Say(string s) { Find<TextBlock>("Status").Text = s; }

    void EnterSaves(bool save) {
        save = save && audio != null;
        Find<Button>("SaveSound").IsDefault = save;
        Find<Button>("Get").IsDefault = !save;
    }

    // Something typed into a box that can't be used.
    class Problem : Exception { public string Box, Label; public Problem(string box, string label, string text) : base(text) { Box = box; Label = label; } }
    void Show(Problem p) {
        Find<TextBox>(p.Box).Tag = "bad";
        var label = Find<TextBlock>(p.Label); label.Text = p.Message; label.Visibility = Visibility.Visible;
    }
    void Clear(string label, params string[] boxes) {
        Find<TextBlock>(label).Visibility = Visibility.Collapsed;
        foreach (string b in boxes) Find<TextBox>(b).Tag = null;
    }
    void Check(Action read) { if (audio == null) return; try { read(); } catch (Problem p) { Show(p); } }

    // Only a YouTube link is pasted, so nothing else you copied ends up on screen.
    void PasteLink(string copied) {
        if (VideoId(copied) == null) { Say("What you copied isn't a link to a YouTube video."); return; }
        Find<TextBox>("Link").Text = copied.Trim();
        Say("Link pasted. Press \"Get sound\" to continue.");
    }

    // Runs one job at a time and shows any problem in plain words.
    async Task Busy(Func<Task> job) {
        string[] buttons = { "Get", "Paste", "Listen", "SaveSound", "SaveCopy", "Update" };
        foreach (string b in buttons) Find<Button>(b).IsEnabled = false;
        var bar = Find<ProgressBar>("Progress"); bar.IsIndeterminate = true; bar.Visibility = Visibility.Visible;
        try { await job(); }
        catch (Problem p) { if (!closed) { Show(p); Say("Please fix the box marked in red."); } }
        catch (Exception ex) { while (ex is AggregateException && ex.InnerException != null) ex = ex.InnerException; if (!closed) Say(ex.Message); }
        bar.Visibility = Visibility.Collapsed;
        foreach (string b in buttons) Find<Button>(b).IsEnabled = true;
        Find<Border>("Options").IsEnabled = Find<Button>("SaveSound").IsEnabled = Find<Button>("SaveCopy").IsEnabled = audio != null;
        EnterSaves(!Find<TextBox>("Link").IsKeyboardFocused);
    }

    // Only the 11-character video code is used, so nothing else in the pasted text reaches the tool.
    public static string VideoId(string link) {
        Uri u; link = link.Trim();
        if (!link.Contains("://")) link = "https://" + link;
        if (!Uri.TryCreate(link, UriKind.Absolute, out u)) return null;
        string host = u.Host.ToLowerInvariant();
        Match m = null;
        if (host == "youtu.be") m = Regex.Match(u.AbsolutePath, "^/([A-Za-z0-9_-]{11})/?$");
        else if (host == "youtube.com" || host.EndsWith(".youtube.com")) {
            m = Regex.Match(u.Query, "[?&]v=([A-Za-z0-9_-]{11})(&|$)");
            if (!m.Success) m = Regex.Match(u.AbsolutePath, "^/(?:shorts|live|embed)/([A-Za-z0-9_-]{11})/?$");
        }
        return m != null && m.Success ? m.Groups[1].Value : null;
    }

    // Reads "minutes:seconds:milliseconds". The last part works like decimals, so 0:01:5,
    // 0:01:50 and 0:01:500 all mean one and a half seconds. 1:23 and 1.5 work too.
    public static double? Seconds(string text) {
        string[] parts = text.Trim().Replace(',', '.').Split(':');
        if (parts.Length > 3) return null;
        if (parts.Length == 3) {
            if (!Regex.IsMatch(parts[2], "^[0-9]+$") || !Regex.IsMatch(parts[1], "^[0-9]+$")) return null;
            parts = new[] { parts[0], parts[1] + "." + parts[2] };
        }
        double total = 0;
        foreach (string p in parts) {
            double v;
            if (!double.TryParse(p, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out v)) return null;
            total = total * 60 + v;
        }
        return Math.Round(total, 3);
    }
    public static string Clock(double seconds) {
        long ms = (long)Math.Round(seconds * 1000);
        return ms / 60000 + ":" + (ms / 1000 % 60).ToString("00") + ":" + (ms % 1000).ToString("000");
    }

    async Task Get() {
        string id = VideoId(Find<TextBox>("Link").Text);
        if (id == null) throw new Exception("That doesn't look like a link to a YouTube video.");
        audio = null; Find<Border>("Options").IsEnabled = false;
        Player.StopAll();
        Directory.CreateDirectory(temp);
        foreach (string f in Directory.GetFiles(temp)) try { File.Delete(f); } catch (IOException) { }
        Say("Looking up the video…");
        string title = ""; length = 0;
        await RunTool("--ignore-config --encoding utf-8 --no-playlist --js-runtimes node --match-filters \"!is_live & duration<=3600\" -f \"bestaudio[ext=m4a]/bestaudio\" --no-simulate --progress --newline"
            + " --print \"before_dl:TITLE %(title)s\" --print \"before_dl:DURATION %(duration)s\" -o \"" + Path.Combine(temp, "audio.%(ext)s") + "\" -- https://www.youtube.com/watch?v=" + id, line => {
            if (line.StartsWith("TITLE ")) { title = line.Substring(6); Say("Getting the sound from \"" + title + "\"…"); }
            else if (line.StartsWith("DURATION ")) double.TryParse(line.Substring(9), NumberStyles.Float, CultureInfo.InvariantCulture, out length);
            else {
                var m = Regex.Match(line, @"^\[download\]\s+([\d.]+)%");
                if (m.Success) { var bar = Find<ProgressBar>("Progress"); bar.IsIndeterminate = false; bar.Value = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture); }
            }
        });
        audio = Directory.GetFiles(temp, "audio.*").FirstOrDefault(f => !f.EndsWith(".part"));
        if (audio == null) throw new Exception("Couldn't get this video. Live videos and videos over an hour aren't supported.");
        string got = audio;
        double exact = await Task.Run(() => Mp3.Length(got)); // YouTube only gives whole seconds
        if (exact > 0) length = exact;
        Ready(title);
        Say("Ready: " + title);
    }

    // Works on a copy, so the original file is never touched while editing.
    async Task OpenFile() {
        string copy = Path.Combine(temp, "audio.mp3");
        await Task.Run(() => { Directory.CreateDirectory(temp); File.Copy(file, copy, true); File.SetAttributes(copy, System.IO.FileAttributes.Normal); });
        if (closed) { CleanUp(temp); return; }
        if (!Player.CanPlay(copy)) throw new Exception("Windows can't play \"" + Path.GetFileName(file) + "\".");
        length = await Task.Run(() => Mp3.Length(copy));
        if (closed) return;
        audio = copy;
        Ready(Path.GetFileNameWithoutExtension(file));
        Say(edit != null ? "Editing \"" + edit.Name + "\". \"Save changes\" replaces it, and the old version goes to the Recycle Bin."
            : "Cut it, add fades or change its volume if you like, then press Enter to save.");
    }

    void Ready(string title) {
        Find<RadioButton>("Whole").Content = "Use the whole " + (file != null ? "sound" : "clip") + (length > 0 ? " (" + Clock(length) + ")" : "");
        if (length > 0 && length < 5) Find<TextBox>("To").Text = Clock(length);
        Find<TextBox>("SoundName").Text = Library.CleanName(title);
        Clear("RangeProblem", "From", "To"); Clear("NameProblem", "SoundName");
        saved = null;
        Find<Slider>("Loudness").Value = 100;
        Find<Border>("Options").IsEnabled = true;
        Find<TextBox>("SoundName").Focus(); Find<TextBox>("SoundName").SelectAll();
    }

    double FadeTime(string name) {
        if (Find<CheckBox>(name).IsChecked != true) return 0;
        double? v = Seconds(Find<TextBox>(name + "Time").Text);
        if (v == null || v <= 0) throw new Problem(name + "Time", "FadeProblem", "Write the fade length in seconds, like 1 or 0.5.");
        return v.Value;
    }

    // Reads one time box and rewrites it in full, so it's clear how it was understood. Empty means "ifEmpty".
    double? ReadTime(string name, double? ifEmpty) {
        var box = Find<TextBox>(name);
        double? v = box.Text.Trim() == "" ? ifEmpty : Seconds(box.Text);
        if (v == null && box.Text.Trim() != "") throw new Problem(name, "RangeProblem", "Write the time like 0:01:500 (min:sec:milsec).");
        if (v != null && box.Text != Clock(v.Value)) box.Text = Clock(v.Value);
        return v;
    }
    double ReadFrom() {
        double from = ReadTime("From", 0).Value;
        if (length > 0 && from >= length) throw new Problem("From", "RangeProblem", "The clip ends at " + Clock(length) + ", so it can't start there.");
        return from;
    }
    // An empty "to", or one past the end, means the end of the clip.
    double? ReadTo(double from) {
        double? to = ReadTime("To", length > 0 ? length : (double?)null);
        if (length > 0 && to > length) { to = length; Find<TextBox>("To").Text = Clock(length); }
        if (to <= from) throw new Problem("To", "RangeProblem", "The end has to be later than the start.");
        return to;
    }

    Cut ReadCut() {
        var cut = new Cut { Volume = Math.Round(Find<Slider>("Loudness").Value) / 100 };
        double total = length;
        if (Find<RadioButton>("Part").IsChecked == true) {
            double from = ReadFrom();
            cut.From = from; cut.To = ReadTo(from);
            total = cut.To == null ? 0 : cut.To.Value - from;
        }
        cut.FadeIn = FadeTime("FadeIn"); cut.FadeOut = FadeTime("FadeOut");
        if (total > 0 && cut.FadeIn + cut.FadeOut > total)
            throw new Problem(cut.FadeOut >= cut.FadeIn ? "FadeOutTime" : "FadeInTime", "FadeProblem", "The fades are longer than the sound, which lasts " + total.ToString("0.###", CultureInfo.InvariantCulture) + " seconds. Make them shorter.");
        return cut;
    }

    async Task Listen() {
        Cut cut = ReadCut();
        Player.StopAll();
        string target = Path.Combine(temp, "listen" + ++listens + ".mp3"), source = audio;
        await Task.Run(() => Mp3.Make(source, target, cut));
        if (!closed) Player.Start(target, cfg.Volume, null, 0);
    }

    async Task Save(bool copy) {
        Cut cut = ReadCut();
        string name = Library.CleanName(Find<TextBox>("SoundName").Text), folder = (string)Find<ComboBox>("Folder").SelectedItem;
        if (name == "") throw new Problem("SoundName", "NameProblem", "Give the sound a name.");
        // Pressing Enter twice shouldn't make two copies.
        string same = string.Join("|", name, folder, cut.From, cut.To, cut.FadeIn, cut.FadeOut, cut.Volume);
        if (same == saved && File.Exists(Added)) { Say("This sound is already saved."); return; }
        bool untouched = file != null && cut.From == null && cut.To == null && cut.FadeIn == 0 && cut.FadeOut == 0 && cut.Volume == 1;
        if (edit != null && !copy && untouched && name == edit.Name && folder == edit.Folder) { Say("Nothing has changed yet."); return; }
        string made = Path.Combine(temp, "save.mp3"), source = audio;
        // An MP3 that isn't changed is kept exactly as it is.
        await Task.Run(() => { if (untouched) File.Copy(source, made, true); else Mp3.Make(source, made, cut); });
        if (closed) return;
        if (edit != null && !copy) {
            Player.StopAll();
            Added = Library.Replace(cfg, edit, made, folder, name);
            w.Close(); return;
        }
        string target = Library.FreePath(folder, name);
        File.Move(made, target);
        Added = target; saved = same;
        if (edit == null) { cfg.AddTo = folder; cfg.Save(); }
        if (file != null) { w.Close(); return; }
        Say("Saved \"" + Path.GetFileNameWithoutExtension(target) + "\" in " + folder + ". You can now pick it from either sound list.");
    }

    async Task Update() {
        Say("Checking for an update…");
        string last = "";
        await RunTool("--ignore-config --encoding utf-8 -U", line => { if (line.Trim() != "") last = line; });
        Say(last.Contains("up to date") ? "The YouTube tool is already up to date." : last.StartsWith("Updated") ? "The YouTube tool was updated." : last);
    }

    void StopTool() {
        var p = running;
        if (p == null) return;
        // The tool runs as two linked programs; /T closes both.
        try { if (!p.HasExited) Process.Start(new ProcessStartInfo("taskkill", "/F /T /PID " + p.Id) { CreateNoWindow = true, UseShellExecute = false }).WaitForExit(3000); } catch (Exception) { }
    }

    async Task RunTool(string args, Action<string> onLine) {
        if (!File.Exists(Tool)) throw new Exception("yt-dlp.exe is missing from the app's folder. YouTube import needs it.");
        string error = "";
        var p = new Process { StartInfo = new ProcessStartInfo(Tool, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 } };
        DataReceivedEventHandler read = (o, e) => {
            if (e.Data == null) return;
            if (e.Data.StartsWith("ERROR:")) error = e.Data;
            w.Dispatcher.BeginInvoke(new Action(() => { if (!closed) onLine(e.Data); }));
        };
        p.OutputDataReceived += read; p.ErrorDataReceived += read;
        p.Start(); running = p;
        p.BeginOutputReadLine(); p.BeginErrorReadLine();
        await Task.Run(() => p.WaitForExit());
        await w.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background); // let the last lines arrive
        running = null;
        if (p.ExitCode != 0 && !closed)
            throw new Exception(error == "" ? "The YouTube tool stopped unexpectedly." : "YouTube said: " + Regex.Replace(error, @"^ERROR:\s*(\[[^\]]*\]\s*)?([\w-]{11}:\s*)?", "") + "\nIf this keeps happening, try \"Update YouTube tool\".");
    }
}
