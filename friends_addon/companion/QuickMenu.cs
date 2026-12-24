// SPDX-License-Identifier: GPL-3.0-or-later
// The quick menu: Start held for two seconds, anywhere in the game. Six rows and the friends, nothing else. The controller is
// route\quick.c's, the drawing the game's own (GameHud). What it shows is what is so now, and what is changed counts at once.
#nullable enable
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    /// <summary>what the menu shows. Friends: who is there now, with the ones in this voice chat first</summary>
    sealed record QuickState(bool Mic, int Volume, bool Funny, IReadOnlyList<(string Name, string Line, bool Here)> Friends)
    {
        /// <summary>the microphones, the first one "by itself"; which one is used; what is wrong with it ("": nothing); how loud it is now, 0 to 5 (-1: it is closed)</summary>
        public IReadOnlyList<string> Mics { get; init; } = Array.Empty<string>();
        public int MicAt { get; init; }
        public string MicWrong { get; init; } = "";
        public int Level { get; init; } = -1;
        /// <summary>Discord hears this player; null: it is not open</summary>
        public bool? Discord { get; init; }
        /// <summary>an invite that waits for an answer, and whose ("": none)</summary>
        public string Invite { get; init; } = "";
        public string InviteFrom { get; init; } = "";
        /// <summary>the friends this player does not want to hear now</summary>
        public IReadOnlyCollection<string> Silent { get; init; } = Array.Empty<string>();
    }

    interface IQuickHost
    {
        QuickState Quick { get; }
        void QuickMic(bool on);
        /// <summary>that one of Mics; false: that is another one by now</summary>
        void QuickMicrophone(int which, string name);
        void QuickSilence(string friend, bool silent);
        void QuickVolume(int percent);
        void QuickFunny(bool on);
        /// <summary>Discord's own Mute button is pressed, once</summary>
        void QuickDiscord(bool hears);
        /// <summary>the menu is open: what Discord says is looked at now and then</summary>
        void QuickLook();
        /// <summary>true: their PC has it</summary>
        Task<bool> QuickInvite(string friend);
        /// <summary>that invite: come, or not now</summary>
        void QuickAnswer(string invite, bool yes);
        /// <summary>what is on the Start button of the controller that plays</summary>
        string QuickButton { get; }
        /// <summary>the game takes the letters of the buttons, not their places</summary>
        bool QuickLabels { get; }
    }

    enum QuickKey { Up = 1, Down, Left, Right, Yes, Back }

    /// <summary>which row is chosen and what a button does there: no drawing and no game in it</summary>
    sealed class QuickRows
    {
        public const int Mic = 0, Which = 1, Volume = 2, Funny = 3, Discord = 4, People = 5, Count = 6, Seen = 6, Wait = 600;
        public static readonly int[] Steps = { 0, 40, 70, 100, 150, 200 };
        readonly IQuickHost _host;
        readonly Dictionary<string, bool> _sent = new();   // (false: on its way)
        readonly HashSet<string> _failed = new();
        string _who = "";                                  // the friend who is shown as chosen: the list changes under the menu
        public int At { get; private set; }
        public bool InPeople { get; private set; }
        /// <summary>a match is on: nobody is invited out of one</summary>
        public bool Match { get => _match; set { _match = value; if (value) InPeople = false; } }
        bool _match;
        public int Person { get; private set; }
        public int First { get; private set; }

        // a player steps through the microphones: the one they stop at is opened, not each on the way
        int _to = -1;
        string _name = "";
        long _when;
        public int MicAt(QuickState now) => _to >= 0 && _to < now.Mics.Count && now.Mics[_to] == _name ? _to : now.MicAt;
        public void Tick(bool at_once = false)
        {
            if (_to < 0 || !at_once && Environment.TickCount64 < _when) return;
            var (to, now) = (_to, _host.Quick);
            _to = -1;
            if (to < now.Mics.Count && now.Mics[to] == _name && to != now.MicAt) _host.QuickMicrophone(to, _name);
        }

        public QuickRows(IQuickHost host) { _host = host; }
        /// <summary>the menu was opened while an invite waits: it asks about that one first, and a press on A is a yes</summary>
        public string Asked { get; private set; } = "";
        public bool Declines { get; private set; }
        public void Open() { Tick(true); (At, Person, First, InPeople, Declines) = (0, 0, 0, false, false); Asked = Match ? "" : _host.Quick.Invite; _sent.Clear(); _failed.Clear(); }
        public bool Failed(string friend) => _failed.Contains(friend);
        /// <summary>null: not invited; false: on its way; true: it arrived</summary>
        public bool? Sent(string friend) => _sent.TryGetValue(friend, out var there) ? there : null;
        async void Invite(string friend)
        {
            _sent[friend] = false;
            _failed.Remove(friend);
            bool there = false;
            try { there = await _host.QuickInvite(friend); } catch (Exception e) when (e is InvalidOperationException or IOException) { }
            if (!_sent.ContainsKey(friend)) return;   // (the menu was opened anew)
            if (there) _sent[friend] = true; else { _sent.Remove(friend); _failed.Add(friend); }
        }
        /// <summary>the chosen friend stays the chosen one when others come and go; false: that one is gone, and another is shown</summary>
        public bool Follow(QuickState now)
        {
            if (!InPeople) return true;
            int at = -1, n = now.Friends.Count;
            for (int i = 0; i < n && at < 0; i++) if (now.Friends[i].Name == _who) at = i;
            Person = at >= 0 ? at : Math.Clamp(Person, 0, Math.Max(0, n - 1));
            First = Math.Clamp(First, Math.Max(0, Person - Seen + 1), Person);
            bool same = at >= 0 || _who == "";
            _who = n > 0 ? now.Friends[Person].Name : "";
            return same;
        }
        public static int Bars(int percent) { int best = 0; for (int i = 1; i < Steps.Length; i++) if (Math.Abs(Steps[i] - percent) < Math.Abs(Steps[best] - percent)) best = i; return best; }

        /// <summary>false: the menu closes</summary>
        public bool Press(QuickKey key)
        {
            var now = _host.Quick;
            if (Asked.Length > 0 && (Match || now.Invite != Asked)) { Asked = ""; return true; }   // (it ended meanwhile: the press was for it, and does nothing else)
            if (Asked.Length > 0)
            {
                if (key is QuickKey.Up or QuickKey.Down) Declines = key == QuickKey.Down;
                else if (key == QuickKey.Yes) { _host.QuickAnswer(Asked, !Declines); return false; }
                return key != QuickKey.Back;
            }
            if (InPeople)
            {
                int n = now.Friends.Count;
                bool same = Follow(now);
                if (key == QuickKey.Left || key == QuickKey.Yes && n == 0) InPeople = false;
                else if (key == QuickKey.Up && Person > 0) Person--;
                else if (key == QuickKey.Down && Person < n - 1) Person++;
                else if (key == QuickKey.Yes && same && now.Friends[Person] is var f)
                {
                    if (f.Here) _host.QuickSilence(f.Name, !now.Silent.Contains(f.Name));
                    else if (Sent(f.Name) == null) Invite(f.Name);
                }
                if (n > 0) _who = now.Friends[Person].Name;
                First = Math.Clamp(First, Math.Max(0, Person - Seen + 1), Person);
                return key != QuickKey.Back;
            }
            switch (key)
            {
                case QuickKey.Back: Tick(true); return false;
                case QuickKey.Up: At = Math.Max(0, At - 1); break;
                case QuickKey.Down: At = Math.Min(Count - 1, At + 1); break;
                default:
                    bool? to = key switch { QuickKey.Left => false, QuickKey.Right => true, _ => null };
                    if (At == Mic) { if ((to ?? !now.Mic) != now.Mic) _host.QuickMic(!now.Mic); }
                    else if (At == Funny) { if ((to ?? !now.Funny) != now.Funny) _host.QuickFunny(!now.Funny); }
                    else if (At == Discord) { if (now.Discord is { } hears && (to ?? !hears) != hears) _host.QuickDiscord(!hears); }
                    else if (At == Which && now.Mics.Count > 1)
                    {
                        int n = now.Mics.Count;
                        _to = (MicAt(now) + (to == false ? n - 1 : 1)) % n;
                        (_name, _when) = (now.Mics[_to], Environment.TickCount64 + Wait);
                    }
                    else if (At == Volume && to is { } louder)
                    {
                        int step = Bars(now.Volume), next = Math.Clamp(step + (louder ? 1 : -1), 0, Steps.Length - 1);
                        if (next != step) _host.QuickVolume(Steps[next]);
                    }
                    else if (At == People && key != QuickKey.Left && !Match) (InPeople, Person, First, _who) = (true, 0, 0, now.Friends.Count > 0 ? now.Friends[0].Name : "");
                    break;
            }
            return true;
        }
    }

    /// <summary>the memory shared with route\quick.c</summary>
    sealed class QuickLink : IDisposable
    {
        const int Events = 32, Head = 32, Size = Head + Events * 4;
        MemoryMappedFile? _file;
        MemoryMappedViewAccessor? _view;
        int _process, _seen, _close;
        long _again;

        public bool Attach(int process)
        {
            if (process != _process) { Dispose(); _process = process; _again = 0; }
            if (_view != null) return true;
            if (process == 0 || Environment.TickCount64 < _again) return false;
            _again = Environment.TickCount64 + 2000;
            try
            {
                _file = MemoryMappedFile.OpenExisting("Local\\osf_quick_" + process, MemoryMappedFileRights.ReadWrite);
                _view = _file.CreateViewAccessor(0, Size);
                if (_view.ReadInt32(0) != 0x3151534F) { Shut(); return false; }   // "OSQ1"
                _seen = _view.ReadInt32(24);
                _close = _view.ReadInt32(12);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Shut(); return false; }
        }

        public void Beat(bool labels) { _view?.Write(8, labels ? 1 : 0); _view?.Write(4, Environment.TickCount | 1); }
        public bool Open => _view is { } v && (v.ReadInt32(20) & 1) != 0;
        /// <summary>0 to 1: how far Start has been held</summary>
        public float Held => _view is { } v && v.ReadInt32(16) is not 0 and var since ? Math.Clamp(unchecked(Environment.TickCount - since) / (float)Math.Max(1, v.ReadInt32(28)), 0, 1) : 0;
        public void Close() => _view?.Write(12, ++_close);
        public IEnumerable<QuickKey> Keys()
        {
            if (_view is not { } v) yield break;
            int n = v.ReadInt32(24);
            if (unchecked(n - _seen) > Events) _seen = n - Events;
            for (; _seen != n; _seen++) yield return (QuickKey)v.ReadInt32(Head + (int)((uint)_seen % Events) * 4);
        }
        void Shut() { _view?.Dispose(); _file?.Dispose(); _view = null; _file = null; }
        public void Dispose() { Shut(); _process = 0; }
    }

    /// <summary>its pictures and where they are. All words are pictures that stay; what changes are plain areas and switches, at once</summary>
    sealed class QuickPanel
    {
        const int First = HudLink.Shared, Title = First, Row = First + 1, On = First + 7, Off = First + 8, Foot = First + 9, People = First + 10, NoMic = First + 11, Later = First + 12, Hint = First + 13, Name = First + 14, Mics = Name + QuickRows.Seen;
        const int MicPictures = HudLink.Images - Mics;   // (more microphones than that: their pictures take turns)
        const float Wide = 620, X = 960 - Wide / 2, Top = 380, Step = 92, RowHigh = 84, High = 742, Middle = 76;
        readonly HudLink _link;
        readonly IQuickHost _host;
        readonly QuickRows _rows;
        readonly string[] _drawn = new string[HudLink.Images];
        static readonly string Signs = new InstalledFontCollection().Families.Any(f => f.Name == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
        uint _at;
        bool _open;

        public QuickPanel(HudLink link, IQuickHost host) { (_link, _host) = (link, host); _rows = new QuickRows(host); }
        /// <summary>another game: it has none of the pictures</summary>
        public void Forget() { Array.Clear(_drawn); _open = false; _ready = 0; }
        public void Close() { _open = false; _rows.Tick(true); }

        int _ready;
        long _next;
        /// <summary>The game stands still for a moment at each new picture. So they are made one after the other in its menus, long before
        /// anybody asks for them, and none is made in a match.</summary>
        public bool Ready(List<HudSprite> to)
        {
            if (_ready >= HudLink.Images - First) return false;
            long now = Environment.TickCount64;
            if (_ready == 0) { Pictures(_host.Quick, false); Need(Hint, "h" + _host.QuickButton, () => HintOf(_host.QuickButton)); }
            while (_ready > 0 && _ready < HudLink.Images - First && _drawn[First + _ready] == null) _ready++;   // (nothing there to show)
            if (now >= _next) { _ready++; _next = now + 700; }
            to.Add(HudSprite.Still(First + Math.Clamp(_ready - 1, 0, HudLink.Images - First - 1), 0, 0, 8, 8, alpha: 0));   // (not seen)
            return true;
        }

        void Need(int slot, string what, Func<Bitmap> draw)
        {
            if (_drawn[slot] == what) return;
            using var b = draw();
            _link.Picture(slot, b);
            _drawn[slot] = what;
        }

        void Pictures(QuickState s, bool match)
        {
            string button = _host.QuickButton;
            Need(Title, "t", () => Words("", "Friends", "", 44, true));
            Need(Row + 0, "m1", () => Words("\uE720", "My Mic", ""));
            Need(NoMic, "m0", () => Words("\uF781", "My Mic", ""));
            Need(Later, "later", () => Words("\uE716", "Play Together", "after this match"));
            Need(Row + 2, "v", () => Words("\uE767", "Friends' Volume", ""));
            Need(Row + 3, "f", () => Words("\uE76E", "Funny Voices", ""));
            int here = s.Friends.Count(f => f.Here), n = s.Friends.Count;
            string who = n == 0 ? "nobody online" : here > 0 ? here + " here, " + n + " online" : n + " online";
            // (no new picture in a match: the game would stand still for it)
            string discord = s.Discord == null ? "Discord is closed" : "";
            if (!match || _drawn[Row + 4] == null) Need(Row + 4, "d" + discord, () => Words("\uE7F6", "Discord Hears Me", discord));
            if (!match) Need(Row + 5, "p" + who, () => Words("\uE716", "Play Together", who, more: true));
            for (int i = 0; i < Math.Min(MicPictures, s.Mics.Count); i++) if (!match) Microphone(s, i);
            if (s.MicWrong.Length > 0 || s.Mics.Count == 0) Need(Row + 1, "w" + s.MicWrong, () => Words("\uE720", "Microphone", s.MicWrong.Length > 0 ? s.MicWrong : "none found"));
            Need(On, "on", () => Switch(true));
            Need(Off, "off", () => Switch(false));
            Need(Foot, "b" + button, () => Words("", button + " closes this", "", 26));
            if (s.Invite.Length == 0) Need(People, "who", () => Words("", "Play Together", "", 44, true));
            else if (!match)
            {
                Need(People, "from" + s.InviteFrom, () => Words("", s.InviteFrom + " Invites You", "", 44, true));
                Need(Name, "join", () => Words("\uE73E", "Join", ""));
                Need(Name + 1, "notnow", () => Words("\uE711", "Not Now", ""));
            }
        }

        int Microphone(QuickState s, int i)
        {
            string name = s.Mics[i];
            Need(Mics + i % MicPictures, "x" + name, () => Words("\uE713", "Microphone", name, more: true));
            return Mics + i % MicPictures;
        }

        /// <summary>while Start is held: a small bar that fills, and the pictures are made ready behind it</summary>
        public void Holding(List<HudSprite> to, float held, int hold, bool match)
        {
            Pictures(_host.Quick, match);
            if (!match) for (int i = First; i < HudLink.Images; i++) if (_drawn[i] != null && i != Hint) to.Add(HudSprite.Still(i, 0, 0, 8, 8, alpha: 0));   // (not seen: the game makes them now)
            if (held * hold < 400) return;
            float done = Math.Clamp((held * hold - 400) / Math.Max(1, hold - 500), 0, 1);
            Pill(to, 1);
            const float wide = 330;
            to.Add(HudSprite.Still(-1, 0, 372, wide, 10, 0xff5a5a64));
            to.Add(HudSprite.Still(-1, -wide / 2 + wide * done / 2, 372, Math.Max(1, wide * done), 10, 0xff78ef40));
        }

        /// <summary>once in a while until it was opened for the first time: how to</summary>
        public void Teach(List<HudSprite> to) => Pill(to, 1);
        void Pill(List<HudSprite> to, float alpha)
        {
            string button = _host.QuickButton;
            Need(Hint, "h" + button, () => HintOf(button));
            to.Add(HudSprite.Still(Hint, 0, 396, 400, 100, alpha: alpha));
        }

        public void Begin(bool match = false) { _host.QuickLook(); _rows.Match = match; _rows.Open(); _at = (uint)Environment.TickCount | 1; _open = true; }
        public bool Press(QuickKey key) => _rows.Press(key);

        public void Show(List<HudSprite> to, bool match)
        {
            if (!_open) Begin(match);
            _host.QuickLook();
            var s = _host.Quick;
            Pictures(s, match);
            _rows.Match = match;
            _rows.Tick();
            _rows.Follow(s);
            int from = to.Count;
            void Put(int image, float x, float y, float wide, float high, uint colour = 0xffffffff, float alpha = 1) => to.Add(HudSprite.Still(image, x, y, wide, high, colour, alpha));
            float high = High, middle = Middle;
            Put(-1, X, middle, Wide, high, 0xff0c0a0a, .94f);
            Put(-1, 960 - Wide + 4, middle, 8, high, 0xff1200e6);
            void Chosen(float y) => Put(-1, X + 4, y, Wide - 8, RowHigh, 0xff1200e6);
            void Picture(int image, float y) => Put(image, X + 14, y, Wide - 28, RowHigh);
            void Turn(bool on, float y) => Put(on ? On : Off, 960 - 92, y, 112, 56);
            if (_rows.Asked.Length > 0 && s.Invite == _rows.Asked && !match)
            {
                Picture(People, Top + 25);
                Chosen(_rows.Declines ? Top - 70 - Step : Top - 70);
                Picture(Name, Top - 70); Picture(Name + 1, Top - 70 - Step);
            }
            else if (_rows.InPeople)
            {
                Need(People, "who", () => Words("", "Play Together", "", 44, true));
                Picture(People, Top + 25);
                float y = Top - 70;
                for (int i = _rows.First; i < Math.Min(s.Friends.Count, _rows.First + QuickRows.Seen); i++, y -= Step)
                {
                    var (name, line, here) = s.Friends[i];
                    bool silent = here && s.Silent.Contains(name);
                    string now = here ? silent ? i == _rows.Person ? "muted. A: hear them" : "muted" : i == _rows.Person ? "here with you. A: mute" : "here with you" : _rows.Sent(name) is { } there ? there ? "Invited!" : "Inviting..." : _rows.Failed(name) ? "did not arrive. A: again" : i == _rows.Person ? "Press A to invite" : line;
                    int slot = Name + i % QuickRows.Seen;
                    Need(slot, name + "|" + now, () => Words(silent ? "\uE74F" : here ? "\uE73E" : "\uE77B", name, now));
                    if (i == _rows.Person) Chosen(y);
                    Picture(slot, y);
                }
                if (s.Friends.Count == 0) { Need(Name, "none", () => Words("\uE77B", "Nobody is online", "yet")); Picture(Name, y); }
            }
            else
            {
                Picture(Title, Top + 25);
                for (int i = 0; i < QuickRows.Count; i++)
                {
                    float y = Top - 70 - i * Step;
                    if (i == _rows.At) Chosen(y);
                    Picture(i == QuickRows.Mic && !s.Mic ? NoMic : i == QuickRows.Which && s.MicWrong.Length == 0 && s.Mics.Count > 0 ? Microphone(s, Math.Clamp(_rows.MicAt(s), 0, s.Mics.Count - 1)) : i == QuickRows.Count - 1 && match ? Later : Row + i, y);
                    if (i == QuickRows.Mic)
                    {
                        Turn(s.Mic, y);
                        for (int b = 1; s.Mic && s.Level >= 0 && b <= 5; b++) Put(-1, 960 - 272 + b * 18, y, 11, 10 + b * 6, b <= s.Level ? 0xff78ef40 : 0xff6c6c76);   // (it moves when the player talks)
                    }
                    if (i == QuickRows.Funny) Turn(s.Funny, y);
                    if (i == QuickRows.Discord && s.Discord is { } hears) Turn(hears, y);
                    if (i == QuickRows.Volume)
                        for (int b = 1; b < QuickRows.Steps.Length; b++)
                            Put(-1, 960 - 146 + b * 22, y - 22 + (12 + b * 7) / 2f, 14, 12 + b * 7, b <= QuickRows.Bars(s.Volume) ? 0xff78ef40 : 0xff6c6c76);
                }
            }
            Picture(Foot, middle - high / 2 + 38);
            // (in from the right edge, all of it)
            for (int i = from; i < to.Count; i++) { var v = to[i]; v.FromX += Wide + 20; (v.At, v.Ms) = (_at, 170); to[i] = v; }
        }

        internal static Bitmap Words(string sign, string text, string line, int size = 34, bool title = false, bool more = false)
        {
            var b = new Bitmap(740, 105, PixelFormat32);
            using var g = Graphics.FromImage(b);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            using var middle = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
            using var left = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
            if (sign.Length > 0) { using var icons = new Font(Signs, 50, FontStyle.Regular, GraphicsUnit.Pixel); g.DrawString(sign, icons, Brushes.White, new RectangleF(8, 4, 88, 105), middle); }
            float x = sign.Length > 0 ? 108 : 22;
            using var big = title ? Theme.Display(size + 12) : Theme.Body(size + 6, true);
            using var small = Theme.Body(26, true);
            using var dim = new SolidBrush(Color.FromArgb(214, 214, 222));
            if (line.Length > 0)
            {
                g.DrawString(text, big, Brushes.White, new RectangleF(x, 6, 700 - x, 56), left);
                g.DrawString(line, small, dim, new RectangleF(x + 2, 58, 700 - x, 38), left);
            }
            else g.DrawString(text, big, size < 30 ? dim : Brushes.White, new RectangleF(x, 0, 720 - x, 105), left);
            if (more) { using var icons = new Font(Signs, 34, FontStyle.Regular, GraphicsUnit.Pixel); g.DrawString("\uE76C", icons, Brushes.White, new RectangleF(660, 0, 60, 105), middle); }
            return b;
        }

        static Bitmap Switch(bool on)
        {
            var b = new Bitmap(168, 84, PixelFormat32);
            using var g = Graphics.FromImage(b);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var track = Theme.RoundRect(4, 4, 160, 76, 38);
            using var fill = new SolidBrush(on ? Color.FromArgb(64, 214, 110) : Color.FromArgb(104, 104, 114));
            g.FillPath(fill, track);
            g.FillEllipse(Brushes.White, on ? 92 : 10, 10, 64, 64);
            using var font = Theme.Body(26, true);
            using var middle = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            g.DrawString(on ? "ON" : "OFF", font, Brushes.White, new RectangleF(on ? 14 : 74, 4, 82, 78), middle);
            return b;
        }

        static Bitmap HintOf(string button)
        {
            var b = new Bitmap(640, 160, PixelFormat32);
            using var g = Graphics.FromImage(b);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            using var shape = Theme.RoundRect(2, 2, 635, 155, 40);
            using var back = new SolidBrush(Color.FromArgb(236, 22, 22, 26));
            g.FillPath(back, shape);
            using var font = Theme.Body(44, true);
            using var middle = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
            g.DrawString("Hold " + button + " for Friends", font, Brushes.White, new RectangleF(0, 8, 640, 96), middle);
            return b;
        }
        const System.Drawing.Imaging.PixelFormat PixelFormat32 = System.Drawing.Imaging.PixelFormat.Format32bppArgb;
    }
}
