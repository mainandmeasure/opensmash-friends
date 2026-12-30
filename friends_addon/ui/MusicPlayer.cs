// SPDX-License-Identifier: GPL-3.0-or-later
// Smooth looping background music using built-in Windows MCI (zero external dependencies).
// Rotates across tracks on every launch by default, starts at half volume (50%) after the startup intro,
// fades out smoothly when minimized/unfocused/playing, and supports choosing or muting songs at any time.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    sealed record BgmTrack(string Id, string Title, string FileName);

    sealed class BackgroundMusic : IDisposable
    {
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
        static extern int mciSendStringW(string command, StringBuilder? ret, int retLen, IntPtr callback);

        public static readonly BgmTrack[] Catalog =
        {
            new("dire", "Dire, Dire Docks", "bgm_dire_dire_docks.mp3"),
            new("theme2", "Dream Synth Theme", "bgm_theme_2.mp3"),
            new("theme3", "Celestial Theme", "bgm_theme_3.mp3"),
            new("theme4", "Frutiger Lounge", "bgm_theme_4.mp3"),
        };

        readonly string _alias = "lumina_bgm_" + Environment.ProcessId;
        readonly System.Windows.Forms.Timer _fadeTimer = new() { Interval = 45 };
        readonly System.Windows.Forms.Timer _volCommitTimer = new() { Interval = 40 };
        readonly List<(BgmTrack Track, string Path)> _available = new();
        string _root = "";
        bool _opened, _playing, _disposed, _startedAfterIntro;
        bool _muted;
        bool _windowFocused = true;
        bool _suppressed;
        string _mode;       // "rotate" or a track Id ("dire", "theme2", "theme3", "theme4")
        int _activeIndex;
        bool _preloaded;
        float _userVolume;  // 0..1 (default 0.50 = medium)
        double _currentVol; // 0..1000 in MCI scale
        double _targetVol;
        int _lastMciVol = -1;
        long _lastMciTick;
        bool _volDirty;

        static string MuteFile => Path.Combine(FriendsPlace.Folder, "bgm_muted.txt");
        static string ModeFile => Path.Combine(FriendsPlace.Folder, "bgm_mode.txt");
        static string VolumeFile => Path.Combine(FriendsPlace.Folder, "bgm_volume.txt");
        static string RotateIndexFile => Path.Combine(FriendsPlace.Folder, "bgm_launch_index.txt");

        public bool Muted => _muted;
        public bool Available => _available.Count > 0;
        public bool RotateMode => _mode == "rotate";
        public string Mode => _mode;
        public float Volume => _userVolume;
        public string CurrentTitle => _available.Count > 0 && _activeIndex >= 0 && _activeIndex < _available.Count
            ? _available[_activeIndex].Track.Title
            : "";
        public IReadOnlyList<BgmTrack> Tracks => _available.Select(x => x.Track).ToArray();

        public BackgroundMusic()
        {
            _muted = LoadMuted();
            _mode = LoadMode();
            _userVolume = LoadVolume();
            _fadeTimer.Tick += (_, _) => StepFade();
            _volCommitTimer.Tick += (_, _) =>
            {
                _volCommitTimer.Stop();
                ApplyMciVolumeNow();
            };
        }

        static float LoadVolume()
        {
            try
            {
                if (File.Exists(VolumeFile) && float.TryParse(File.ReadAllText(VolumeFile).Trim(), System.Globalization.CultureInfo.InvariantCulture, out float v))
                    return Math.Clamp(v, 0f, 1f);
            }
            catch { }
            return 0.50f; // Medium volume by default
        }

        static void SaveVolume(float vol)
        {
            try { Directory.CreateDirectory(FriendsPlace.Folder); File.WriteAllText(VolumeFile, vol.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)); }
            catch { }
        }

        public void SetVolume(float vol, bool persist = true)
        {
            _userVolume = Math.Clamp(vol, 0f, 1f);
            if (persist)
            {
                _volDirty = false;
                SaveVolume(_userVolume);
            }
            else
            {
                _volDirty = true;
            }
            if (_userVolume > 0.01f && _muted)
            {
                _muted = false;
                SaveMuted(false);
            }
            if (_opened && _startedAfterIntro && !_muted && _windowFocused && !_suppressed)
            {
                _targetVol = _userVolume * 1000.0;
                _currentVol = _targetVol;
                _fadeTimer.Stop();
                // Rate-limit WinMM MCI setaudio calls to <=25/sec during drag so the UI thread stays silky 60-120 FPS!
                long now = Environment.TickCount64;
                if (persist || now - _lastMciTick >= 40)
                {
                    _volCommitTimer.Stop();
                    ApplyMciVolumeNow();
                }
                else if (!_volCommitTimer.Enabled)
                {
                    _volCommitTimer.Start();
                }
            }
            else UpdateTarget();
        }

        public void FlushVolume()
        {
            if (_disposed) return;
            _volCommitTimer.Stop();
            if (_volDirty)
            {
                _volDirty = false;
                SaveVolume(_userVolume);
            }
            if (_opened && _startedAfterIntro && !_muted && _windowFocused && !_suppressed)
            {
                _targetVol = _userVolume * 1000.0;
                _currentVol = _targetVol;
                ApplyMciVolumeNow();
            }
        }

        void ApplyMciVolumeNow()
        {
            if (_disposed || !_opened || !_startedAfterIntro || _muted || !_windowFocused || _suppressed) return;
            int mciVol = (int)Math.Round(Math.Clamp(_currentVol, 0, 1000.0));
            if (!_playing && Mci($"play {_alias} repeat") == 0) _playing = true;
            if (mciVol != _lastMciVol)
            {
                Mci($"setaudio {_alias} volume to {mciVol}");
                _lastMciVol = mciVol;
            }
            _lastMciTick = Environment.TickCount64;
        }

        /// <summary>Pre-opens the selected track silently during the intro so music starts with 0ms delay when intro finishes.</summary>
        public void Preload(string root)
        {
            if (_disposed || _preloaded) return;
            _preloaded = true;
            DiscoverTracks(root);
            if (_available.Count == 0) return;
            SelectInitialTrack();
            if (Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_QUIET") == "1" ||
                Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_STILL") == "1" || Taps.Quiet) return;
            try
            {
                string mp3Path = _available[_activeIndex].Path;
                Mci($"close {_alias}");
                if (Mci($"open \"{mp3Path}\" type mpegvideo alias {_alias}") == 0)
                {
                    _opened = true;
                    _currentVol = 0;
                    Mci($"setaudio {_alias} volume to 0");
                }
            }
            catch { _opened = false; }
        }

        static bool LoadMuted()
        {
            try { return File.Exists(MuteFile) && File.ReadAllText(MuteFile).Trim() == "1"; }
            catch { return false; }
        }

        static void SaveMuted(bool muted)
        {
            try { Directory.CreateDirectory(FriendsPlace.Folder); File.WriteAllText(MuteFile, muted ? "1" : "0"); }
            catch { }
        }

        static string LoadMode()
        {
            try
            {
                if (File.Exists(ModeFile))
                {
                    string v = File.ReadAllText(ModeFile).Trim().ToLowerInvariant();
                    if (v == "rotate" || Catalog.Any(t => t.Id == v)) return v;
                }
            }
            catch { }
            return "rotate";
        }

        static void SaveMode(string mode)
        {
            try { Directory.CreateDirectory(FriendsPlace.Folder); File.WriteAllText(ModeFile, mode); }
            catch { }
        }

        static int NextRotationIndex(int count)
        {
            if (count <= 1) return 0;
            int prev = -1;
            try
            {
                if (File.Exists(RotateIndexFile) && int.TryParse(File.ReadAllText(RotateIndexFile).Trim(), out int parsed))
                    prev = parsed;
            }
            catch { }
            int next = prev < 0 ? 0 : (prev % count + 1) % count;
            try { Directory.CreateDirectory(FriendsPlace.Folder); File.WriteAllText(RotateIndexFile, next.ToString()); }
            catch { }
            return next;
        }

        void SelectInitialTrack()
        {
            if (_mode == "rotate")
            {
                _activeIndex = NextRotationIndex(_available.Count);
                return;
            }

            _activeIndex = _available.FindIndex(x => x.Track.Id == _mode);
            if (_activeIndex >= 0) return;

            // Keep the saved preference in case the track becomes available again.
            _activeIndex = 0;
            _mode = _available[0].Track.Id;
        }

        void DiscoverTracks(string root)
        {
            _root = root;
            _available.Clear();
            foreach (var track in Catalog)
            {
                string path = FriendsPage.FindMediaAsset(root, track.FileName);
                if (path.Length > 0) _available.Add((track, path));
            }
        }

        public void Start(string root, bool windowFocused, bool suppressed)
        {
            if (_disposed || _startedAfterIntro) return;
            _startedAfterIntro = true;
            _windowFocused = windowFocused;
            _suppressed = suppressed;
            if (!_preloaded)
            {
                DiscoverTracks(root);
                if (_available.Count == 0) return;
                SelectInitialTrack();
            }
            if (_available.Count == 0) return;

            if (Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_QUIET") == "1" ||
                Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_STILL") == "1" ||
                Taps.Quiet) return;

            if (_opened)
            {
                // Already pre-opened during intro — start immediately with 0ms delay!
                if (!_muted && _windowFocused && !_suppressed)
                {
                    _currentVol = Math.Min(120, _userVolume * 350.0);
                    Mci($"setaudio {_alias} volume to {(int)Math.Round(_currentVol)}");
                    if (Mci($"play {_alias} repeat") == 0) _playing = true;
                }
                UpdateTarget();
            }
            else
            {
                OpenAndFadeInActive();
            }
        }

        public void SelectMode(string mode)
        {
            if (_disposed) return;
            if (_available.Count == 0 && _root.Length > 0) DiscoverTracks(_root);
            if (_available.Count == 0) return;

            if (mode == "rotate")
            {
                _mode = "rotate";
                SaveMode(_mode);
                _activeIndex = (_activeIndex + 1) % _available.Count;
                try { Directory.CreateDirectory(FriendsPlace.Folder); File.WriteAllText(RotateIndexFile, _activeIndex.ToString()); } catch { }
            }
            else
            {
                int idx = _available.FindIndex(x => x.Track.Id == mode);
                if (idx < 0) return;
                _mode = mode;
                SaveMode(_mode);
                _activeIndex = idx;
            }

            if (_muted)
            {
                _muted = false;
                SaveMuted(false);
            }
            if (_startedAfterIntro) OpenAndFadeInActive();
        }

        void OpenAndFadeInActive()
        {
            if (_disposed || _available.Count == 0) return;
            string mp3Path = _available[_activeIndex].Path;
            try
            {
                _fadeTimer.Stop();
                if (_opened)
                {
                    Mci($"stop {_alias}");
                    Mci($"close {_alias}");
                    _opened = false;
                    _playing = false;
                }
                if (Mci($"open \"{mp3Path}\" type mpegvideo alias {_alias}") != 0) return;
                _opened = true;
                _currentVol = 0;
                Mci($"setaudio {_alias} volume to 0");
                if (Mci($"play {_alias} repeat") == 0) _playing = true;
                UpdateTarget();
            }
            catch { _opened = false; }
        }

        public void SetFocusState(bool focused)
        {
            if (_windowFocused == focused) return;
            _windowFocused = focused;
            UpdateTarget();
        }

        public void SetSuppressed(bool suppressed)
        {
            if (_suppressed == suppressed) return;
            _suppressed = suppressed;
            UpdateTarget();
        }

        public void ToggleMute()
        {
            _muted = !_muted;
            SaveMuted(_muted);
            UpdateTarget();
        }

        void UpdateTarget()
        {
            if (_disposed || !_opened) return;
            bool shouldPlay = _startedAfterIntro && !_muted && _windowFocused && !_suppressed;
            _targetVol = shouldPlay ? _userVolume * 1000.0 : 0.0;
            if (shouldPlay && !_playing)
            {
                if (Mci($"play {_alias} repeat") == 0) _playing = true;
            }
            if (!_fadeTimer.Enabled && Math.Abs(_currentVol - _targetVol) > 0.5) _fadeTimer.Start();
        }

        void StepFade()
        {
            if (_disposed || !_opened) { _fadeTimer.Stop(); return; }
            double step = _targetVol > _currentVol ? 45.0 : 55.0; // crisp ~0.45s fade-in, responsive ~0.4s fade-out
            if (Math.Abs(_targetVol - _currentVol) <= step)
            {
                _currentVol = _targetVol;
                Mci($"setaudio {_alias} volume to {(int)Math.Round(_currentVol)}");
                if (_currentVol <= 0.1 && _playing)
                {
                    Mci($"pause {_alias}");
                    _playing = false;
                }
                _fadeTimer.Stop();
                return;
            }
            _currentVol += _targetVol > _currentVol ? step : -step;
            if (_currentVol > 0 && !_playing)
            {
                if (Mci($"resume {_alias}") != 0) Mci($"play {_alias} repeat");
                _playing = true;
            }
            Mci($"setaudio {_alias} volume to {(int)Math.Round(Math.Clamp(_currentVol, 0, 1000.0))}");
        }

        static int Mci(string cmd) => mciSendStringW(cmd, null, 0, IntPtr.Zero);

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _fadeTimer.Stop();
            _fadeTimer.Dispose();
            _volCommitTimer.Stop();
            _volCommitTimer.Dispose();
            if (_opened)
            {
                try { Mci($"stop {_alias}"); Mci($"close {_alias}"); } catch { }
                _opened = false;
                _playing = false;
            }
        }
    }
}
