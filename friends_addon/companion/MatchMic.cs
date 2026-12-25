// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System.Drawing;
using System.Drawing.Drawing2D;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher;

// All choices go through the same Friends controls as the quick menu.
sealed class MatchMic(IGameMenuHost host, Func<Voice?> live, Func<Near.Scene> scene, Action reopen)
{
    internal const int First = 10;
    const int Controls = First, Devices = First + 1, On = First + 2, Off = First + 3;
    const uint Red = 0xff2424da;
    const int Width = 320, Step = 42, Visible = 4;
    readonly string?[] _pictures = new string?[4];
    List<SoundDevice> _devices = new();
    Task<List<SoundDevice>>? _scan;
    long _next, _notice;
    int _first;
    string _absent = "";
    bool _open;
    Voice? _retried;
    Near.Scene _last = Near.Scene.None;
    long _lookAgain;
    bool _waiting;

    public void Close() => _open = false;

    public void Reset()
    {
        Array.Clear(_pictures);
        _open = false;
        _next = _notice = 0;
        _devices.Clear();
        _first = 0;
        _absent = "";
        _retried = null;
        _last = Near.Scene.None;
        _lookAgain = 0;
        _waiting = false;
    }

    void Refresh(long now, Voice? voice)
    {
        string chosen = host.Devices.Microphone;
        if (_scan is { IsCompleted: true } scan)
        {
            _scan = null;
            if (scan.IsCompletedSuccessfully && (_open || voice != null))
            {
                if (!_devices.SequenceEqual(scan.Result)) _pictures[Devices - First] = null;
                _devices = scan.Result;
                if (_devices.Count <= 64 && MenuInput.Missing(chosen, _devices.Select(d => d.Id), ref _absent))
                {
                    _waiting = _devices.Count == 0;
                    host.Choose("", host.Devices.Speakers);
                    _notice = now + 4000;
                    _first = 0;
                }
                else if (chosen == "" && voice is { HasMicrophone: false } && (voice.MicrophoneLost || _waiting) && _retried != voice && _devices.Count > 0)
                {
                    _retried = voice;
                    _waiting = false;
                    reopen();
                    _notice = now + 4000;
                }
            }
            else _ = scan.Exception;
        }
        if (_scan != null || now < _next || !_open && (voice == null || chosen == "" && !voice.MicrophoneLost && !_waiting)) return;
        _next = now + 1200;
        // Never enumerate on the drawing or voice thread. At most one scan in flight.
        _scan = Task.Run(() =>
        {
            var thread = Thread.CurrentThread;
            var before = thread.Priority;
            try { thread.Priority = ThreadPriority.BelowNormal; return SoundDevice.All(true).Take(65).ToList(); }
            finally { thread.Priority = before; }
        });
    }

    public void Show(HudLink link, DropLink mouse, List<HudSprite> to)
    {
        var voice = live();
        long now = Environment.TickCount64;
        if (voice != null || now >= _lookAgain)
        {
            _last = voice?.Scene ?? scene();
            _lookAgain = now + 300;
        }
        var here = _last;
        if (GameHud.Icon(here.Present, here.Local) is not { } icon)
        {
            mouse.Target(0);
            _open = false;
            return;
        }
        float x = Math.Clamp(icon.X, -930, 930), y = icon.Y - 49;
        bool muted = host.Muted != false, off = muted || voice is not { HasMicrophone: true } || here.Muted(here.Local);
        int badge = off ? Off : On;
        void Picture(int slot, string key, Func<Bitmap> draw)
        {
            if (_pictures[slot - First] == key) return;
            using var b = draw();
            link.Picture(slot, b);
            _pictures[slot - First] = key;
        }
        Picture(badge, "mic", () => Badge(off));
        to.Add(HudSprite.Still(badge, x, y, 54, 54));
        if (!off && voice is { Speaking: true })
            for (int i = 0; i < 3; i++)
                to.Add(HudSprite.Still(-1, x + 34 + 7 * i, y, 5, Math.Clamp(MathF.Sqrt(voice.Level), 5, 36) * (i == 1 ? 1 : .65f), Red));

        int target = (int)(x + 960) | ((int)(540 - y) << 16);
        if (!mouse.Front) { mouse.Target(0); Close(); return; }
        int click = mouse.Click(), wheel = mouse.Wheel();
        var p = MenuInput.At(click);
        float left = Math.Clamp(x - Width / 2, -948, 948 - Width), bottom = y + 38;
        int count = Math.Min(Visible, _devices.Count + 1);
        if (!_open)
        {
            if (click != 0 && Math.Abs(p.X - x) <= 28 && Math.Abs(p.Y - y) <= 28)
            {
                _open = true;
                _first = 0;
                _next = 0;
            }
        }
        else if (click != 0)
        {
            float u = p.X - left, v = p.Y - bottom;
            if (u < 0 || u >= Width || v < 0 || v >= 132 + Step * count) _open = false;
            else if (v >= 132)
            {
                int row = _first + count - 1 - (int)((v - 132) / Step);
                if (row >= 0 && row <= _devices.Count)
                    host.Choose(row == 0 ? "" : _devices[row - 1].Id, host.Devices.Speakers);
            }
            else if (v < 48 && host.Muted.HasValue) host.Mic(muted);
            else if (v is >= 75 and <= 128)
            {
                Voice.Tuned = Voice.Tuned with { Microphone = MenuInput.Volume(u - 20) };
                host.Choose(host.Devices.Microphone, host.Devices.Speakers);
            }
        }
        mouse.Target(_open ? -2 : target);
        if (voice == null || voice.HasMicrophone) _waiting = false;
        Refresh(now, voice);
        if (!_open && now >= _notice) return;
        float cx = left + Width / 2;
        if (_open)
        {
            count = Math.Min(Visible, _devices.Count + 1);
            _first = Math.Clamp(_first - wheel, 0, _devices.Count + 1 - count);
            string selected = host.Devices.Microphone;
            string key = _first + "|" + selected;
            Picture(Devices, key, () => ListOf(count, selected));
            to.Add(HudSprite.Still(Devices, cx, bottom + 132 + count * Step / 2, Width, count * Step));
        }
        string text = host.Muted == null ? "Voice off" : muted ? "Unmute" : "Mute";
        string title = now < _notice ? "Mic unplugged. Automatic" : "Volume";
        Picture(Controls, text + title + _open, () => Sheet(_open ? 132 : 48, g =>
        {
            if (_open) Words(g, title, 0, 36);
            Words(g, _open ? text : title, _open ? 84 : 0, 48);
        }));
        to.Add(HudSprite.Still(Controls, cx, bottom + (_open ? 66 : 24), Width, _open ? 132 : 48));
        if (!_open) return;
        void Bar(float height, float fraction)
        {
            to.Add(HudSprite.Still(-1, cx, bottom + height, 284, 14, Red));
            float remaining = 280 * (1 - Math.Clamp(fraction, 0, 1));
            if (remaining > 0) to.Add(HudSprite.Still(-1, cx + 140 - remaining / 2, bottom + height, remaining, 10));
        }
        Bar(89, Voice.Tuned.Microphone / 300f);
        Bar(61, voice is { HasMicrophone: true } ? MathF.Sqrt(Math.Max(0, voice.Level)) / 100 : 0);
    }

    Bitmap ListOf(int count, string selected) => Sheet(count * Step, g =>
    {
        for (int i = 0; i < count; i++)
        {
            int row = _first + i;
            var d = row == 0 ? null : _devices[row - 1];
            if ((d?.Id ?? "") == selected) g.FillEllipse(Ink, 8, i * Step + 15, 12, 12);
            Words(g, d == null ? "Automatic" : SoundDevice.Short(d.Name), i * Step, Step);
        }
        if (_devices.Count + 1 > count)
            g.FillRectangle(Ink, Width - 6, _first * Step * count / (_devices.Count + 1), 4, Math.Max(5, Step * count * count / (_devices.Count + 1)));
    });

    static readonly Color Scarlet = Color.FromArgb(218, 36, 36);
    static Brush Ink => Brushes.Red;
    static Bitmap Sheet(int height, Action<Graphics> draw)
    {
        var b = new Bitmap(Width, height);
        using var g = Graphics.FromImage(b);
        g.Clear(Color.White);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        draw(g);
        return b;
    }
    static void Words(Graphics g, string text, float top, float high)
    {
        using var font = Theme.Body(19, true);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(text, font, Ink, new RectangleF(22, top, Width - 44, high), format);
    }
    static Bitmap Badge(bool off)
    {
        var b = new Bitmap(64, 64);
        using var g = Graphics.FromImage(b);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var red = new SolidBrush(Scarlet);
        g.FillEllipse(Brushes.White, 0, 0, 63, 63);
        g.FillEllipse(red, 3, 3, 57, 57);
        using var pen = new Pen(Color.White, 4) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawArc(pen, 17, 16, 30, 26, 0, 180);
        g.DrawLine(pen, 32, 42, 32, 50);
        g.DrawLine(pen, 24, 50, 40, 50);
        pen.Width = 14;
        g.DrawLine(pen, 32, 18, 32, 29);
        if (off)
        {
            pen.Color = Scarlet;
            pen.Width = 10;
            g.DrawLine(pen, 14, 14, 50, 50);
            pen.Color = Color.White;
            pen.Width = 5;
            g.DrawLine(pen, 14, 14, 50, 50);
        }
        return b;
    }
}
