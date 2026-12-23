// SPDX-License-Identifier: GPL-3.0-or-later
// Messages over the running game: a see-through window that never takes the focus or a click, so the game keeps its keyboard
// focus and its controller. While a message is typed, and only then, the keys go here and not to the game.
#nullable enable
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    sealed class GameChat : Overlay
    {
        static readonly TimeSpan Life = TimeSpan.FromSeconds(9), Patience = TimeSpan.FromSeconds(30);
        readonly Paper _paper = new();
        readonly Typing _typing = new();
        readonly Func<List<string>> _friends;
        readonly Action<string, string> _say;
        readonly System.Windows.Forms.Timer _clock = new() { Interval = 250 };
        readonly List<(string Who, string Text, DateTime Until)> _lines = new();
        readonly GameKeys _keys;
        float _s = 1;
        string _to = "";
        DateTime _typed;
        public bool Typing => _keys.On;
        /// <summary>they were removed or blocked: what is being written to them goes nowhere</summary>
        public void Forget(string friend) { if (Typing && _to == friend) Stop(); }

        public GameChat(Func<List<string>> friends, Action<string, string> say)
        {
            _friends = friends; _say = say;
            _keys = new GameKeys(this, Press);
            Text = "OpenSmash messages";
            _ = Handle;
            _clock.Tick += (s, e) => Tick();
        }

        public static nint Smash() => GameKeys.Smash();

        public void Line(string who, string text)
        {
            _lines.Add((who, text, DateTime.UtcNow + Life));
            if (_lines.Count > 6) _lines.RemoveAt(0);
            Up();
        }

        /// <summary>ENTER in the game, or Ctrl+Alt+M: to whoever wrote last, or is played with. Pressed again it closes.</summary>
        public void Write(string to)
        {
            if (Typing) { Stop(); return; }
            var friends = _friends();
            if (friends.Count == 0) { Line("", "No friend is online."); return; }
            _to = friends.Contains(to) ? to : friends[0];
            _typing.Clear();
            if (!_keys.Take(Smash())) return;
            _typed = DateTime.UtcNow;
            Up();
        }

        void Stop() { _keys.Let(); _typing.Clear(); Up(); }

        void Tick()
        {
            if (!_keys.Look()) { _typing.Clear(); Up(); return; }   // (never holds the keys of another program)
            if (Typing && DateTime.UtcNow - _typed > Patience) { Stop(); return; }
            int before = _lines.Count;
            _lines.RemoveAll(l => l.Until < DateTime.UtcNow);
            if (_lines.Count != before || !Visible) Up();
        }

        void Up()
        {
            if (!_keys.Busy && _lines.Count == 0) { _clock.Stop(); Hide(); return; }
            nint game = Smash();
            if (game == 0) { Hide(); _clock.Start(); return; }
            var area = Screen.FromHandle(game).Bounds;
            _s = area.Height / 1080f;
            var size = new Size((int)(520 * _s), (int)(330 * _s));
            Bounds = new Rectangle(area.Left + (int)(28 * _s), area.Top + (int)(area.Height * .56f) - size.Height / 2, size.Width, size.Height);
            if (!Visible) Show();
            Draw(size, (dc, _) => { _paper.Begin(dc, size); Picture(); _paper.End(); });
            _clock.Start();
        }

        /// <summary>(tests: as it is drawn, without a game)</summary>
        internal void Snap(string file, string to)
        {
            _to = to; _snap = true; Copy = file; Size = new Size(520, 330);
            var size = Size;
            Draw(size, (dc, _) => { _paper.Begin(dc, size); Picture(); _paper.End(); });
            _snap = false; Copy = "";
        }
        bool _snap;

        void Picture()
        {
            float s = _s, W = Width, y = Height, px = 17 * s;
            _paper.Clear(Color.FromArgb(0, 0, 0, 0));
            if (Typing || _snap)
            {
                y -= 48 * s;
                _paper.Fill(new RectangleF(0, y, W, 48 * s), Color.FromArgb(235, 12, 12, 14), 8 * s);
                _paper.Fill(new RectangleF(0, y, 4 * s, 48 * s), Theme.Accent);
                string to = "To " + _to + ": ";
                float w = _paper.Text(to, px, true, Theme.Accent, new RectangleF(14 * s, y + 12 * s, W / 2, 30 * s)).Width, room = W - w - 30 * s;
                string t = _typing.Text + "|";
                while (t.Length > 2 && _paper.Text(t, px, false, Theme.Text, new RectangleF(0, 0, 9000, 30 * s), draw: false).Width > room) t = t[(char.IsHighSurrogate(t[0]) ? 2 : 1)..];
                _paper.Text(t, px, false, Theme.Text, new RectangleF(14 * s + w, y + 12 * s, room, 30 * s));
                y -= 26 * s;
                string help = _typing.Offer.Count > 0 ? "← → choose    Tab take    1-9 with Ctrl" : ":word emojis    Enter send    Esc close" + (_friends().Count > 1 ? "    Tab next friend" : "");
                _paper.Text(help, 12 * s, false, Theme.Muted, new RectangleF(14 * s, y + 4 * s, W, 20 * s));
                if (_typing.Offer.Count > 0)
                {
                    float cell = W / Typing_Offers;
                    y -= 46 * s;
                    _paper.Fill(new RectangleF(0, y, W, 44 * s), Color.FromArgb(225, 12, 12, 14), 8 * s);
                    for (int i = 0; i < _typing.Offer.Count; i++)
                    {
                        if (i == _typing.Marked) _paper.Fill(new RectangleF(i * cell + 3 * s, y + 3 * s, cell - 6 * s, 38 * s), Color.FromArgb(90, 255, 255, 255), 6 * s);
                        _paper.Text(_typing.Offer[i], 24 * s, false, Theme.Text, new RectangleF(i * cell, y + 6 * s, cell, 40 * s), 2);
                    }
                }
                y -= 6 * s;
            }
            for (int i = _lines.Count - 1; i >= 0 && y > 40 * s; i--)
            {
                var l = _lines[i];
                string who = l.Who.Length > 0 ? l.Who + ": " : "", all = who + l.Text;
                var size = _paper.Text(all, px, false, Theme.Text, new RectangleF(0, 0, W - 28 * s, 1000), wrap: true, draw: false);
                float h = size.Height + 14 * s;
                y -= h;
                _paper.Fill(new RectangleF(0, y, Math.Min(W, size.Width + 28 * s), h), Color.FromArgb(205, 12, 12, 14), 8 * s);
                _paper.Text(all, px, false, Theme.Text, new RectangleF(14 * s, y + 7 * s, W - 28 * s, size.Height + 4), wrap: true);
                if (who.Length > 0) _paper.Text(who, px, false, Theme.Accent, new RectangleF(14 * s, y + 7 * s, W - 28 * s, px * 1.5f));
                y -= 5 * s;
            }
        }
        const int Typing_Offers = OpenSmash.Launcher.Typing.Offers;

        void Press(int key, int scan, bool ctrl, bool alt)
        {
            if (!Typing) return;
            _typed = DateTime.UtcNow;
            switch (key)
            {
                case 0x1B: Stop(); return;
                case 0x0D: string text = _typing.Text, to = _to; Stop(); if (text.Trim().Length > 0) _say(to, text); return;
                case 0x08: _typing.Back(ctrl); break;
                case 0x25: _typing.Move(-1); break;
                case 0x27: _typing.Move(1); break;
                case 0x09: if (!_typing.Take()) { var f = _friends(); if (f.Count > 0) _to = f[(f.IndexOf(_to) + 1) % f.Count]; } break;
                case 'V' when ctrl && !alt: try { if (Clipboard.ContainsText()) _typing.Add(Clipboard.GetText()); } catch (ExternalException) { } break;
                case >= '1' and <= '9' when ctrl && !alt: _typing.Take(key - '1'); break;
                default: if (!ctrl || alt) _typing.Add(GameKeys.Letter(key, scan, ctrl && alt)); break;
            }
            Up();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _keys.Dispose(); _clock.Dispose(); _paper.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
