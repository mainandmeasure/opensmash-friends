// SPDX-License-Identifier: GPL-3.0-or-later
// A chat with one friend, in a window of its own: messages, all emojis, and the voice call.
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
        readonly Paper _paper = new();
        readonly Typing _typing = new();
        readonly List<(string Id, RectangleF R)> _hits = new();
        readonly float _s;
        string _hover = "";
        bool _picker, _muted;
        float _scroll, _pick;
        public string Friend { get; private set; }
        public void Rename(string name) { Friend = name; Text = name + " - OpenSmash chat"; AccessibleName = "Chat with " + name; Invalidate(); }

        public ChatWindow(string friend, Talk talk, Icon icon, Func<string, string> state, Action<string, string> say, Action<string, string, string> call, Func<bool?> mute, Point? near)
        {
            Friend = friend; _talk = talk; _state = state; _say = say; _call = call; _mute = mute;
            var screen = near is { } p ? Screen.FromPoint(p) : Screen.PrimaryScreen!;
            _s = Theme.MonitorScale(screen);
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Text = friend + " - OpenSmash chat";
            AccessibleName = "Chat with " + friend;
            Icon = icon;
            BackColor = Theme.Bg;
            KeyPreview = true;
            Size = new Size((int)(440 * _s), (int)Math.Min(600 * _s, screen.WorkingArea.Height * .9f));
            Location = new Point(screen.WorkingArea.Right - Width - (int)(24 * _s), screen.WorkingArea.Bottom - Height - (int)(24 * _s));
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Activated += (s, e) => _talk.Read(Friend);
        }

        public void News() { if (IsDisposed) return; if (ContainsFocus || ActiveForm == this) _talk.Read(Friend); Invalidate(); }

        static Color Mix(Color c, int a) => Color.FromArgb(a, c);

        protected override void OnPaint(PaintEventArgs e)
        {
            nint dc = e.Graphics.GetHdc();
            try { _paper.Begin(dc, ClientSize); Draw(); _paper.End(); }
            finally { e.Graphics.ReleaseHdc(dc); }
        }

        void Button(string id, string label, float x, float y, float w, float h, bool primary = false)
        {
            _paper.Fill(new RectangleF(x, y, w, h), primary ? _hover == id ? Theme.Accent2 : Theme.Accent : _hover == id ? Mix(Theme.Text, 60) : Mix(Theme.Text, 30), 6 * _s);
            float px = 13 * _s;
            _paper.Text(label, px, true, Theme.Text, new RectangleF(x, y + (h - px * 1.36f) / 2, w, h), 2);
            _hits.Add((id, new RectangleF(x, y, w, h)));
        }

        const float Head = 106;

        void Draw()
        {
            float s = _s, W = ClientSize.Width, H = ClientSize.Height, head = Head * s, pad = 16 * s;
            _hits.Clear();
            _paper.Clear(Theme.Bg);
            _paper.Fill(new RectangleF(0, 0, W, head), Theme.Bg3);
            _paper.Fill(new RectangleF(0, 0, 4 * s, head), Theme.Accent);
            _paper.Text(Friend, 18 * s, true, Theme.Text, new RectangleF(pad, 10 * s, W - 76 * s, 28 * s));
            bool mine = _talk.With.Equals(Friend, StringComparison.OrdinalIgnoreCase);
            string state = mine ? _talk.State switch { CallState.On => _muted ? "in a call, you are muted" : Voice.Tuned.Key != 0 ? "in a call: hold " + VoiceForm.Key(Voice.Tuned.Key) + " to talk" : "in a call", CallState.Calling => "calling...", CallState.Ringing => "is calling you", _ => _state(Friend) } : _state(Friend);
            _paper.Text(state, 12 * s, false, Theme.Muted, new RectangleF(pad, 36 * s, W - 76 * s, 20 * s));
            Button("close", "✕", W - 52 * s, 12 * s, 36 * s, 34 * s);
            // a row of its own for the call, with words on the buttons
            float by = 62 * s, bh = 32 * s, gap = 8 * s, devices = 200 * s, left = W - 2 * pad - devices - gap, half = (left - gap) / 2;
            _number = mine ? _talk.Number : "";
            if (!mine || _talk.State == CallState.None) Button("call", "📞  CALL", pad, by, left, bh, true);
            else if (_talk.State == CallState.Ringing) { Button("answer", "ANSWER", pad, by, half, bh, true); Button("hang", "DECLINE", pad + half + gap, by, half, bh); }
            else if (_talk.State == CallState.On) { Button("hang", "HANG UP", pad, by, half, bh, true); Button("mute", _muted ? "🔇 UNMUTE" : "🎤 MUTE", pad + half + gap, by, half, bh); }
            else Button("hang", "HANG UP", pad, by, left, bh, true);
            Button("voice", "🎧  MIC + SPEAKERS", W - pad - devices, by, devices, bh);

            // the line to type in
            float ih = Math.Min(110 * s, Math.Max(26 * s, _paper.Text(_typing.Text + "|", 15 * s, false, Theme.Text, new RectangleF(0, 0, W - 2 * pad - 84 * s, 1000), wrap: true, draw: false).Height)) + 18 * s;
            float iy = H - pad - ih;
            _paper.Fill(new RectangleF(pad, iy, W - 2 * pad, ih), Theme.Bg3, 8 * s);
            var line = new RectangleF(pad + 12 * s, iy + 9 * s, W - 2 * pad - 84 * s, ih - 18 * s);
            if (_typing.Text.Length == 0) _paper.Text("Write a message  ( : for emojis )", 15 * s, false, Theme.Dim, line);
            else
            {
                float full = _paper.Text(_typing.Text + "|", 15 * s, false, Theme.Text, new RectangleF(0, 0, line.Width, 1000), wrap: true, draw: false).Height;
                _paper.Clip(line);
                _paper.Text(_typing.Text + "|", 15 * s, false, Theme.Text, new RectangleF(line.X, line.Bottom - Math.Max(full, line.Height), line.Width, full + 10), wrap: true);
                _paper.Unclip();
            }
            if (_hover == "pick" || _picker) _paper.Fill(new RectangleF(W - pad - 44 * s, iy + ih - 40 * s, 40 * s, 36 * s), Mix(Theme.Text, 45), 6 * s);
            _paper.Text("😀", 20 * s, false, Theme.Text, new RectangleF(W - pad - 40 * s, iy + ih - 36 * s, 32 * s, 30 * s), 2);
            _hits.Add(("pick", new RectangleF(W - pad - 44 * s, iy + ih - 40 * s, 40 * s, 36 * s)));
            float bottom = iy - 8 * s;

            if (_typing.Offer.Count > 0)
            {
                float cell = (W - 2 * pad) / Typing.Offers;
                bottom -= 42 * s;
                for (int i = 0; i < _typing.Offer.Count; i++) Sign("offer:" + i, _typing.Offer[i], pad + i * cell, bottom, cell, 40 * s, i == _typing.Marked);
                bottom -= 6 * s;
            }
            if (_picker)
            {
                const int Columns = 9;
                float cell = (W - 2 * pad) / Columns, ph = Math.Min(230 * s, bottom - head - 60 * s);
                bottom -= ph;
                int rows = (Emoji.All.Length + Columns - 1) / Columns;
                _pick = Math.Clamp(_pick, 0, Math.Max(0, rows * cell - ph));
                var box = new RectangleF(pad, bottom, W - 2 * pad, ph);
                _paper.Fill(box, Theme.Bg2, 8 * s);
                _paper.Clip(box);
                for (int row = (int)(_pick / cell); row < rows && row * cell - _pick < ph; row++)
                    for (int c = 0; c < Columns && row * Columns + c < Emoji.All.Length; c++)
                        Sign("emoji:" + (row * Columns + c), Emoji.All[row * Columns + c].Sign, pad + c * cell, bottom + row * cell - _pick, cell, cell, false, box);
                _paper.Unclip();
                bottom -= 8 * s;
            }

            // the messages, the newest at the bottom
            var area = new RectangleF(0, head, W, bottom - head);
            _paper.Clip(area);
            float y = bottom + _scroll, wide = W * .74f;
            var chat = _talk.Chat(Friend);
            if (chat.Count == 0) _paper.Text("No messages yet. They go straight to " + Friend + "'s PC and are not saved.", 13 * s, false, Theme.Dim, new RectangleF(pad, head + 24 * s, W - 2 * pad, 60 * s), 2, true);
            for (int i = chat.Count - 1; i >= 0; i--)
            {
                var m = chat[i];
                bool big = OnlyEmoji(m.Text);
                float px = (big ? 34 : 15) * s;
                var size = _paper.Text(m.Text, px, false, Theme.Text, new RectangleF(0, 0, wide, 4000), wrap: true, draw: false);
                float bw = Math.Min(wide, size.Width) + 24 * s, bhigh = size.Height + 14 * s;
                string under = m.State.Length > 0 ? m.State : m.At.ToString("HH:mm");
                y -= 17 * s;
                if (y < area.Bottom && y > head - 20 * s) _paper.Text(under, 11 * s, false, m.State.StartsWith("not") ? Theme.Bad : Theme.Dim, new RectangleF(pad + 4 * s, y, W - 2 * pad - 8 * s, 16 * s), m.Mine ? 1 : 0);
                y -= bhigh;
                float x = m.Mine ? W - pad - bw : pad;
                if (y < area.Bottom && y + bhigh > head)
                {
                    if (!big) _paper.Fill(new RectangleF(x, y, bw, bhigh), m.Mine ? Mix(Theme.Accent, 170) : Theme.Bg3, 10 * s);
                    _paper.Text(m.Text, px, false, Theme.Text, new RectangleF(x + 12 * s, y + 6 * s, Math.Max(size.Width + 1, bw - 24 * s), size.Height + 4), wrap: true);
                }
                y -= 8 * s;
            }
            _paper.Unclip();
            float above = head - (y - _scroll);   // how much stands above the window
            if (_scroll > Math.Max(0, above)) { _scroll = Math.Max(0, above); Invalidate(); }
        }

        static bool OnlyEmoji(string t) => t.Length <= 24 && !t.Any(c => c < 0x2000 && c != ' ') && t.Trim().Length > 0;

        void Sign(string id, string sign, float x, float y, float w, float h, bool marked, RectangleF? within = null)
        {
            var r = new RectangleF(x, y, w, h);
            if (marked || _hover == id) _paper.Fill(new RectangleF(x + 2, y + 2, w - 4, h - 4), Mix(Theme.Text, 45), 6 * _s);
            float px = 22 * _s;
            _paper.Text(sign, px, false, Theme.Text, new RectangleF(x, y + (h - px * 1.36f) / 2, w, h), 2);
            if (within is { } b) r.Intersect(b);
            _hits.Add((id, r));
        }

        string At(Point p) { for (int i = _hits.Count - 1; i >= 0; i--) if (_hits[i].R.Contains(p)) return _hits[i].Id; return ""; }
        protected override void OnMouseMove(MouseEventArgs e) { string id = At(e.Location); if (id == _hover) return; _hover = id; Cursor = id.Length > 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { _hover = ""; Invalidate(); }
        protected override void OnMouseWheel(MouseEventArgs e) { if (_picker && e.Y > ClientSize.Height / 2) _pick -= e.Delta * .6f * _s; else _scroll = Math.Max(0, _scroll + e.Delta * .6f * _s); Invalidate(); }

        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern nint SendMessage(nint window, int msg, nint w, nint l);
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            string id = At(e.Location);
            if (id.Length == 0) { if (e.Y < Head * _s) { ReleaseCapture(); SendMessage(Handle, 0xA1, 2, 0); } return; }
            if (id == "close") { Close(); return; }
            if (id == "pick") _picker = !_picker;
            else if (id is "call" or "answer" or "hang") _call(Friend, id == "answer" ? "answercall" : id, _number);
            else if (id == "voice") _call(Friend, "voice", "");
            else if (id == "mute") _muted = _mute() == true;
            else if (id.StartsWith("offer:")) _typing.Take(int.Parse(id[6..]));
            else if (id.StartsWith("emoji:")) _typing.Add(Emoji.All[int.Parse(id[6..])].Sign);
            Invalidate();
        }

        public void Muted(bool on) { _muted = on; Invalidate(); }

        protected override bool ProcessCmdKey(ref Message m, Keys k)
        {
            switch (k)
            {
                case Keys.Escape: if (_picker) _picker = false; else { Close(); return true; } break;
                case Keys.Tab: if (!_typing.Take()) _picker = !_picker; break;
                case Keys.PageUp: _scroll += ClientSize.Height / 2f; break;
                case Keys.PageDown: _scroll = Math.Max(0, _scroll - ClientSize.Height / 2f); break;
                case Keys.Left: _typing.Move(-1); break;
                case Keys.Right: _typing.Move(1); break;
                case Keys.Control | Keys.V: try { if (Clipboard.ContainsText()) _typing.Add(Clipboard.GetText()); } catch (ExternalException) { } break;
                case Keys.Control | Keys.Back: _typing.Back(true); break;
                case Keys.Back: _typing.Back(false); break;
                case Keys.Enter:
                    string text = _typing.Text;
                    if (text.Trim().Length > 0) { _typing.Clear(); _scroll = 0; _say(Friend, text); }
                    break;
                default: return base.ProcessCmdKey(ref m, k);
            }
            Invalidate();
            return true;
        }

        // (also what the Windows emoji panel, Win + period, sends: one half of a sign after the other)
        string _half = "";
        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            e.Handled = true;
            if (char.IsControl(e.KeyChar)) return;
            if (char.IsHighSurrogate(e.KeyChar)) { _half = e.KeyChar.ToString(); return; }
            _typing.Add(_half + e.KeyChar);
            _half = "";
            Invalidate();
        }

        protected override void Dispose(bool disposing) { if (disposing) _paper.Dispose(); base.Dispose(disposing); }
    }
}
