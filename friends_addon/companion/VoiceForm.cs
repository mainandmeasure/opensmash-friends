// SPDX-License-Identifier: GPL-3.0-or-later
// MICROPHONE + SPEAKERS: which ones a call uses, with a bar that moves when the microphone hears something and a test sound.
// The microphone is open only while this window or a call is, and what it hears here goes nowhere.
#nullable enable
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    /// <summary>this PC's microphones or speakers, as Windows names them. Id stays the same when others come and go</summary>
    sealed unsafe record SoundDevice(uint Number, string Id, string Name)
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
        struct Caps { public ushort Maker, Product; public uint Version; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name; public uint Formats; public ushort Channels, Reserved; public uint Support; }
        [DllImport("winmm.dll")] static extern uint waveInGetNumDevs();
        [DllImport("winmm.dll")] static extern uint waveOutGetNumDevs();
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern int waveInGetDevCapsW(nint device, out Caps caps, int size);
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern int waveOutGetDevCapsW(nint device, out Caps caps, int size);
        [DllImport("winmm.dll")] static extern int waveInMessage(nint device, uint message, nint a, nint b);
        [DllImport("winmm.dll")] static extern int waveOutMessage(nint device, uint message, nint a, nint b);

        public static List<SoundDevice> All(bool microphones)
        {
            var all = new List<SoundDevice>();
            uint count = microphones ? waveInGetNumDevs() : waveOutGetNumDevs();
            for (uint i = 0; i < count; i++)
            {
                Caps caps;   // (waveIn's is the same without the last field)
                int size = Marshal.SizeOf<Caps>() - (microphones ? 4 : 0);
                if ((microphones ? waveInGetDevCapsW((nint)i, out caps, size) : waveOutGetDevCapsW((nint)i, out caps, size)) != 0) continue;
                string id = "";
                int bytes = 0;   // DRV_QUERYFUNCTIONINSTANCEIDSIZE, then DRV_QUERYFUNCTIONINSTANCEID
                if ((microphones ? waveInMessage((nint)i, 0x812, (nint)(&bytes), 0) : waveOutMessage((nint)i, 0x812, (nint)(&bytes), 0)) == 0 && bytes is > 2 and < 600)
                {
                    var text = new char[bytes / 2 + 1];
                    fixed (char* t = text) if ((microphones ? waveInMessage((nint)i, 0x811, (nint)t, bytes) : waveOutMessage((nint)i, 0x811, (nint)t, bytes)) == 0) id = new string(t);
                }
                all.Add(new SoundDevice(i, id.Length is > 0 and <= 200 ? id : caps.Name ?? "", Full(id, microphones) is { Length: > 0 } full ? full : caps.Name ?? "?"));
            }
            return all;
        }

        // (winmm cuts names after 31 letters: Windows has them whole beside the id)
        static string Full(string id, bool microphones)
        {
            int at = id.LastIndexOf('{');
            if (at < 0) return "";
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\" + (microphones ? "Capture" : "Render") + "\\" + id[at..] + @"\Properties");
                string what = k?.GetValue("{a45c254e-df1c-4efd-8020-67d146a850e0},2") as string ?? "", of = k?.GetValue("{b3f8fa53-0004-438e-9003-51a46e139bfc},6") as string ?? "";
                return what.Length == 0 ? "" : of.Length == 0 ? what : what + " (" + of + ")";
            }
            catch (Exception e) when (e is System.Security.SecurityException or IOException or UnauthorizedAccessException) { return ""; }
        }

        /// <summary>the number of the chosen one; Windows' default for "" and for one that is not plugged in now</summary>
        public static uint Find(string id, bool microphone) => id.Length > 0 && All(microphone).FirstOrDefault(d => d.Id == id) is { } d ? d.Number
            : microphone && Auto(All(true), Preferred()) is { } one ? one.Number : uint.MaxValue;

        // Windows' own choice, by its number; -1: it does not say
        static unsafe int Preferred() { int number = -1, how = 0; return waveInMessage(-1, 0x2015, (nint)(&number), (nint)(&how)) == 0 ? number : -1; }   // DRVM_MAPPER_PREFERRED_GET

        /// <summary>The microphone for a player who chose none: Windows' own, but not one that only carries something while somebody plays
        /// this PC from afar (Parsec, Steam Streaming), nor what the speakers play; then the first real one. null: there is none</summary>
        public static SoundDevice? Auto(List<SoundDevice> all, int preferred)
        {
            static bool Is(SoundDevice d, params string[] what) => what.Any(w => d.Name.Contains(w, StringComparison.OrdinalIgnoreCase));
            static bool Real(SoundDevice d) => !Is(d, "parsec", "steam streaming", "stereo mix", "what u hear");
            var own = all.FirstOrDefault(d => d.Number == preferred);
            return own != null && Real(own) ? own : all.FirstOrDefault(Real) ?? own ?? all.FirstOrDefault();
        }
        public static SoundDevice? Auto() => Auto(All(true), Preferred());
        /// <summary>the name a player knows it by: "Shure MV6", not "Microphone (2- Shure MV6)"</summary>
        public static string Short(string name)
        {
            int from = name.IndexOf('('), to = name.LastIndexOf(')');
            string of = from > 0 && to > from + 1 ? name[(from + 1)..to].Trim() : name;
            int dash = of.IndexOf("- ");
            return dash is > 0 and < 4 && of[..dash].All(char.IsDigit) ? of[(dash + 2)..] : of;
        }

        /// <summary>Windows' privacy settings keep programs like this one from the microphone: it is there, and hears nothing</summary>
        public static bool Blocked()
        {
            const string key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";
            try
            {
                foreach (var (root, path) in new[] { (Registry.LocalMachine, key), (Registry.CurrentUser, key), (Registry.CurrentUser, key + @"\NonPackaged") })
                    using (var k = root.OpenSubKey(path)) if (k?.GetValue("Value") is string v && v.Equals("Deny", StringComparison.OrdinalIgnoreCase)) return true;
            }
            catch (Exception e) when (e is System.Security.SecurityException or IOException or UnauthorizedAccessException) { }
            return false;
        }
    }

    sealed class VoiceForm : Sheet
    {
        sealed class Bar : Panel { public Bar() { DoubleBuffered = true; BackColor = Color.Transparent; } }

        readonly Func<Voice?> _voice;   // the one that is open now: the call's, or this window's own
        readonly System.Windows.Forms.Timer _timer = new() { Interval = 50 };
        readonly Bar _bar = new() { Name = "level" };
        readonly Label _says;
        readonly PickBox _mic, _out;
        float _level, _peak;
        bool _heard, _filling, _asksKey;
        readonly Button _key;
        readonly System.Windows.Forms.Timer _save = new() { Interval = 400 };   // (after the last movement of a slider)
        DateTime _since = DateTime.UtcNow;

        /// <summary>choose: a new pair, "" for Windows' default. test: a sound in the chosen speakers</summary>
        public VoiceForm(Icon icon, string mic, string speakers, float scale, Func<Voice?> voice, Action<string, string> choose, Action<bool> hear, Action test, Action<string> open) : base("Microphone + speakers", 480, scale)
        {
            _voice = voice;
            Icon = icon;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.CenterScreen;
            int width = Wide, gap = (int)(8 * S);
            _mic = new PickBox(width, S) { Name = "microphone" }; _out = new PickBox(width, S) { Name = "speakers" };
            void List(ComboBox box, bool microphones, string chosen)
            {
                Fill(box, microphones, chosen);
                box.DropDown += (_, _) => Fill(box, microphones, Id(box));   // (one that was plugged in just now is there too)
                box.SelectedIndexChanged += (_, _) => { if (_filling) return; _heard = false; _peak = 0; _since = DateTime.UtcNow; choose(Id(_mic), Id(_out)); };
                Add(box);
            }
            void Slide(string name, string label, int most, int now, Func<int, string> shown, Func<VoiceTune, int, VoiceTune> set)
            {
                var text = Words(label + ": " + shown(now), 13, Theme.Muted);
                text.Margin = new Padding(0, gap, 0, 0);
                var bar = new SlideBar { Name = name, Minimum = 0, Maximum = most, SmallChange = 5, LargeChange = 10, Size = new Size(width, (int)(26 * S)), Margin = new Padding(0, gap / 4, 0, 0), Value = Math.Clamp(now, 0, most), AccessibleName = label };
                bar.ValueChanged += (_, _) => { text.Text = label + ": " + shown(bar.Value); Voice.Tuned = set(Voice.Tuned, bar.Value); _save.Stop(); _save.Start(); };
                Add(bar);
            }
            SwitchBox Turn(string name, string text, bool on, Action<bool> does)
            {
                var b = Add(new SwitchBox(width, S) { Name = name, Text = text, Checked = on });
                b.CheckedChanged += (_, _) => does(b.Checked);
                return b;
            }
            _save.Tick += (_, _) => { _save.Stop(); choose(Id(_mic), Id(_out)); };
            FormClosing += (_, _) => { if (_save.Enabled) { _save.Stop(); choose(Id(_mic), Id(_out)); } };
            var tuned = Voice.Tuned;

            Title("MICROPHONE: WHAT YOUR FRIENDS HEAR");
            List(_mic, true, mic);
            _bar.Size = new Size(width, (int)(16 * S)); _bar.Margin = new Padding(0, (int)(12 * S), 0, 0);
            _bar.Paint += (_, e) =>
            {   // (a row of small lights, as on a mixer)
                Modern.Smooth(e.Graphics);
                const int Lights = 40;
                float step = _bar.Width / (float)Lights, high = _bar.Height;
                bool speaking = _voice() is { Speaking: true };
                for (int i = 0; i < Lights; i++)
                {
                    float at = i / (float)Lights;
                    bool on = _level > at + .001f;
                    Color c = !on ? Modern.Edge : !speaking ? Modern.Mix(Modern.Cyan, Color.White, .35f) : at > .85f ? Theme.Accent : at > .7f ? Theme.Warn : Modern.Cyan;
                    Modern.Fill(e.Graphics, new RectangleF(i * step, 0, step - 3 * S, high), 2 * S, c);
                }
            };
            Add(_bar);
            _says = Words("", 13, Theme.Muted); _says.Name = "says"; _says.MinimumSize = new Size(0, (int)(38 * S)); _says.Margin = new Padding(0, gap, 0, 0);
            Title("SPEAKERS OR HEADSET: WHERE YOU HEAR THEM");
            List(_out, false, speakers);
            Slide("out-volume", "Friends' volume", 300, tuned.Speakers, v => v + " %", (t, v) => t with { Speakers = v });
            Pill("test", "PLAY A TEST SOUND", false, test);
            Title("MORE");
            Slide("mic-volume", "Microphone volume", 300, tuned.Microphone, v => v + " %", (t, v) => t with { Microphone = v });
            Slide("sense", "Sends your voice", 100, tuned.Sense, v => v >= 100 ? "everything, background noise too" : v > 65 ? "quiet speech too" : v >= 35 ? "when you talk (best for most)" : "only when you talk loudly", (t, v) => t with { Sense = v });
            _key = Pill("key", "", false, () => { _asksKey = !_asksKey; KeyText(); });
            KeyText();
            Turn("near", "Proximity voice: distance and direction in matches", tuned.Near != 0, on => { Voice.Tuned = Voice.Tuned with { Near = on ? 1 : 0 }; _save.Stop(); _save.Start(); });
            Turn("funny", "Funny voices: your friends sound funny in matches", tuned.Funny != 0, on => { Voice.Tuned = Voice.Tuned with { Funny = on ? VoiceFx.Some : VoiceFx.Off }; _save.Stop(); _save.Start(); });
            Turn("hear", "Hear myself, the way friends hear me (use a headset)", false, hear);
            Words("While knocked out you can listen. Your mic returns on respawn unless you muted it.", 12, Theme.Muted);
            Pill("privacy", "WINDOWS' MICROPHONE PERMISSION", false, () => open("ms-settings:privacy-microphone"));
            Pill("done", "DONE", true, Close, 14);
            _timer.Tick += (_, _) => Look();
            _timer.Start();
            Look();
        }

        public static string Key(int key) => (Keys)key switch { Keys.XButton1 => "MOUSE BUTTON 4", Keys.XButton2 => "MOUSE BUTTON 5", Keys.MButton => "THE MOUSE WHEEL", >= Keys.D0 and <= Keys.D9 => ((char)key).ToString(), Keys.ShiftKey => "SHIFT", Keys.ControlKey => "CTRL", Keys.Menu => "ALT", Keys.Oemtilde => "THE KEY LEFT OF 1", var k => k.ToString().ToUpperInvariant() };

        void KeyText() => _key.Text = _asksKey ? "PRESS THE KEY OR SIDE MOUSE BUTTON (ESC: NO KEY)" : Voice.Tuned.Key == 0 ? "PUSH TO TALK: OFF" : "PUSH TO TALK: HOLD " + Key(Voice.Tuned.Key);

        void Hold(int key)
        {
            if (key != 0 && !VoiceTune.CanHold(key)) return;
            _asksKey = false;
            Voice.Tuned = Voice.Tuned with { Key = key };
            KeyText();
            _save.Stop(); _save.Start();
        }

        // (before the buttons and lists see it: space and the arrows can be the key as well)
        protected override bool ProcessCmdKey(ref Message m, Keys k)
        {
            if (_asksKey) { Hold((k & Keys.KeyCode) == Keys.Escape ? 0 : (int)(k & Keys.KeyCode)); return true; }
            if (k == Keys.Escape) { Close(); return true; }
            return base.ProcessCmdKey(ref m, k);
        }

        // (the pointer is over a button or a list, not over the window itself)
        sealed class Sides : IMessageFilter
        {
            readonly VoiceForm _form;
            public Sides(VoiceForm form) => _form = form;
            public bool PreFilterMessage(ref Message m)
            {
                if (!_form._asksKey || m.Msg is not (0x20B or 0x207)) return false;   // WM_XBUTTONDOWN, WM_MBUTTONDOWN
                _form.Hold(m.Msg == 0x207 ? 4 : (((long)m.WParam >> 16) & 0xffff) == 1 ? 5 : 6);
                return true;
            }
        }
        Sides? _sides;
        protected override void OnShown(EventArgs e) { base.OnShown(e); Application.AddMessageFilter(_sides = new Sides(this)); }
        protected override void OnFormClosed(FormClosedEventArgs e) { if (_sides != null) Application.RemoveMessageFilter(_sides); _sides = null; base.OnFormClosed(e); }

        sealed record Item(string Id, string Name) { public override string ToString() => Name; }
        static string Id(ComboBox box) => (box.SelectedItem as Item)?.Id ?? "";

        void Fill(ComboBox box, bool microphones, string chosen)
        {
            _filling = true;
            try
            {
                var all = SoundDevice.All(microphones);
                box.Items.Clear();
                box.Items.Add(new Item("", all.Count == 0 ? microphones ? "No microphone was found" : "No speakers were found" : "Windows' default"));
                foreach (var d in all) box.Items.Add(new Item(d.Id, d.Name));
                if (chosen.Length > 0 && all.All(d => d.Id != chosen)) box.Items.Add(new Item(chosen, "The chosen one (not plugged in: Windows' default is used)"));
                box.SelectedIndex = Math.Max(0, box.Items.Cast<Item>().ToList().FindIndex(i => i.Id == chosen));
            }
            finally { _filling = false; }
        }

        void Look()
        {
            var v = _voice();
            // (from the quietest that counts to a loud voice, as the ear has it)
            float now = v is { HasMicrophone: true } ? Math.Clamp((float)(Math.Log10(Math.Max(1, v.Level)) - 1.5) / 2.5f, 0, 1) : 0;
            _level = Math.Max(now, _level * .85f);
            _peak = Math.Max(_peak, now);
            if (_peak > .4f) _heard = true;
            string says = SoundDevice.Blocked() ? "Windows does not let programs use the microphone. Press WINDOWS' MICROPHONE PERMISSION below and turn on \"Let desktop apps access your microphone\"."
                : v is not { HasMicrophone: true } ? "This microphone does not open. Plug it in, or choose another one."
                : v.Muted ? "You are muted: My Mic in the quick menu turns the microphone on (hold Start in the game)."
                : v.Speaking ? "Your friends hear this."
                : _heard && Voice.Tuned.Key != 0 ? "It hears you. Friends hear you while you hold " + Key(Voice.Tuned.Key) + "."
                : _heard ? "It hears you." : DateTime.UtcNow - _since > TimeSpan.FromSeconds(6) ? "Nothing is heard. Choose another microphone, or look for a mute button on your headset." : "Say something: the bar moves when it hears you.";
            if (_says.Text != says) _says.Text = says;
            _bar.Invalidate();
        }

        protected override void Dispose(bool disposing) { if (disposing) { _timer.Dispose(); _save.Dispose(); } base.Dispose(disposing); }
    }
}
