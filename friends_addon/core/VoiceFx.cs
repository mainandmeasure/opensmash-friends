// SPDX-License-Identifier: GPL-3.0-or-later
// What a fight does to a friend's voice: higher and higher towards the blast zone, and a few short jokes. Every PC does it by
// itself to the voices it plays; what is sent is always the plain voice.
#nullable enable
using System;

namespace OpenSmash.FriendsCore
{
    public sealed class VoiceFx
    {
        public const int Off = 0, Some = 1, All = 2;
        public const double Highest = 7;   // semitones, at the border
        const double Rate = VoiceCodec.Rate;

        /// <summary>what the voice has right now, for tests and the window</summary>
        public enum Joke { None, Broadcast, Arcade, Megaphone, Panic, Helicopter, Walkie }
        public Joke Now { get; private set; }
        public double Semitones { get; private set; }

        Near.Scene _seen = Near.Scene.None;
        long _at, _panicOver;
        long _back = -100000, _won = -100000, _panic = -100000, _look;
        bool _gone, _fought, _named;
        float _x, _y;
        int _way, _turns;
        long _firstTurn;
        double _speed, _want, _deep;
        bool _last;

        /// <summary>before every 20 ms, whether they say something or not. slot: their fighter, -1 not known</summary>
        public void Look(Near.Scene scene, int slot, int level, long now)
        {
            double dt = Math.Clamp((now - _look) / 1000.0, 0, .1);
            _look = now;
            if (level == Off) { _want = Semitones = 0; Now = Joke.None; _gone = false; _speed = 0; _seen = scene; _at = now; return; }
            bool here = scene.Has(slot);
            _want = here ? Highest * scene.Rise(slot) : 0;
            Semitones += (_want - Semitones) * (1 - Math.Exp(-dt / (_want > Semitones ? .08 : .18)));
            if (Math.Abs(_want - Semitones) < .02) Semitones = _want;

            if (here)
            {
                bool gone = scene.Muted(slot);
                if (_gone && !gone) { _back = now; _speed = 0; }   // (back on the platform after a lost stock)
                _gone = gone;
                if (!ReferenceEquals(scene, _seen) && (now - _at >= 30 || gone || !_named))   // (positions closer together say little about speed)
                {
                    float x = scene.XY.Length == 16 ? scene.XY[2 * slot] : 0, y = scene.XY.Length == 16 ? scene.XY[2 * slot + 1] : 0;
                    float wide = scene.Zone is { Length: 4 } z && z[1] - z[0] > 100 ? z[1] - z[0] : 0;
                    double t = (now - _at) / 1000.0;
                    if (_named && !gone && wide > 0 && t is > .02 and < .3 && (scene.Positioned & (1 << slot)) != 0)
                    {
                        double vx = (x - _x) / wide / t, v = Math.Sqrt((x - _x) * (x - _x) + (y - _y) * (y - _y)) / wide / t;
                        _speed += (Math.Min(v, 3) - _speed) * .4;
                        int way = vx > .15 ? 1 : vx < -.15 ? -1 : 0;
                        if (way != 0 && way != _way)
                        {
                            if (_way != 0) { if (now - _firstTurn > 1000) { _turns = 0; _firstTurn = now; } if (++_turns >= 3 && now > _panicOver) { _panic = now; _panicOver = now + 4350; _turns = 0; } }
                            _way = way;
                        }
                    }
                    else if (gone) _speed = 0;
                    (_x, _y, _at) = (x, y, now);
                }
                _named = !gone;
                int left = 0, alive = 0;
                for (int i = 0; i < 8; i++) if (scene.StocksOf(i) is >= 0 and var n) { left++; if (n > 0) alive++; }
                if (left >= 2 && alive >= 2) _fought = true;
                if (_fought && left >= 2 && alive == 1 && scene.StocksOf(slot) > 0) { _won = now; _fought = false; }
                else if (alive < 2) _fought = false;
                _last = scene.StocksOf(slot) == 1 && alive >= 3;
            }
            else { _named = _last = _gone = _fought = false; _speed = 0; _way = 0; }
            _seen = scene;
            _deep = Math.Clamp((_speed - .5) / .5, 0, 1);
            Now = now - _won < 3000 ? Joke.Megaphone : now - _back < 600 ? Joke.Broadcast : now - _back < 2000 ? Joke.Arcade
                : level == All && now - _panic < 350 ? Joke.Panic : _deep > 0 ? Joke.Helicopter : level == All && _last ? Joke.Walkie : Joke.None;
        }

        // ---- the sound

        const int Line = 1024, Window = 400;   // (25 ms: two taps, half a window apart, one fades in while the other fades out)
        readonly float[] _line = new float[Line], _echo = new float[1040];
        int _in, _echoAt, _hold;
        double _tap, _wet, _turn, _held;
        Filter _high, _low;
        Joke _was;

        struct Filter
        {
            double _b0, _b1, _b2, _a1, _a2, _z1, _z2;
            public void Set(double hz, bool high)
            {
                double w = 2 * Math.PI * Math.Clamp(hz, 20, Rate * .45) / Rate, c = Math.Cos(w), a = Math.Sin(w) / 1.4142, a0 = 1 + a;
                double b = high ? 1 + c : 1 - c;
                (_b0, _b1, _b2, _a1, _a2) = (b / 2 / a0, (high ? -b : b) / a0, b / 2 / a0, -2 * c / a0, (1 - a) / a0);
            }
            public double Do(double x) { double y = _b0 * x + _z1; _z1 = _b1 * x - _a1 * y + _z2; _z2 = _b2 * x - _a2 * y; return y; }
            public void Clear() => _z1 = _z2 = 0;
        }

        public void Apply(short[] pcm)
        {
            var joke = Now;
            double semis = Semitones;
            if (joke == Joke.None && _was == Joke.None && semis < .05 && _wet < .001)
            {   // (nothing on: the voice stays as it is; only the line is kept full, for a start without a gap)
                foreach (short v in pcm) { _line[_in] = v; _in = _in + 1 & Line - 1; }
                return;
            }
            double step = Math.Pow(2, semis / 12) - 1, wet = semis > .05 ? 1 : 0;
            if (joke != _was) { _high.Clear(); _low.Clear(); Array.Clear(_echo); _turn = 0; _hold = 0; }
            _was = joke;
            long back = _look - _back;
            if (joke == Joke.Broadcast) { double t = Math.Clamp(back / 600.0, 0, 1); _high.Set(900 * Math.Pow(100 / 900.0, t), true); _low.Set(1500 * Math.Pow(7000 / 1500.0, t), false); }
            else if (joke == Joke.Megaphone) { _high.Set(500, true); _low.Set(4000, false); }
            else if (joke == Joke.Walkie) { _high.Set(400, true); _low.Set(3000, false); }
            for (int i = 0; i < pcm.Length; i++)
            {
                _line[_in] = pcm[i];
                _wet += Math.Sign(wet - _wet) * Math.Min(Math.Abs(wet - _wet), 1.0 / 240);
                double s = pcm[i];
                if (_wet > 0)
                {
                    _tap -= step;
                    if (_tap < 0) _tap += Window;
                    double other = _tap + Window / 2.0; if (other >= Window) other -= Window;
                    double g = .5 - .5 * Math.Cos(2 * Math.PI * _tap / Window);
                    s = s * (1 - _wet) + _wet * (g * Tap(_tap) + (1 - g) * Tap(other));
                }
                _in = _in + 1 & Line - 1;
                switch (joke)
                {
                    case Joke.Broadcast: s = _low.Do(_high.Do(s)); break;
                    case Joke.Arcade:
                        if (_hold-- <= 0) { _held = Math.Round(s / 512) * 512; _hold = 3; }
                        s = s * .6 + _held * .4;
                        break;
                    case Joke.Megaphone:
                        double m = 9000 * Math.Tanh(_low.Do(_high.Do(s)) * 2 / 9000);
                        double late = _echo[_echoAt]; _echo[_echoAt] = (float)m; _echoAt = (_echoAt + 1) % _echo.Length;   // (65 ms)
                        s = m + late * .3;
                        break;
                    case Joke.Panic: _turn += 2 * Math.PI * 65 / Rate; s = s * .6 + s * Math.Sin(_turn) * .6; break;
                    case Joke.Helicopter: _turn += 2 * Math.PI * (14 + 8 * _deep) / Rate; s *= 1 - .55 * _deep * (.5 + .5 * Math.Sin(_turn)); break;
                    case Joke.Walkie: s = s * .3 + .7 * 7000 * Math.Tanh(_low.Do(_high.Do(s)) * 2 / 7000); break;
                }
                pcm[i] = (short)Math.Clamp(s, short.MinValue, short.MaxValue);
            }
        }

        double Tap(double late)
        {
            double at = _in - late;
            int i = (int)Math.Floor(at);
            double f = at - i;
            return _line[i & Line - 1] * (1 - f) + _line[i + 1 & Line - 1] * f;
        }
    }
}
