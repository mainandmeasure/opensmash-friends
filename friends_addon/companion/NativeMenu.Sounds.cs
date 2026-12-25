// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System.Runtime.InteropServices;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    sealed partial class NativeMenu
    {
        static readonly string[] Sounds = { "Pop", "Boing", "Thunder", "Slide", "Bubbles", "Whoosh", "Buzz", "Sparkle" };

        void SoundTiles(List<Tile> tiles, Engine engine)
        {
            var room = Room;
            Tile Add(string key, string name, string button, Action doIt)
            {
                var t = new Tile { Key = key, Name = name, Button = button, Do = () => { if (Room == room) doIt(); } };
                tiles.Add(t);
                return t;
            }
            if (Page == "song")
            {
                _sub = "Copy a WAV file, then choose it here";
                Add("use", "Use Copied WAV", "Choose", () => Song(engine, false)).Line = "First 10 seconds after a win";
                if (engine.Data.VictorySet) Add("remove", "Remove Song", "", () => Song(engine, true));
                return;
            }
            bool muted = engine.Data.BoardMuted;
            _sub = muted ? "Muted" : engine.Group == null ? "Voice chat is off" : "One sound every 3 seconds";
            Add("quiet", "Mute sounds", muted ? "On" : "Off", () => engine.MuteBoard(!muted));
            for (int i = 0; i < Sounds.Length; i++)
            {
                int sound = i;
                var tile = Add("play" + i, Sounds[i], "", () =>
                {
                    _said = engine.PlayBoard(sound) ? Sounds[sound] : engine.Data.BoardMuted ? "Sounds are muted" :
                        engine.Group == null ? "Voice chat is off" : engine.Group.Muted ? "You are muted" : "Try again in a moment";
                });
                tile.Look = TileLook.Pill;
                tile.Row = i / 2;
            }
            Add("song", "Victory Song", engine.Data.VictorySet ? "On" : "Choose", () => Go("song"));
        }

        async void Song(Engine engine, bool remove)
        {
            string? path = "";
            if (!remove)
            {
                try
                {
                    var files = Clipboard.GetFileDropList();
                    path = files.Count == 1 ? files[0] : null;
                }
                catch (ExternalException) { path = null; }
                if (string.IsNullOrEmpty(path)) { _said = "Copy one WAV file first"; return; }
            }
            string result = await engine.ChooseVictory(path);
            if (Open && Page == "song") { _said = result; Show(); }
        }
    }
}
