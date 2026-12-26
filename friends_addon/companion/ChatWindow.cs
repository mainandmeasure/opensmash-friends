// SPDX-License-Identifier: GPL-3.0-or-later
// A chat with one friend, in a window of its own: messages, all emojis, and the voice call. Everything in it glides: one clock
// moves what is on its way (a new message, the list, the light under the mouse) and stops when nothing is.
#nullable enable
using System.Drawing;
using System.Runtime.InteropServices;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    sealed class ChatWindow : Form
    {
        readonly Talk _talk;
        readonly Func<string, string> _state;
        readonly Action<string, string> _say;
        readonly Action<string, string, string> _call;   // friend, what (call, answer, hang), the call's number
        string _number = "";   // of the call that the buttons were drawn for
        readonly Func<bool?> _mute;   // turns the microphone off or on, and says which it is now
        readonly Func<IReadOnlyList<string>, List<string>?>? _addPeople;
        readonly Action<IReadOnlyList<string>>? _openGroup;
        readonly List<string> _members = new();
        readonly List<(string Peer, ChatLine Line)> _timelineCache = new();
        public bool IsGroup => _members.Count > 1;
        public IReadOnlyList<string> Members => _members;
        public string DisplayTitle => _members.Count <= 1 ? Friend : _members.Count == 2 ? $"{_members[0]} & {_members[1]}" : $"{_members[0]}, {_members[1]} +{_members.Count - 2}";
        readonly Paper _paper = new();
        readonly Typing _typing = new();
        /// <summary>something is written that was not sent yet</summary>
        public bool Writing => _typing.Text.Length > 0;
        readonly List<(string Id, RectangleF R)> _hits = new();
        readonly List<(RectangleF R, bool Mine, string Who)> _faces = new();   // (drawn after the rest: by another part of Windows)
        readonly float _s;
        string _hover = "", _down = "";
        bool _picker, _muted;
        float _scroll, _goal, _pick, _pickGoal, _open;   // (_scroll and _pick follow their goals; _open: the emojis' part, 0 to 1)
        public string Friend { get; private set; }
        /// <summary>a friend's picture, the folder of the fighters' icons, and where they are (0 in a game to 3 offline)</summary>
        public Func<string, (string Picture, string Root, int Place)> Face { get; set; } = _ => ("", "", 1);
        public void Rename(string oldName, string newName)
        {
            if (Friend.Equals(oldName, StringComparison.OrdinalIgnoreCase)) Friend = newName;
            for (int i = 0; i < _members.Count; i++)
                if (_members[i].Equals(oldName, StringComparison.OrdinalIgnoreCase)) _members[i] = newName;
            Text = DisplayTitle + " - OpenSmash chat";
            AccessibleName = "Chat with " + DisplayTitle;
            Invalidate();
        }
        public void Rename(string name) => Rename(Friend, name);

        static readonly string[] Quick = { "👋", "GG", "One more?", "Nice!", "😂" };
        static Point? _last;   // (where the player left the last one)

        public ChatWindow(string friend, Talk talk, Icon icon, Func<string, string> state, Action<string, string> say, Action<string, string, string> call, Func<bool?> mute, Point? near, Func<IReadOnlyList<string>, List<string>?>? addPeople = null, IEnumerable<string>? initialMembers = null, Action<IReadOnlyList<string>>? openGroup = null)
        {
            Friend = friend; _talk = talk; _state = state; _say = say; _call = call; _mute = mute; _addPeople = addPeople; _openGroup = openGroup;
            if (initialMembers != null)
            {
                foreach (var m in initialMembers) if (!string.IsNullOrWhiteSpace(m) && !_members.Contains(m, StringComparer.OrdinalIgnoreCase)) _members.Add(m);
            }
            if (_members.Count == 0) _members.Add(friend);
            var screen = _last is { } at && Screen.AllScreens.FirstOrDefault(x => x.WorkingArea.Contains(at)) is { } same ? same : near is { } p ? Screen.FromPoint(p) : Screen.PrimaryScreen!;
            _s = Theme.MonitorScale(screen);
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Text = DisplayTitle + " - OpenSmash chat";
            AccessibleName = "Chat with " + DisplayTitle;
            Icon = icon;
            BackColor = Modern.Surface;
            KeyPreview = true;
            Size = new Size((int)(440 * _s), (int)Math.Min(640 * _s, screen.WorkingArea.Height * .9f));
            var area = screen.WorkingArea;
            var place = _last ?? new Point(area.Right - Width - (int)(24 * _s), area.Bottom - Height - (int)(24 * _s));
            while (Application.OpenForms.OfType<ChatWindow>().Any(w => w != this && w.Location == place)) place.Offset(-(int)(32 * _s), -(int)(32 * _s));   // (beside another chat, not on it)
            Location = new Point(Math.Clamp(place.X, area.Left, Math.Max(area.Left, area.Right - Width)), Math.Clamp(place.Y, area.Top, Math.Max(area.Top, area.Bottom - Height)));
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Activated += (s, e) => { foreach (var m in _members) _talk.Read(m); if (IsHandleCreated) SetFocus(Handle); Go(); };
            Deactivate += (s, e) => { _drag = null; Go(); };
            Shown += (s, e) => TakeKeys();
            _blink.Tick += (s, e) => { _lit = !_lit; if (Keys_) Invalidate(); };
            _blink.Start();
            _clock.Tick += (s, e) => Step();
            if (!Sheet.Still) Opacity = 0;
            Go();
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Modern.Round(this); }

        // ---- what moves

        readonly System.Windows.Forms.Timer _clock = new() { Interval = 15 };
        readonly Dictionary<string, float> _warm = new();   // (how much a button is lit)
        long _then = Environment.TickCount64;
        bool _leaving;
        static bool Still => Sheet.Still;

        void Go() { if (!_clock.Enabled) { _then = Environment.TickCount64; _clock.Start(); } Invalidate(); }

        // (parts of the way per 16 ms, however often the clock comes)
        static bool Near(ref float now, float to, float part, float ms, float close = .004f)
        {
            now += (to - now) * (Still ? 1 : 1 - MathF.Pow(1 - part, ms / 16f));
            if (Math.Abs(to - now) > close) return false;
            now = to;
            return true;
        }

        void Step()
        {
            long at = Environment.TickCount64;
            float ms = Math.Clamp(at - _then, 1, 100);
            _then = at;
            bool calm = Near(ref _scroll, _goal, .24f, ms, .5f) & Near(ref _pick, _pickGoal, .24f, ms, .5f) & Near(ref _open, _picker ? 1 : 0, .26f, ms);
            foreach (var id in _warm.Keys.ToList())
            {
                float w = _warm[id];
                calm &= Near(ref w, id == _hover ? 1 : 0, .3f, ms);
                if (w == 0) _warm.Remove(id); else _warm[id] = w;
            }
            if (_leaving || Opacity < 1)
            {
                double o = Opacity + (_leaving ? -1 : 1) * ms / (_leaving ? 110 : 170);
                if (_leaving && o <= 0) { _clock.Stop(); Hide(); Close(); return; }
                Opacity = Math.Clamp(o, 0, 1);
                calm &= !_leaving && Opacity >= 1;
            }
            var chat = _talk.Chat(Friend);
            if (chat.Count > 0 && at - chat[^1].Born < Slide + 100) calm = false;
            if (_talk.Writes(Friend) || Mine && _talk.State is CallState.Ringing or CallState.Calling || chat.Any(m => m.State == "sending")) calm = false;
            if (calm) _clock.Stop();
            Invalidate();
        }

        const int Slide = 280;
        static float Ease(float t) { t = Math.Clamp(t, 0, 1); t = 1 - t; return 1 - t * t * t; }
        static float Pop(float t) { t = Math.Clamp(t, 0, 1) - 1; return 1 + 2.7f * t * t * t + 1.7f * t * t; }   // (a little too far, then back)
        static float Wave(float seconds) => .5f + .5f * MathF.Sin(Environment.TickCount64 % 100000 / 1000f * MathF.Tau / seconds);

        /// <summary>it goes with a short fade, and does not come back by itself</summary>
        void Leave() { if (Still) { Close(); return; } _leaving = true; _drag = null; _down = ""; Go(); }

        // ---- the keys. The window is opened by another program (the launcher), and Windows does not always hand it the keyboard:
        // it asks for that itself, again with every click, and shows by its cursor whether it has it.

        readonly System.Windows.Forms.Timer _blink = new() { Interval = 530 };
        bool _lit = true;
        bool Keys_ => GetForegroundWindow() == Handle && GetFocus() == Handle;

        public void TakeKeys()
        {
            if (IsDisposed || !IsHandleCreated) return;
            _leaving = false;
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            for (int i = 0; i < 2 && GetForegroundWindow() != Handle; i++)
            {
                // (Windows gives the front to who shares the input of the window that has it)
                uint front = GetWindowThreadProcessId(GetForegroundWindow(), out _), here = GetCurrentThreadId();
                bool joined = i > 0 && front != 0 && front != here && AttachThreadInput(here, front, true);
                BringToFront();
                SetForegroundWindow(Handle);
                if (joined) AttachThreadInput(here, front, false);
            }
            Activate();
            SetFocus(Handle);
            _lit = true;
            Go();
        }
        [DllImport("user32.dll")] static extern nint GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint window);
        [DllImport("user32.dll")] static extern nint GetFocus();
        [DllImport("user32.dll")] static extern nint SetFocus(nint window);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out int process);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool on);

        public void News() { if (IsDisposed || _leaving) return; if (ContainsFocus || ActiveForm == this) foreach (var m in _members) _talk.Read(m); Go(); }

        // ---- drawing

        static Color Thin(Color c, float a) => Color.FromArgb((int)(c.A * Math.Clamp(a, 0, 1)), c);
        static Color Mix(Color a, Color b, float t) => Modern.Mix(a, b, t);
        float Warm(string id) => _warm.GetValueOrDefault(id, id == _hover ? Still ? 1 : 0 : 0);
        bool Mine => _talk.With.Equals(Friend, StringComparison.OrdinalIgnoreCase);

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            nint dc = g.GetHdc();
            try { _paper.Begin(dc, ClientSize); Draw(); _paper.End(); }
            finally { g.ReleaseHdc(dc); }
            foreach (var (r, head, who) in _faces)
            {
                var (picture, root, place) = Face(who);
                using var letter = Theme.Body(r.Width * .5f, true);
                if (!head) g.SetClip(_list);
                Avatar.Draw(g, picture, who, root, r.X, r.Y, r.Width, place < 3 || !head, head ? Mood.Of(place) : Modern.Edge, letter, c => c);
                g.ResetClip();
            }
        }
        RectangleF _list;

        void Button(string id, string label, float x, float y, float w, float h, bool primary = false, float pulse = 0)
        {
            float s = _s, hot = Warm(id), in_ = _down == id ? 1.5f * s : 0;
            var r = new RectangleF(x + in_, y + in_, w - 2 * in_, h - 2 * in_);
            if (pulse > 0) _paper.Fill(new RectangleF(x - 5 * s * pulse, y - 5 * s * pulse, w + 10 * s * pulse, h + 10 * s * pulse), Thin(primary ? Modern.Cyan : Modern.Green, .35f * (1 - pulse)), h / 2 + 5 * s);
            if (primary) _paper.Blend(r, Mix(Modern.Cyan, Color.White, .08f + .10f * hot), Mix(Modern.CyanHover, Color.White, .06f * hot), h / 2);
            else
            {
                _paper.Fill(new RectangleF(r.X - 1, r.Y - 1, r.Width + 2, r.Height + 2), Mix(Modern.Edge, Modern.Cyan, hot * .55f), h / 2 + 1);
                _paper.Fill(r, Mix(Modern.Field, Modern.Raised, hot), h / 2);
            }
            float px = 12.5f * s;
            _paper.Text(label, px, true, primary ? Color.White : Modern.Ink, new RectangleF(x, y + (h - px * 1.36f) / 2, w, h), 2);
            _hits.Add((id, new RectangleF(x, y, w, h)));
        }

        const float Head = 122;

        void Draw()
        {
            float s = _s, W = ClientSize.Width, H = ClientSize.Height, head = Head * s, pad = 16 * s;
            _hits.Clear();
            _faces.Clear();
            _paper.Clear(Modern.Surface);
            int place = Face(Friend).Place;
            var mood = Mood.Of(place);
            _paper.Blend(new RectangleF(0, 0, W, 190 * s), Mix(Modern.Surface, Modern.Cyan, .11f), Modern.Surface);

            // the line to type in
            float room = W - 2 * pad - 104 * s;
            float ih = Math.Min(110 * s, Math.Max(24 * s, _paper.Text(_typing.Text + "|", 15 * s, false, Modern.Ink, new RectangleF(0, 0, room, 1000), wrap: true, draw: false).Height)) + 20 * s;
            float iy = H - pad - ih, bottom = iy - 10 * s;
            if (_typing.Offer.Count > 0)
            {
                float cell = (W - 2 * pad) / Typing.Offers;
                bottom -= 42 * s;
                _paper.Fill(new RectangleF(pad, bottom, W - 2 * pad, 40 * s), Modern.Field, 12 * s);
                for (int i = 0; i < _typing.Offer.Count; i++) Sign("offer:" + i, _typing.Offer[i], pad + i * cell, bottom, cell, 40 * s, i == _typing.Marked);
                bottom -= 8 * s;
            }
            float open = Still ? _picker ? 1 : 0 : _open;
            if (open > 0)
            {
                const int Columns = 9;
                float cell = (W - 2 * pad) / Columns, ph = Math.Min(230 * s, bottom - head - 60 * s) * open;
                bottom -= ph;
                int rows = (Emoji.All.Length + Columns - 1) / Columns;
                _pickGoal = Math.Clamp(_pickGoal, 0, Math.Max(0, rows * cell - ph));
                var box = new RectangleF(pad, bottom, W - 2 * pad, ph);
                _paper.Fill(new RectangleF(box.X - 1, box.Y - 1, box.Width + 2, box.Height + 2), Modern.Edge, 15 * s);
                _paper.Fill(box, Modern.Field, 14 * s);
                _paper.Clip(box);
                for (int row = Math.Max(0, (int)(_pick / cell)); row < rows && row * cell - _pick < ph; row++)
                    for (int c = 0; c < Columns && row * Columns + c < Emoji.All.Length; c++)
                        Sign("emoji:" + (row * Columns + c), Emoji.All[row * Columns + c].Sign, pad + c * cell, bottom + row * cell - _pick, cell, cell, false, box);
                _paper.Unclip();
                bottom -= 8 * s;
            }
            else if (_typing.Text.Length == 0)
            {   // (said with one click)
                float x = pad, qh = 30 * s;
                bottom -= qh;
                for (int i = 0; i < Quick.Length; i++)
                {
                    float w = _paper.Text(Quick[i], 13 * s, true, Modern.Ink, new RectangleF(0, 0, 300 * s, 40 * s), draw: false).Width + 26 * s, hot = Warm("quick:" + i);
                    if (x + w > W - pad) break;
                    float lift = 2 * s * hot;
                    _paper.Fill(new RectangleF(x - 1, bottom - lift - 1, w + 2, qh + 2), Mix(Modern.Edge, Modern.Cyan, hot * .6f), qh / 2 + 1);
                    _paper.Fill(new RectangleF(x, bottom - lift, w, qh), Mix(Modern.Field, Mix(Modern.Field, Modern.Cyan, .16f), hot), qh / 2);
                    _paper.Text(Quick[i], 13 * s, true, Mix(Modern.MutedInk, Modern.Ink, hot), new RectangleF(x, bottom - lift + 6 * s, w, qh), 2);
                    _hits.Add(("quick:" + i, new RectangleF(x, bottom, w, qh)));
                    x += w + 8 * s;
                }
                bottom -= 8 * s;
            }
            Messages(new RectangleF(0, head, W, bottom - head), pad);

            // ---- the head, over what scrolls under it
            _paper.Fill(new RectangleF(0, head, W, 1), Modern.Edge);
            var face = new RectangleF(pad, 14 * s, 46 * s, 46 * s);
            if (place < 2) _paper.Fill(new RectangleF(face.X - 4 * s, face.Y - 4 * s, 54 * s, 54 * s), Thin(Modern.Green, .24f), 27 * s);
            _faces.Add((face, true, Friend));
            float tx = face.Right + 14 * s, tw = W - tx - 98 * s;
            _paper.Text(DisplayTitle, 18 * s, true, Modern.Ink, new RectangleF(tx, 13 * s, tw, 28 * s));
            bool mine = Mine;
            string state = IsGroup ? $"Group chat  \u2022  {_members.Count + 1} people"
                : mine ? _talk.State switch { CallState.On => _muted ? "in a call, you are muted" : Voice.Tuned.Key != 0 ? "in a call: hold " + VoiceForm.Key(Voice.Tuned.Key) + " to talk" : "in a call", CallState.Calling => "calling...", CallState.Ringing => "is calling you", _ => _talk.Message.Length > 0 ? _talk.Message : _state(Friend) } : _state(Friend);
            _paper.Fill(new RectangleF(tx + s, 46 * s, 8 * s, 8 * s), IsGroup ? Modern.Cyan : mine && _talk.State != CallState.None ? Modern.Green : mood, 4 * s);
            _paper.Text(state, 12.5f * s, false, IsGroup ? Modern.MutedInk : mine && _talk.State != CallState.None ? Look.Green : Modern.MutedInk, new RectangleF(tx + 15 * s, 41 * s, tw - 15 * s, 20 * s));

            // + (Add Person) button beside Close button
            if (_addPeople != null)
            {
                float pxBtn = W - 84 * s, pyBtn = 14 * s, hotP = Warm("addperson");
                _paper.Fill(new RectangleF(pxBtn - 1, pyBtn - 1, 32 * s, 32 * s), Mix(Modern.Edge, Modern.Cyan, hotP), 16 * s);
                _paper.Fill(new RectangleF(pxBtn, pyBtn, 30 * s, 30 * s), Mix(Modern.Field, Modern.Cyan, hotP), 15 * s);
                _paper.Text("+", 17 * s, true, Mix(Modern.Ink, Color.White, hotP), new RectangleF(pxBtn, pyBtn + 3 * s, 30 * s, 26 * s), 2);
                _hits.Add(("addperson", new RectangleF(pxBtn, pyBtn, 30 * s, 30 * s)));
            }

            float cx = W - 46 * s, cy = 14 * s, hotX = Warm("close");
            _paper.Fill(new RectangleF(cx, cy, 30 * s, 30 * s), Mix(Modern.Raised, Modern.Cyan, hotX), 15 * s);
            _paper.Text("✕", 13 * s, true, Mix(Modern.MutedInk, Color.White, hotX), new RectangleF(cx, cy + 6 * s, 30 * s, 24 * s), 2);
            _hits.Add(("close", new RectangleF(cx, cy, 30 * s, 30 * s)));
            // a row of its own for the call, with words on the buttons
            float by = 74 * s, bh = 34 * s, gap = 8 * s, devices = 176 * s, left = W - 2 * pad - devices - gap, half = (left - gap) / 2, beat = Still ? 0 : Environment.TickCount64 % 1200 / 1200f;
            _number = mine ? _talk.Number : "";
            if (!mine || _talk.State == CallState.None) Button("call", "📞  CALL", pad, by, left, bh, true);
            else if (_talk.State == CallState.Ringing) { Button("answer", "ANSWER", pad, by, half, bh, true, beat); Button("hang", "DECLINE", pad + half + gap, by, half, bh); }
            else if (_talk.State == CallState.On) { Button("hang", "HANG UP", pad, by, half, bh, true); Button("mute", _muted ? "🔇 UNMUTE" : "🎤 MUTE", pad + half + gap, by, half, bh); }
            else Button("hang", "HANG UP", pad, by, left, bh, true);
            Button("voice", "🎧  MIC + SPEAKERS", W - pad - devices, by, devices, bh);

            // ---- the line to type in
            bool keys = Keys_;
            var field = new RectangleF(pad, iy, W - 2 * pad - ih - 8 * s, ih);
            float send = Math.Min(ih, 44 * s);
            field.Width = W - 2 * pad - send - 10 * s;
            if (keys) _paper.Fill(new RectangleF(field.X - 2f * s, field.Y - 2f * s, field.Width + 4f * s, field.Height + 4f * s), Modern.Cyan, 24 * s);
            else _paper.Fill(new RectangleF(field.X - 1, field.Y - 1, field.Width + 2, field.Height + 2), Modern.Edge, 23 * s);
            _paper.Fill(field, Modern.Field, 22 * s);
            var line = new RectangleF(field.X + 16 * s, iy + 10 * s, room, ih - 20 * s);
            string caret = keys && _lit ? "|" : "";
            if (_typing.Text.Length == 0) { _paper.Text(keys ? "Message " + DisplayTitle : "Click here to write", 15 * s, false, Modern.MutedInk, line); if (caret.Length > 0) _paper.Fill(new RectangleF(line.X - 2 * s, line.Y + 2 * s, 1.6f * s, 19 * s), Modern.Ink); }
            else
            {
                float full = _paper.Text(_typing.Text + "|", 15 * s, false, Modern.Ink, new RectangleF(0, 0, line.Width, 1000), wrap: true, draw: false).Height;
                _paper.Clip(line);
                _paper.Text(_typing.Text + caret, 15 * s, false, Modern.Ink, new RectangleF(line.X, line.Bottom - Math.Max(full, line.Height), line.Width, full + 10), wrap: true);
                _paper.Unclip();
            }
            var pick = new RectangleF(field.Right - 42 * s, field.Bottom - 41 * s, 38 * s, 38 * s);
            float hp = Math.Max(Warm("pick"), open);
            _paper.Fill(pick, Thin(Modern.Cyan, .18f * hp), 19 * s);
            _paper.Grow(1 + .12f * hp, pick.X + pick.Width / 2, pick.Y + pick.Height / 2);
            _paper.Text("😀", 20 * s, false, Modern.Ink, new RectangleF(pick.X, pick.Y + 5 * s, pick.Width, 30 * s), 2);
            _paper.Whole();
            _hits.Add(("pick", pick));
            bool can = _typing.Text.Trim().Length > 0;
            var go = new RectangleF(W - pad - send, iy + ih - send, send, send);
            float hs = Warm("send");
            if (can) { _paper.Fill(new RectangleF(go.X - 4 * s, go.Y - 4 * s, send + 8 * s, send + 8 * s), Thin(Modern.Cyan, .22f + .16f * hs), send); _paper.Blend(go, Mix(Modern.Cyan, Color.White, .10f + .10f * hs), Modern.CyanHover, send / 2); }
            else _paper.Fill(go, Modern.Raised, send / 2);
            _paper.Text("↑", 20 * s, true, can ? Color.White : Modern.MutedInk, new RectangleF(go.X, go.Y + (send - 27 * s) / 2, send, send), 2);
            _hits.Add(("send", go));
        }

        List<(string Peer, ChatLine Line)> BuildTimeline()
        {
            _timelineCache.Clear();
            if (!IsGroup)
            {
                foreach (var m in _talk.Chat(Friend)) _timelineCache.Add((Friend, m));
                return _timelineCache;
            }
            var merged = new List<(string Peer, ChatLine Line)>();
            foreach (var member in _members)
                foreach (var m in _talk.Chat(member))
                    merged.Add((member, m));
            merged.Sort((a, b) =>
            {
                int cmp = a.Line.At.CompareTo(b.Line.At);
                return cmp != 0 ? cmp : a.Line.Born.CompareTo(b.Line.Born);
            });
            // Deduplicate ONLY fan-out copies across DISTINCT peers from the same group broadcast, never repeated messages to the same peer
            var seenBroadcastPeers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in merged)
            {
                if (item.Line.Mine && !item.Line.State.StartsWith("not") && _timelineCache.Count > 0)
                {
                    var prev = _timelineCache[^1];
                    bool sameBroadcast = prev.Line.Mine
                        && !prev.Line.State.StartsWith("not")
                        && prev.Line.Text == item.Line.Text
                        && Math.Abs(item.Line.Born - prev.Line.Born) <= 150
                        && !seenBroadcastPeers.Contains(item.Peer);
                    if (sameBroadcast)
                    {
                        seenBroadcastPeers.Add(item.Peer);
                        continue;
                    }
                }
                seenBroadcastPeers.Clear();
                if (item.Line.Mine) seenBroadcastPeers.Add(item.Peer);
                _timelineCache.Add(item);
            }
            return _timelineCache;
        }

        void Messages(RectangleF area, float pad)
        {
            float s = _s, W = area.Width, head = area.Y, bottom = area.Bottom;
            _list = area;
            _paper.Clip(area);
            var chat = BuildTimeline();
            float y = bottom + _scroll, side = 28 * s, wide = W * .70f;
            long now = Environment.TickCount64;
            string? typingWho = _members.FirstOrDefault(m => _talk.Writes(m));
            if (typingWho != null)
            {
                y -= 34 * s;
                _faces.Add((new RectangleF(pad, y + 2 * s, side, side), false, typingWho));
                _paper.Fill(new RectangleF(pad + side + 8 * s, y, 58 * s, 32 * s), Modern.Raised, 16 * s);
                for (int i = 0; i < 3; i++)
                {
                    float up = Still ? 0 : MathF.Max(0, MathF.Sin((now % 1200 / 1200f - i * .14f) * MathF.Tau)) * 5 * s;
                    _paper.Fill(new RectangleF(pad + side + (22 + i * 12) * s, y + 13 * s - up, 7 * s, 7 * s), Mix(Modern.MutedInk, Modern.Ink, up / (5 * s)), 4 * s);
                }
                y -= 8 * s;
            }
            if (chat.Count == 0)
            {
                float mid = head + area.Height * .5f - 80 * s, big = 84 * s;
                if (area.Height > 200 * s)
                {
                    float glow = Still ? .5f : Wave(4);
                    _paper.Fill(new RectangleF((W - big) / 2 - 10 * s, mid - 10 * s, big + 20 * s, big + 20 * s), Thin(Modern.Cyan, .10f + .08f * glow), 42 * s);
                    _faces.Add((new RectangleF((W - big) / 2, mid, big, big), false, Friend));
                    _paper.Text("Say hi to " + DisplayTitle, 17 * s, true, Modern.Ink, new RectangleF(pad, mid + big + 18 * s, W - 2 * pad, 26 * s), 2);
                    _paper.Text("Messages go straight to their PC and are not saved.", 12.5f * s, false, Modern.MutedInk, new RectangleF(pad, mid + big + 46 * s, W - 2 * pad, 40 * s), 2, true);
                }
            }
            for (int i = chat.Count - 1; i >= 0; i--)
            {
                var (peer, m) = chat[i];
                // (several in a row from the same sender stand close together, with one picture and one time)
                bool sameNext = i < chat.Count - 1 && chat[i + 1].Line.Mine == m.Mine && (m.Mine || chat[i + 1].Peer == peer) && (chat[i + 1].Line.At - m.At).TotalMinutes <= 5;
                bool samePrev = i > 0 && chat[i - 1].Line.Mine == m.Mine && (m.Mine || chat[i - 1].Peer == peer) && (m.At - chat[i - 1].Line.At).TotalMinutes <= 5;
                bool lastOf = !sameNext, firstOf = !samePrev;
                bool bad = m.State.StartsWith("not"), big = OnlyEmoji(m.Text);
                bool showSender = IsGroup && !m.Mine && firstOf;
                float px = (big ? 38 : 15) * s, t = Still ? 1 : (now - m.Born) / (float)Slide, come = Ease(t);
                var size = _paper.Text(m.Text, px, false, Modern.Ink, new RectangleF(0, 0, wide - 28 * s, 4000), wrap: true, draw: false);
                float bw = Math.Min(wide, size.Width + 28 * s), bhigh = size.Height + (big ? 4 : 16) * s, all = bhigh + (firstOf ? 10 : 3) * s + (showSender ? 16 * s : 0);
                bool under = lastOf || m.State.Length > 0;
                if (under) all += 19 * s;
                float top = y - all * come;   // (the older ones move up as it comes)
                float at = top + (firstOf ? 10 : 3) * s + (showSender ? 16 * s : 0), x = (m.Mine ? W - pad - bw : pad + side + 8 * s) + (m.Mine ? 1 : -1) * 26 * s * (1 - come);
                if (at < area.Bottom && top + all > head)
                {
                    if (showSender)
                        _paper.Text(peer, 11 * s, true, Thin(Modern.MutedInk, come), new RectangleF(pad + side + 12 * s, at - 16 * s, wide, 15 * s));
                    if (under)
                    {
                        string id = "again:" + i;
                        var word = new RectangleF(pad + side + 12 * s, at + bhigh + 2 * s, W - 2 * pad - side - 16 * s, 16 * s);
                        string statusLabel = bad ? $"Not delivered to {peer}. Click to retry" : m.State == "sending" ? "sending" + new string('.', Still ? 3 : 1 + (int)(now / 300 % 3)) : m.At.ToString("HH:mm") + (m.Mine ? "  ✓" : "");
                        _paper.Text(statusLabel, 11 * s, false, Thin(bad ? Mix(Theme.Bad, Color.White, Warm(id)) : Modern.MutedInk, come), word, m.Mine ? 1 : 0);
                        if (bad) { var hit = RectangleF.Intersect(new RectangleF(x, at, bw, bhigh + 19 * s), area); _hits.Add((id, hit)); }
                    }
                    if (!m.Mine && lastOf) _faces.Add((new RectangleF(pad, at + bhigh - side, side, side), false, peer));
                    float cx = m.Mine ? x + bw : x, cy = at + bhigh;
                    if (come < 1) _paper.Grow(big ? Math.Max(.05f, Pop(t)) : .86f + .14f * come, cx, cy);
                    if (!big)
                    {
                        var r = new RectangleF(x, at, bw, bhigh);
                        _paper.Fill(new RectangleF(r.X, r.Y + 2 * s, r.Width, r.Height), Thin(Color.Black, .08f * come), 17 * s);
                        float ink = bad ? .45f : come;   // (mixed, not see-through: its parts lie on each other)
                        if (m.Mine) _paper.Blend(r, Mix(Modern.Surface, Modern.Cyan, ink), Mix(Modern.Surface, Modern.CyanHover, ink), 17 * s);
                        else
                        {
                            _paper.Fill(new RectangleF(r.X - 1, r.Y - 1, r.Width + 2, r.Height + 2), Mix(Modern.Surface, Modern.Edge, ink), 18 * s);
                            _paper.Fill(r, Mix(Modern.Surface, Modern.Field, ink), 17 * s);
                        }
                        if (lastOf) _paper.Fill(new RectangleF(m.Mine ? r.Right - 18 * s : r.X, r.Bottom - 18 * s, 18 * s, 18 * s), Mix(Modern.Surface, m.Mine ? Modern.CyanHover : Modern.Field, ink), 5 * s);
                    }
                    _paper.Text(m.Text, px, false, Thin(m.Mine && !big ? Color.White : Modern.Ink, come), new RectangleF(big && m.Mine ? x + bw - size.Width - 2 * s : x + (big ? 0 : 14 * s), at + (big ? 0 : 7 * s), size.Width + 2, size.Height + 4), wrap: true);
                    _paper.Whole();
                }
                y = top;
            }
            _paper.Unclip();
            float above = Math.Max(0, head - (y - _scroll) + 12 * s);   // how much stands above the window
            if (_goal > above) { _goal = above; Go(); }
            if (_goal > 120 * s)
            {   // (scrolled up: back to the newest)
                float w = 38 * s, hot = Warm("newest");
                var r = new RectangleF((W - w) / 2, bottom - w - 8 * s, w, w);
                _paper.Fill(new RectangleF(r.X, r.Y + 2 * s, w, w), Thin(Color.Black, .14f), w / 2);
                _paper.Fill(r, Mix(Modern.Field, Modern.Cyan, hot), w / 2);
                _paper.Text("↓", 18 * s, true, Mix(Modern.Ink, Color.White, hot), new RectangleF(r.X, r.Y + 7 * s, w, w), 2);
                _hits.Add(("newest", r));
            }
        }

        static bool OnlyEmoji(string t) => t.Length <= 24 && !t.Any(c => c < 0x2000 && c != ' ') && t.Trim().Length > 0;

        void Sign(string id, string sign, float x, float y, float w, float h, bool marked, RectangleF? within = null)
        {
            var r = new RectangleF(x, y, w, h);
            float hot = marked ? 1 : Warm(id);
            if (hot > 0) _paper.Fill(new RectangleF(x + 2, y + 2, w - 4, h - 4), Thin(Modern.Cyan, .18f * hot), 9 * _s);
            float px = 22 * _s;
            if (hot > 0) _paper.Grow(1 + .2f * hot, x + w / 2, y + h / 2);
            _paper.Text(sign, px, false, Modern.Ink, new RectangleF(x, y + (h - px * 1.36f) / 2, w, h), 2);
            if (hot > 0) _paper.Whole();
            if (within is { } b) r.Intersect(b);
            if (r.Height > 0) _hits.Add((id, r));
        }

        // ---- the mouse

        Point? _drag;   // (where the window is held. It moves only while the button is down)
        string At(Point p) { for (int i = _hits.Count - 1; i >= 0; i--) if (_hits[i].R.Contains(p)) return _hits[i].Id; return ""; }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_drag is { } d)
            {
                if ((MouseButtons & MouseButtons.Left) == 0 || _leaving) _drag = null;
                else { Location = new Point(Left + e.X - d.X, Top + e.Y - d.Y); _last = Location; return; }
            }
            Hover(At(e.Location));
        }
        void Hover(string id)
        {
            if (id == _hover) return;
            _hover = id;
            if (id.Length > 0) _warm.TryAdd(id, 0);
            Cursor = id.Length > 0 ? Cursors.Hand : Cursors.Default;
            Go();
        }
        protected override void OnMouseLeave(EventArgs e) => Hover("");
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (!Capture) _drag = null; }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (_picker && e.Y > ClientSize.Height / 2) _pickGoal = Math.Max(0, _pickGoal - e.Delta * .8f * _s);
            else _goal = Math.Max(0, _goal + e.Delta * .8f * _s);
            Go();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || _leaving) return;
            if (!Keys_) TakeKeys();
            _down = At(e.Location);
            if (_down.Length == 0 && e.Y < Head * _s) _drag = e.Location;
            Go();
        }

        // (a click counts when the button comes up over what it went down on: nothing behind this window gets half of it)
        protected override void OnMouseUp(MouseEventArgs e)
        {
            _drag = null;
            string id = _down;
            _down = "";
            if (e.Button != MouseButtons.Left || _leaving || id.Length == 0 || At(e.Location) != id) { Go(); return; }
            if (id == "close") { Leave(); return; }
            if (id == "addperson" && _addPeople != null)
            {
                var added = _addPeople(_members);
                if (added is { Count: > 0 })
                {
                    // Open a separate group chat window under its own group key so the 1:1 DM stays strictly isolated
                    var next = new List<string>(_members);
                    foreach (var a in added) if (!string.IsNullOrWhiteSpace(a) && !next.Contains(a, StringComparer.OrdinalIgnoreCase)) next.Add(a);
                    if (_openGroup != null) _openGroup(next);
                }
            }
            else if (id == "pick") { _picker = !_picker; }
            else if (id == "send") Send();
            else if (id == "newest") _goal = 0;
            else if (id is "call" or "answer" or "hang") _call(Friend, id == "answer" ? "answercall" : id, _number);
            else if (id == "voice") _call(Friend, "voice", "");
            else if (id == "mute") _muted = _mute() == true;
            else if (id.StartsWith("offer:")) { if (int.Parse(id[6..]) < _typing.Offer.Count) _typing.Take(int.Parse(id[6..])); }
            else if (id.StartsWith("emoji:")) _typing.Add(Emoji.All[int.Parse(id[6..])].Sign);
            else if (id.StartsWith("quick:")) { _goal = 0; SendToAll(Quick[int.Parse(id[6..])]); }
            else if (id.StartsWith("again:") && int.TryParse(id.AsSpan(6), out int idx) && idx >= 0 && idx < _timelineCache.Count)
            {
                // Retry ONLY to the original failed recipient, never broadcasting a failed 1:1 message to other members
                var (origPeer, origLine) = _timelineCache[idx];
                if (origLine.State.StartsWith("not"))
                {
                    _talk.Drop(origPeer, origLine);
                    _goal = 0;
                    _say(origPeer, origLine.Text);
                }
            }
            Go();
        }

        public void Muted(bool on) { _muted = on; Go(); }

        void SendToAll(string text)
        {
            foreach (var m in _members) _say(m, text);
        }

        void Send()
        {
            string text = _typing.Text;
            if (text.Trim().Length == 0) return;
            _typing.Clear();
            _goal = 0;
            _picker = false;
            SendToAll(text);
        }

        void Wrote() { if (_typing.Text.Length > 0) _talk.Typed(Friend); _lit = true; }

        protected override bool ProcessCmdKey(ref Message m, Keys k)
        {
            if (_leaving) return true;
            switch (k)
            {
                case Keys.Escape: if (_picker) _picker = false; else { Leave(); return true; } break;
                case Keys.Tab: if (!_typing.Take()) _picker = !_picker; break;
                case Keys.PageUp: _goal += ClientSize.Height / 2f; break;
                case Keys.PageDown: _goal = Math.Max(0, _goal - ClientSize.Height / 2f); break;
                case Keys.Left: _typing.Move(-1); break;
                case Keys.Right: _typing.Move(1); break;
                case Keys.Control | Keys.V: try { if (Clipboard.ContainsText()) _typing.Add(Clipboard.GetText()); } catch (ExternalException) { } Wrote(); break;
                case Keys.Control | Keys.Back: _typing.Back(true); Wrote(); break;
                case Keys.Back: _typing.Back(false); Wrote(); break;
                case Keys.Enter: Send(); break;
                default: return base.ProcessCmdKey(ref m, k);
            }
            Go();
            return true;
        }

        // (also what the Windows emoji panel, Win + period, sends: one half of a sign after the other)
        string _half = "";
        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            e.Handled = true;
            if (char.IsControl(e.KeyChar) || _leaving) return;
            if (char.IsHighSurrogate(e.KeyChar)) { _half = e.KeyChar.ToString(); return; }
            _typing.Add(_half + e.KeyChar);
            _half = "";
            Wrote();
            Go();
        }

        protected override void Dispose(bool disposing) { if (disposing) { _blink.Dispose(); _clock.Dispose(); _paper.Dispose(); } base.Dispose(disposing); }
    }
}
