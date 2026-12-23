// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Editor = OpenSmash.Launcher.Typing;

namespace OpenSmash.Launcher
{
    sealed class GameChat : Overlay
    {
        const int History = 48;
        const int Frame = 17, Idle = 250;
        const int Transparent = 0x20, ExStyle = -20;
        const int LeftEdge = 1, RightEdge = 2, TopEdge = 4, BottomEdge = 8;
        const int MovePanel = 16, Slider = 32;
        const int StayButton = 40, FadeButton = 41, ResetButton = 42, DoneButton = 43;

        sealed class Message
        {
            public readonly string Who, Text, Time;
            public readonly bool Mine;
            public readonly long Born;
            public readonly Color Ink;
            public float MeasuredAt, MeasuredScale, Width, Height;

            public Message(string who, string text, bool mine, long born, string time)
            {
                Who = who;
                Text = text;
                Mine = mine && who.Length != 0;
                Born = born;
                Time = time;
                Ink = Mine ? Theme.Accent : NameColor(who);
            }
        }

        sealed class Writer
        {
            public readonly string Who;
            public long Born, Until;

            public Writer(string who, long now)
            {
                Who = who;
                Born = now;
                Until = now + ChatLook.Writing;
            }
        }

        readonly record struct Portrait(string Who, RectangleF Box, RectangleF Clip, Color Ink, float Alpha);

        readonly Paper _paper = new();
        readonly Editor _typing = new();
        readonly Func<List<string>> _friends;
        readonly Action<string, string> _say;
        readonly Func<string, (string Picture, string Root)> _face;
        readonly Action<string> _lookChanged;
        readonly GameKeys _keys;
        readonly System.Windows.Forms.Timer _clock = new() { Interval = Idle };
        readonly List<Message> _lines = new(History);
        readonly List<Writer> _writers = new();
        readonly List<Portrait> _portraits = new(16);
        readonly ChatLook.Row[] _rows = new ChatLook.Row[History];
        readonly ChatLook.Slot[] _slots = new ChatLook.Slot[History];
        readonly WinEvent _foreground;
        readonly Action<nint, nint> _paint;
        readonly Func<Color, Color> _avatarFade;

        ChatLook.Settings _look;
        Rectangle _area, _startBounds;
        Point _startMouse;
        int _drag;
        float _s = 1, _avatarAlpha;
        Font? _letter;
        float _letterScale;
        string _to = "", _saved = "", _recipient = "";
        string _entry = "", _shown = "";
        float _entryRoom = -1, _entryScale;
        bool _moreFriends, _dirty, _moving, _disposed, _preview;
        bool _arranging, _wakePosted;
        long _typed, _now, _lastDraw = -1000;
        nint _watch;
        Size _canvas;

        public bool Typing => _keys.On;
        public bool Arranging => _arranging;
        public string Look => ChatLook.Format(_look);

        public GameChat(Func<List<string>> friends, Action<string, string> say,
            Func<string, (string Picture, string Root)> face, string look, Action<string> lookChanged)
            : this(friends, say, face, look, lookChanged, false) { }

        GameChat(Func<List<string>> friends, Action<string, string> say,
            Func<string, (string Picture, string Root)> face, string look,
            Action<string> lookChanged, bool preview)
        {
            _friends = friends;
            _say = say;
            _face = face;
            _lookChanged = lookChanged;
            _look = ChatLook.Parse(look);
            _saved = Look;
            _preview = preview;
            _keys = new GameKeys(this, Press);
            _foreground = Foreground;
            _paint = PaintLayer;
            _avatarFade = AvatarFade;
            Text = "OpenSmash messages";
            AutoScaleMode = AutoScaleMode.None;
            _ = Handle;
            _clock.Tick += Tick;
            if (!preview && _look.Mode == "stay") UpdatePanel(true);
        }

        public static nint Smash() => GameKeys.Smash();

        protected override CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                if (_arranging) p.ExStyle &= ~Transparent;
                return p;
            }
        }

        static Color NameColor(string name)
        {
            uint hash = 2166136261;
            foreach (char c in name) hash = unchecked((hash ^ c) * 16777619);
            return (hash % 7) switch
            {
                0 => Color.FromArgb(112, 213, 255),
                1 => Color.FromArgb(255, 177, 125),
                2 => Color.FromArgb(130, 230, 188),
                3 => Color.FromArgb(205, 172, 255),
                4 => Color.FromArgb(255, 153, 198),
                5 => Color.FromArgb(246, 218, 122),
                _ => Color.FromArgb(151, 184, 255)
            };
        }

        public void Line(string who, string text, bool mine = false)
        {
            if (_disposed) return;
            if (_lines.Count == History) _lines.RemoveAt(0);
            _lines.Add(new Message(who, text, mine, Environment.TickCount64,
                DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture)));
            if (who.Length != 0) RemoveWriter(who);
            UpdatePanel(true);
        }

        public void Writes(string friend, bool on)
        {
            if (_disposed || friend.Length == 0) return;
            long now = Environment.TickCount64;
            for (int i = 0; i < _writers.Count; i++)
            {
                var w = _writers[i];
                if (w.Who != friend) continue;
                if (on)
                {
                    if (w.Until <= now) w.Born = now;
                    w.Until = now + ChatLook.Writing;
                }
                else _writers.RemoveAt(i);
                UpdatePanel(true);
                return;
            }
            if (!on) return;
            if (_writers.Count == 12) _writers.RemoveAt(0);
            _writers.Add(new Writer(friend, now));
            UpdatePanel(true);
        }

        bool RemoveWriter(string friend)
        {
            for (int i = _writers.Count - 1; i >= 0; i--)
                if (_writers[i].Who == friend)
                {
                    _writers.RemoveAt(i);
                    return true;
                }
            return false;
        }

        public void Forget(string friend)
        {
            if (_disposed) return;
            bool changed = RemoveWriter(friend);
            if (Typing && _to == friend)
            {
                Stop();
                return;
            }
            if (changed) UpdatePanel(true);
        }

        public void Write(string to)
        {
            if (_disposed) return;
            if (Typing) { Stop(); return; }
            if (Arranging) EndArrange();
            var friends = _friends();
            if (friends.Count == 0) { Line("", "No friend is online."); return; }
            Recipient(friends.Contains(to) ? to : friends[0], friends.Count);
            _typing.Clear();
            if (!_keys.Take(Smash())) return;
            _typed = Environment.TickCount64;
            UpdatePanel(true);
        }

        void Recipient(string name, int count)
        {
            _to = name;
            _recipient = "To " + name;
            _moreFriends = count > 1;
        }

        void Stop()
        {
            _keys.Let();
            _typing.Clear();
            UpdatePanel(true);
        }

        public void Remode(string mode)
        {
            if (_disposed || mode is not ("stay" or "fade") || mode == _look.Mode) return;
            _look = _look with { Mode = mode };
            if (!Arranging) Save();
            UpdatePanel(true);
        }

        public void Arrange()
        {
            if (_disposed) return;
            if (Arranging) { EndArrange(); return; }
            if (Smash() == 0) return;
            if (Typing) Stop();
            _arranging = true;
            MouseStyle();
            // Discard an Escape press from before arrangement began.
            GameKeys.Pressed(0x1B);
            UpdatePanel(true);
        }

        void EndArrange()
        {
            if (!Arranging) return;
            _arranging = false;
            EndDrag();
            MouseStyle();
            Cursor = Cursors.Default;
            Save();
            UpdatePanel(true);
        }

        void Save()
        {
            string value = Look;
            if (value == _saved) return;
            _saved = value;
            _lookChanged(value);
        }

        void MouseStyle()
        {
            if (!IsHandleCreated) return;
            int style = GetWindowLongW(Handle, ExStyle);
            SetWindowLongW(Handle, ExStyle, Arranging ? style & ~Transparent : style | Transparent);
            SetWindowPos(Handle, 0, 0, 0, 0, 0, 0x37);
        }

        bool Wanted => _look.Mode == "stay" || Arranging || _keys.Busy ||
            _lines.Count != 0 || _writers.Count != 0;

        // An out-of-context foreground event wakes a hidden panel without a polling timer.
        void Watch(bool on)
        {
            if (_preview) return;
            if (on && _watch == 0)
                _watch = SetWinEventHook(3, 3, 0, _foreground, 0, 0, 0);
            else if (!on && _watch != 0)
            {
                UnhookWinEvent(_watch);
                _watch = 0;
            }
        }

        void Foreground(nint hook, uint kind, nint window, int obj, int child, uint thread, uint time)
        {
            if (_disposed || _wakePosted || !IsHandleCreated) return;
            _wakePosted = true;
            try
            {
                BeginInvoke((Action)Wake);
            }
            catch (InvalidOperationException) { _wakePosted = false; }
        }

        void Wake()
        {
            _wakePosted = false;
            if (!_disposed) UpdatePanel(false);
        }

        void Tick(object? sender, EventArgs e)
        {
            if (_disposed) return;
            if (Arranging && Smash() != 0 && GameKeys.Pressed(0x1B))
            {
                EndArrange();
                return;
            }
            if (_drag != 0)
            {
                if ((Control.MouseButtons & MouseButtons.Left) == 0) EndDrag();
                else DragTo(Control.MousePosition);
            }
            UpdatePanel(false);
        }

        bool Expire(long now)
        {
            bool changed = false;
            for (int i = _lines.Count - 1; i >= 0; i--)
            {
                var m = _lines[i];
                if (!ChatLook.Expired(now - m.Born, _look.Mode == "stay", m.Who.Length == 0)) continue;
                _lines.RemoveAt(i);
                changed = true;
            }
            for (int i = _writers.Count - 1; i >= 0; i--)
                if (_writers[i].Until <= now)
                {
                    _writers.RemoveAt(i);
                    changed = true;
                }
            return changed;
        }

        void UpdatePanel(bool changed)
        {
            if (_disposed || _preview) return;
            long now = Environment.TickCount64;
            _dirty |= changed;
            if (!_keys.Look())
            {
                _typing.Clear();
                _dirty = true;
            }
            if (Typing && now - _typed >= ChatLook.Patience)
            {
                _keys.Let();
                _typing.Clear();
                _dirty = true;
            }
            _dirty |= Expire(now);

            nint game = Wanted ? Smash() : 0;
            if (game == 0)
            {
                if (Arranging)
                {
                    _arranging = false;
                    EndDrag();
                    MouseStyle();
                    Cursor = Cursors.Default;
                    Save();
                }
                if (_keys.Busy) _keys.Drop();
                _clock.Stop();
                _moving = false;
                if (Visible) Hide();
                Watch(Wanted);
                return;
            }

            Watch(true);
            var area = Screen.FromHandle(game).Bounds;
            if (_area != area)
            {
                EndDrag();
                _area = area;
                _s = area.Height / 1080f;
                _dirty = true;
            }
            var bounds = ChatLook.Bounds(_look, area);
            if (Bounds != bounds)
            {
                bool resized = Size != bounds.Size;
                Place(bounds);
                _dirty |= resized;
            }

            bool moving = _writers.Count != 0;
            long next = long.MaxValue;
            for (int i = _lines.Count - 1; i >= 0; i--)
            {
                var m = _lines[i];
                long age = now - m.Born;
                bool temporary = _look.Mode == "fade" || m.Who.Length == 0;
                moving |= ChatLook.NeedsFrame(age, temporary);
                if (temporary && age < ChatLook.Life)
                    next = Math.Min(next, ChatLook.Life - age);
            }

            bool reveal = !Visible;
            if (reveal) _dirty = true;
            bool due = moving || _moving || _dirty;
            if (due && (reveal || now - _lastDraw >= Frame))
            {
                _now = now;
                _canvas = bounds.Size;
                Draw(_canvas, _paint);
                _lastDraw = now;
                _dirty = false;
                _moving = moving;
                if (reveal) Show();
            }
            else if (due) _dirty = true;

            int interval = moving || _moving || _dirty || _drag != 0
                ? Frame : ChatLook.IdleDelay(next);
            if (_clock.Interval != interval) _clock.Interval = interval;
            if (!_clock.Enabled) _clock.Start();
        }

        void Place(Rectangle bounds)
        {
            SetWindowPos(Handle, 0, bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x14);
        }

        protected override void WndProc(ref System.Windows.Forms.Message m)
        {
            if (m.Msg == 0x21) { m.Result = 3; return; } // WM_MOUSEACTIVATE: MA_NOACTIVATE
            if (m.Msg == 0x84 && !Arranging) { m.Result = -1; return; }
            if (Arranging)
            {
                switch (m.Msg)
                {
                    case 0x201:
                        MouseDownAt(Control.MousePosition);
                        m.Result = 0;
                        return;
                    case 0x200:
                        if (_drag != 0) DragTo(Control.MousePosition);
                        else ChooseCursor(Hit(PointToClient(Control.MousePosition)));
                        m.Result = 0;
                        return;
                    case 0x202:
                        if (_drag != 0) DragTo(Control.MousePosition);
                        EndDrag();
                        m.Result = 0;
                        return;
                    case 0x20A:
                        int delta = unchecked((short)((long)m.WParam >> 16));
                        OpacityAt(_look.Opacity + delta / 120d * .05);
                        m.Result = 0;
                        return;
                    case 0x215:
                    case 0x1F:
                        _drag = 0;
                        break;
                }
            }
            base.WndProc(ref m);
        }

        RectangleF ButtonBox(int id)
        {
            float pad = 12 * _s, gap = 4 * _s;
            float w = (Width - 2 * pad - 3 * gap) / 4;
            return new RectangleF(pad + (id - StayButton) * (w + gap), 11 * _s, w, 25 * _s);
        }

        RectangleF Track => new(82 * _s, 43 * _s, Math.Max(10 * _s, Width - 143 * _s), 16 * _s);

        int Hit(Point p)
        {
            float e = Math.Max(4, 8 * _s);
            int edge = p.X < e ? LeftEdge : p.X >= Width - e ? RightEdge : 0;
            edge |= p.Y < e ? TopEdge : p.Y >= Height - e ? BottomEdge : 0;
            if (edge != 0) return edge;
            for (int id = StayButton; id <= DoneButton; id++)
                if (ButtonBox(id).Contains(p)) return id;
            var track = Track;
            track.Inflate(5 * _s, 3 * _s);
            return track.Contains(p) ? Slider : MovePanel;
        }

        void ChooseCursor(int hit)
        {
            Cursor = hit switch
            {
                LeftEdge or RightEdge => Cursors.SizeWE,
                TopEdge or BottomEdge => Cursors.SizeNS,
                (LeftEdge | TopEdge) or (RightEdge | BottomEdge) => Cursors.SizeNWSE,
                (RightEdge | TopEdge) or (LeftEdge | BottomEdge) => Cursors.SizeNESW,
                MovePanel => Cursors.SizeAll,
                _ => Cursors.Hand
            };
        }

        void MouseDownAt(Point screen)
        {
            int hit = Hit(PointToClient(screen));
            switch (hit)
            {
                case StayButton: Remode("stay"); return;
                case FadeButton: Remode("fade"); return;
                case ResetButton:
                    _look = ChatLook.Default;
                    UpdatePanel(true);
                    return;
                case DoneButton: EndArrange(); return;
            }
            _startMouse = screen;
            _startBounds = Bounds;
            _drag = hit;
            Capture = true;
            ChooseCursor(hit);
            if (hit == Slider) DragTo(screen);
            if (_clock.Interval != Frame) _clock.Interval = Frame;
        }

        void EndDrag()
        {
            _drag = 0;
            if (Capture) Capture = false;
        }

        void OpacityAt(double value)
        {
            double alpha = Math.Clamp(value, .15, 1);
            if (Math.Abs(alpha - _look.Opacity) < .00001) return;
            _look = _look with { Opacity = alpha };
            UpdatePanel(true);
        }

        void DragTo(Point screen)
        {
            if (_drag == 0 || !Arranging) return;
            if (_drag == Slider)
            {
                var track = Track;
                OpacityAt(.15 + .85 * (PointToClient(screen).X - track.Left) / track.Width);
                return;
            }
            var target = ChatLook.Drag(_startBounds, _area, screen.X - _startMouse.X,
                screen.Y - _startMouse.Y, _drag);
            if (target == Bounds) return;
            bool resized = Size != target.Size;
            _look = ChatLook.FromBounds(_look, target, _area);
            Place(target);
            if (resized) UpdatePanel(true);
        }

        void Press(int key, int scan, bool ctrl, bool alt)
        {
            if (!Typing || _disposed) return;
            _typed = Environment.TickCount64;
            switch (key)
            {
                case 0x1B: Stop(); return;
                case 0x0D:
                    string text = _typing.Text, to = _to;
                    Stop();
                    if (!string.IsNullOrWhiteSpace(text)) _say(to, text);
                    return;
                case 0x08: _typing.Back(ctrl); break;
                case 0x25: _typing.Move(-1); break;
                case 0x27: _typing.Move(1); break;
                case 0x09:
                    if (!_typing.Take())
                    {
                        var f = _friends();
                        if (f.Count > 0) Recipient(f[(f.IndexOf(_to) + 1) % f.Count], f.Count);
                    }
                    break;
                case 'C' when ctrl && alt:
                    // GameKeys keeps this chord while it owns the keyboard.
                    Arrange();
                    return;
                case 'V' when ctrl && !alt:
                    try { if (Clipboard.ContainsText()) _typing.Add(Clipboard.GetText()); }
                    catch (ExternalException) { }
                    break;
                case >= '1' and <= '9' when ctrl && !alt:
                    _typing.Take(key - '1');
                    break;
                default:
                    if (!ctrl || alt) _typing.Add(GameKeys.Letter(key, scan, ctrl && alt));
                    break;
            }
            UpdatePanel(true);
        }

        float Background => (float)_look.Opacity;
        float ForegroundAlpha => ChatLook.TextOpacity(Background);
        float W => _canvas.Width;
        float H => _canvas.Height;

        static Color A(Color color, float alpha) => Theme.Fade(color, Math.Clamp(alpha, 0, 1));

        void PaintLayer(nint dc, nint bits)
        {
            _portraits.Clear();
            _paper.Begin(dc, _canvas);
            try
            {
                _paper.Clear(Color.FromArgb(0, 0, 0, 0));
                Picture();
            }
            finally { _paper.End(); }

            // Direct2D must finish before GDI+ touches the same premultiplied pixels.
            if (_portraits.Count == 0) return;
            if (_letter == null || _letterScale != _s)
            {
                _letter?.Dispose();
                _letter = Theme.Body(15 * _s, true);
                _letterScale = _s;
            }
            using var surface = new Bitmap(_canvas.Width, _canvas.Height, _canvas.Width * 4,
                PixelFormat.Format32bppPArgb, bits);
            using var g = Graphics.FromImage(surface);
            g.CompositingMode = CompositingMode.SourceOver;
            foreach (var p in _portraits)
            {
                if (p.Alpha <= 0 || !p.Clip.IntersectsWith(p.Box)) continue;
                var face = _face(p.Who);
                _avatarAlpha = p.Alpha;
                g.SetClip(p.Clip, CombineMode.Replace);
                Avatar.Draw(g, face.Picture ?? "", p.Who, face.Root ?? "",
                    p.Box.X, p.Box.Y, p.Box.Width, true, p.Ink, _letter, _avatarFade);
            }
        }

        Color AvatarFade(Color c) => A(c, _avatarAlpha);

        void Face(string who, float x, float y, RectangleF clip, Color ink, float alpha)
        {
            if (who.Length == 0 || alpha <= 0) return;
            _portraits.Add(new Portrait(who, new RectangleF(x, y, 34 * _s, 34 * _s), clip, ink, alpha));
        }

        void Card(RectangleF r, float alpha, bool mine = false, float radius = 11)
        {
            if (r.Width <= 0 || r.Height <= 0 || alpha <= 0) return;
            float s = _s, corner = Math.Min(radius * s, Math.Min(r.Width, r.Height) * .5f);
            var shadow = r;
            shadow.Inflate(2 * s, 2 * s);
            shadow.Offset(0, 3 * s);
            _paper.Fill(shadow, A(Color.Black, .12f * alpha), corner + 2 * s);
            shadow = r;
            shadow.Offset(0, 2 * s);
            _paper.Fill(shadow, A(Color.Black, .24f * alpha), corner);

            var upper = Color.FromArgb(34, 38, 50);
            var lower = Color.FromArgb(17, 19, 28);
            if (mine)
            {
                upper = Theme.Mix(upper, Theme.Accent, .31f);
                lower = Theme.Mix(lower, Theme.Accent, .17f);
            }
            _paper.Blend(r, A(upper, alpha), A(lower, alpha), corner);
            float edge = Math.Max(1, s);
            if (r.Width > 2 * corner)
                _paper.Fill(new RectangleF(r.X + corner, r.Y, r.Width - 2 * corner, edge),
                    A(mine ? Theme.Accent : Color.White, alpha * .28f), edge / 2);
        }

        void Label(string text, float px, bool bold, Color ink, RectangleF box, int align = 0)
        {
            if (box.Width > 0 && box.Height > 0 && text.Length > 0)
                _paper.Text(text, px * _s, bold, ink, box, align);
        }

        void Picture()
        {
            float s = _s, top = 5 * s, bottom = H - 7 * s;
            bool stay = _look.Mode == "stay";
            if (Arranging)
            {
                // Non-zero alpha across the client area also makes empty space draggable.
                _paper.Fill(new RectangleF(0, 0, W, H), Color.FromArgb(1, 0, 0, 0));
                Card(new RectangleF(3 * s, 3 * s, W - 6 * s, H - 6 * s), Background * .64f);
                ArrangeBar();
                top = 66 * s;
                bottom = H - 29 * s;
            }
            else if (stay)
            {
                Card(new RectangleF(4 * s, 3 * s, W - 8 * s, H - 9 * s), Background * .66f);
                _paper.Fill(new RectangleF(16 * s, 15 * s, 6 * s, 6 * s), A(Theme.Accent, ForegroundAlpha), 3 * s);
                Label("FRIENDS", 12, true, A(Theme.Text, ForegroundAlpha),
                    new RectangleF(29 * s, 9 * s, W - 46 * s, 20 * s));
                _paper.Fill(new RectangleF(14 * s, 32 * s, W - 28 * s, Math.Max(1, s)),
                    A(Color.White, .12f * ForegroundAlpha));
                top = 39 * s;
                bottom -= 4 * s;
            }

            if (Typing || _previewTyping) bottom = Composer(bottom);
            if (bottom <= top) return;

            var clip = new RectangleF(5 * s, top, W - 10 * s, bottom - top);
            _paper.Clip(clip);
            try
            {
                if (_writers.Count != 0) bottom = Dots(bottom, clip);
                if (bottom <= top) return;
                if (_lines.Count == 0)
                {
                    if ((stay || Arranging) && _writers.Count == 0 && !Typing && !_previewTyping)
                        Label("ENTER writes a message", 14, false, A(Theme.Muted, ForegroundAlpha * .85f),
                            new RectangleF(12 * s, top + (bottom - top - 22 * s) / 2, W - 24 * s, 22 * s), 2);
                    return;
                }
                Messages(top, bottom, clip);
            }
            finally { _paper.Unclip(); }
        }

        void Measure(Message m, float room)
        {
            if (m.MeasuredAt == room && m.MeasuredScale == _s) return;
            bool note = m.Who.Length == 0;
            float px = (note ? 13 : 16) * _s;
            var size = _paper.Text(m.Text, px, false, Theme.Text,
                new RectangleF(0, 0, room, 30000), wrap: true, draw: false);
            m.Width = Math.Min(room, MathF.Ceiling(size.Width + _s));
            m.Height = Math.Max((note ? 18 : 22) * _s, MathF.Ceiling(size.Height));
            if (!note)
            {
                float name = _paper.Text(m.Who, 13 * _s, true, Theme.Text,
                    new RectangleF(0, 0, room, 40 * _s), draw: false).Width;
                m.Width = Math.Min(room, Math.Max(m.Width, name + 2 * _s));
            }
            m.MeasuredAt = room;
            m.MeasuredScale = _s;
        }

        void Messages(float top, float bottom, RectangleF clip)
        {
            float s = _s, room = Math.Max(1, W - 131 * s);
            int count = _lines.Count;
            for (int i = 0; i < count; i++)
            {
                var m = _lines[i];
                bool note = m.Who.Length == 0;
                Measure(m, note ? Math.Max(1, W - 61 * s) : room);
                _rows[i] = new ChatLook.Row(m.Who, m.Mine, m.Height / s, _now - m.Born);
            }
            int first = ChatLook.Layout(_rows.AsSpan(0, count), _slots.AsSpan(0, count),
                (bottom - top) / s, _look.Mode == "stay");
            for (int i = first; i < count; i++)
            {
                var slot = _slots[i];
                if (slot.Height <= 0 || slot.Alpha <= 0) continue;
                var m = _lines[i];
                float y = top + slot.Y * s, h = slot.Height * s;
                float a = slot.Alpha, ink = ForegroundAlpha * a;
                float shift = slot.Offset * s;
                var rowClip = RectangleF.Intersect(clip, new RectangleF(0, y, W, h + 4 * s));
                if (rowClip.Width <= 0 || rowClip.Height <= 0) continue;
                _paper.Clip(rowClip);
                try
                {
                    if (m.Who.Length == 0)
                    {
                        float w = Math.Min(W - 24 * s, m.Width + 32 * s);
                        float x = (W - w) / 2;
                        Card(new RectangleF(x, y + shift, w, h), Background * a * .87f, false, 9);
                        _paper.Text(m.Text, 13 * s, false, A(Theme.Text, ink * .88f),
                            new RectangleF(x + 12 * s, y + shift + 5 * s, w - 24 * s, m.Height + 2 * s),
                            2, wrap: true);
                        continue;
                    }

                    float wBubble = Math.Min(W - 70 * s, Math.Max(102 * s, m.Width + 65 * s));
                    float xBubble = m.Mine ? W - 53 * s - wBubble + shift : 53 * s - shift;
                    float nameH = slot.Header ? 19 * s : 0;
                    float bodyY = y + 6 * s + nameH;
                    float xText = xBubble + 11 * s;
                    float textRoom = wBubble - 64 * s;
                    Card(new RectangleF(xBubble, y, wBubble, h), Background * a, m.Mine,
                        slot.Header ? 11 : 8);

                    if (slot.Header)
                    {
                        float avatarX = m.Mine ? W - 45 * s + shift : 11 * s - shift;
                        Face(m.Who, avatarX, y + 2 * s, rowClip, m.Ink, ink);
                        Label(m.Who, 13, true, A(m.Ink, ink),
                            new RectangleF(xText, y + 5 * s, wBubble - 22 * s, 19 * s), m.Mine ? 1 : 0);
                    }

                    _paper.Text(m.Text, 16 * s, false, A(Theme.Text, ink),
                        new RectangleF(xText, bodyY, textRoom, m.Height + 2 * s),
                        m.Mine ? 1 : 0, wrap: true);
                    Label(m.Time, 11, false, A(Theme.Muted, ink),
                        new RectangleF(xBubble + wBubble - 49 * s, bodyY + 4 * s, 39 * s, 17 * s), 1);
                }
                finally { _paper.Unclip(); }
            }
        }

        float Dots(float bottom, RectangleF clip)
        {
            float s = _s;
            int shown = Math.Min(_writers.Count, Math.Max(1, (int)((bottom - clip.Top) / (93 * s))));
            for (int i = _writers.Count - 1; i >= _writers.Count - shown; i--)
            {
                var w = _writers[i];
                float y = bottom - 40 * s;
                float a = Math.Min(ChatLook.Enter(_now - w.Born),
                    Math.Clamp((w.Until - _now) / (float)ChatLook.Exit, 0, 1));
                var ink = NameColor(w.Who);
                Face(w.Who, 11 * s, y + 3 * s, clip, ink, a * ForegroundAlpha);
                float width = Math.Min(203 * s, W - 70 * s);
                Card(new RectangleF(53 * s, y, width, 40 * s), Background * a);
                Label(w.Who, 13, true, A(ink, a * ForegroundAlpha),
                    new RectangleF(65 * s, y + 10 * s, width - 67 * s, 21 * s));
                for (int j = 0; j < 3; j++)
                {
                    float wave = ChatLook.Dot(_now - w.Born, j);
                    float x = 53 * s + width - (42 - j * 11) * s;
                    _paper.Fill(new RectangleF(x, y + (18 - 5 * wave) * s, 6 * s, 6 * s),
                        A(ink, a * ForegroundAlpha * (.55f + .45f * wave)), 3 * s);
                }
                bottom = y - 5 * s;
            }
            return bottom;
        }

        float Composer(float bottom)
        {
            float s = _s, x = 10 * s, w = W - 20 * s;
            bool offers = _typing.Offer.Count != 0;
            float y = bottom - 60 * s;
            var box = new RectangleF(x, y, w, 60 * s);
            Card(box, Background, true);
            Face(_to, x + 10 * s, y + 13 * s, box, Theme.Accent, ForegroundAlpha);
            float start = x + 53 * s, room = w - 65 * s;
            Label(_recipient, 13, true, A(Theme.Accent, ForegroundAlpha),
                new RectangleF(start, y + 6 * s, room, 20 * s));

            string entry = _typing.Text;
            if (_entry != entry || _entryRoom != room || _entryScale != s)
            {
                _entry = entry;
                _entryRoom = room;
                _entryScale = s;
                _shown = Scroll(entry, room);
            }
            Label(_shown, 17, false, A(Theme.Text, ForegroundAlpha),
                new RectangleF(start, y + 25 * s, room, 29 * s));

            y -= 24 * s;
            bool narrow = W < 385 * s;
            string help = offers
                ? narrow ? "← → choose   Tab take   Ctrl+1–9" : "← → choose    Tab take    Ctrl+1–9 pick an emoji"
                : narrow ? (_moreFriends ? "Tab friend   Enter send   Esc close" : ":word emoji   Enter send   Esc close")
                : ":word emojis    Enter send    Esc close" + (_moreFriends ? "    Tab next friend" : "");
            _paper.Fill(new RectangleF(x, y, w, 22 * s),
                A(Color.FromArgb(16, 18, 26), Background * .91f), 6 * s);
            Label(help, narrow ? 11 : 12, false, A(Theme.Text, ForegroundAlpha * .91f),
                new RectangleF(x + 4 * s, y + 3 * s, w - 8 * s, 19 * s), 2);

            if (offers)
            {
                y -= 42 * s;
                Card(new RectangleF(x, y, w, 40 * s), Background);
                float cell = w / Editor.Offers;
                for (int i = 0; i < _typing.Offer.Count; i++)
                {
                    if (i == _typing.Marked)
                        _paper.Fill(new RectangleF(x + i * cell + 2 * s, y + 3 * s, cell - 4 * s, 34 * s),
                            A(Theme.Accent, .34f * ForegroundAlpha), 6 * s);
                    Label(_typing.Offer[i], Math.Min(23, cell / s - 5), false, A(Theme.Text, ForegroundAlpha),
                        new RectangleF(x + i * cell, y + 5 * s, cell, 32 * s), 2);
                }
            }
            return y - 6 * s;
        }

        string Scroll(string entry, float room)
        {
            string all = entry + "|";
            bool Fits(string text) => _paper.Text(text, 17 * _s, false, Theme.Text,
                new RectangleF(0, 0, 100000, 40 * _s), draw: false).Width <= room - _s;
            if (Fits(all)) return all;
            int[] starts = StringInfo.ParseCombiningCharacters(entry);
            int low = 0, high = starts.Length;
            while (low < high)
            {
                int mid = (low + high) / 2;
                if (Fits(all[starts[mid]..])) high = mid;
                else low = mid + 1;
            }
            return low == starts.Length ? "|" : all[starts[low]..];
        }

        void ArrangeBar()
        {
            float s = _s, edge = Math.Max(1, s);
            var frame = A(Theme.Accent, .94f);
            _paper.Fill(new RectangleF(0, 0, W, edge), frame);
            _paper.Fill(new RectangleF(0, H - edge, W, edge), frame);
            _paper.Fill(new RectangleF(0, 0, edge, H), frame);
            _paper.Fill(new RectangleF(W - edge, 0, edge, H), frame);
            for (int i = 0; i < 4; i++)
            {
                float x = (i & 1) == 0 ? 2 * s : W - 15 * s;
                float y = (i & 2) == 0 ? 2 * s : H - 5 * s;
                _paper.Fill(new RectangleF(x, y, 13 * s, 3 * s), frame, s);
                x = (i & 1) == 0 ? 2 * s : W - 5 * s;
                y = (i & 2) == 0 ? 2 * s : H - 15 * s;
                _paper.Fill(new RectangleF(x, y, 3 * s, 13 * s), frame, s);
            }
            for (int i = 0; i < 2; i++)
            {
                _paper.Fill(new RectangleF(W / 2 - 11 * s, i == 0 ? 2 * s : H - 5 * s, 22 * s, 3 * s), frame, s);
                _paper.Fill(new RectangleF(i == 0 ? 2 * s : W - 5 * s, H / 2 - 11 * s, 3 * s, 22 * s), frame, s);
            }

            for (int id = StayButton; id <= DoneButton; id++)
            {
                var box = ButtonBox(id);
                bool selected = id == StayButton && _look.Mode == "stay" ||
                    id == FadeButton && _look.Mode == "fade";
                Color fill = id == DoneButton ? Theme.Accent :
                    selected ? Theme.Mix(Color.FromArgb(32, 36, 46), Theme.Accent, .48f) :
                    Color.FromArgb(47, 51, 64);
                _paper.Fill(box, A(fill, .95f), 6 * s);
                string caption = id switch
                {
                    StayButton => "STAY",
                    FadeButton => "FADE",
                    ResetButton => "RESET",
                    _ => "DONE"
                };
                Color ink = id == DoneButton && fill.GetBrightness() > .58f ? Color.Black : Color.White;
                Label(caption, 11, true, ink,
                    new RectangleF(box.X, box.Y + 4 * s, box.Width, 19 * s), 2);
            }

            var track = Track;
            float knob = track.X + track.Width * (Background - .15f) / .85f;
            Label("Opacity", 12, false, Theme.Text, new RectangleF(15 * s, 42 * s, 64 * s, 20 * s));
            _paper.Fill(new RectangleF(track.X, track.Y + 6 * s, track.Width, 4 * s),
                A(Color.White, .23f), 2 * s);
            if (knob > track.X)
                _paper.Fill(new RectangleF(track.X, track.Y + 6 * s, knob - track.X, 4 * s),
                    Theme.Accent, 2 * s);
            _paper.Fill(new RectangleF(knob - 6 * s, track.Y + 2 * s, 12 * s, 12 * s),
                Color.White, 6 * s);
            Label(Math.Round(100 * Background).ToString(CultureInfo.InvariantCulture) + "%",
                12, true, Theme.Text, new RectangleF(W - 55 * s, 42 * s, 41 * s, 20 * s), 1);
            string help = W < 400 * s
                ? "Drag to move • Edges resize • Esc done"
                : "Drag to move    Edges resize    Wheel changes opacity    Esc done";
            Label(help, W < 400 * s ? 11 : 12, false, Theme.Text,
                new RectangleF(10 * s, H - 25 * s, W - 20 * s, 19 * s), 2);
        }

        bool _previewTyping;

        /// <summary>Render an isolated example without a game or keyboard hook.</summary>
        internal void Snap(string file, string state)
        {
            if (state is not ("lines" or "typing" or "arrange" or "stay-empty" or "dots"))
                throw new ArgumentOutOfRangeException(nameof(state));

            using var sample = new GameChat(
                () => new List<string> { "Alex", "Bo" }, (_, _) => { },
                name => _face(name), ChatLook.Format(ChatLook.Default), _ => { }, true);
            sample._now = 12000;
            sample._canvas = new Size(520, 330);
            sample.Size = sample._canvas;
            sample._area = new Rectangle(0, 0, 1920, 1080);
            sample._arranging = state == "arrange";
            if (state == "stay-empty")
                sample._look = sample._look with { Mode = "stay" };
            else
            {
                sample._lines.Add(new Message("Alex", "One more round? 🎮", false, 6500, "20:41"));
                sample._lines.Add(new Message("Alex", "That last finish was so close!", false, 7400, "20:41"));
                sample._lines.Add(new Message("Bo", "I'm ready! 🔥", true, 8500, "20:42"));
                if (state == "lines")
                    sample._lines.Add(new Message("", "Alex joined the room.", false, 9300, "20:42"));
            }
            if (state == "typing")
            {
                sample._previewTyping = true;
                sample.Recipient("Alex", 2);
                sample._typing.Add("Good game! :smile");
            }
            if (state == "dots") sample._writers.Add(new Writer("Alex", 11380));
            sample.Copy = file;
            try { sample.Draw(sample._canvas, sample._paint); }
            finally { sample.Copy = ""; }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposed)
            {
                _disposed = true;
                Watch(false);
                _clock.Stop();
                _clock.Dispose();
                _keys.Dispose();
                _letter?.Dispose();
                _paper.Dispose();
            }
            base.Dispose(disposing);
        }

        delegate void WinEvent(nint hook, uint kind, nint window, int obj, int child, uint thread, uint time);

        [DllImport("user32.dll")]
        static extern nint SetWinEventHook(uint min, uint max, nint module, WinEvent callback,
            uint process, uint thread, uint flags);

        [DllImport("user32.dll")]
        static extern bool UnhookWinEvent(nint hook);

        [DllImport("user32.dll", ExactSpelling = true)]
        static extern int GetWindowLongW(nint window, int index);

        [DllImport("user32.dll", ExactSpelling = true)]
        static extern int SetWindowLongW(nint window, int index, int value);

        [DllImport("user32.dll")]
        static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    }
}
