// SPDX-License-Identifier: GPL-3.0-or-later
// Profile pictures. Without a choice of one's own it is the fighter played most, counted from the game's log; the icon comes
// from the launcher's own icon pack on each PC, so only the fighter's name is sent. A picture of one's own is 64 x 64 bare
// pixels (5-6-5 bits), checked by its hash: no picture file of somebody else's is ever opened here.
//   pic   "mario", "#<hash>" or "-": what this PC's picture is. Answered "ok", or "want" when the pixels are needed
//   bit   "<hash>.<part>.<base64>": one part of them, answered "ok"
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore
{
    public static class Pictures
    {
        public const int Side = 64, Bytes = Side * Side * 2, Part = 552;
        public const int Parts = (Bytes + Part - 1) / Part;

        // the fighters the launcher's icon pack has (OpenSmash.Core/Fighters.cs), and the game's other names for some of them
        static readonly HashSet<string> Icons = new((
            "bayonetta brave buddy captain chrom cloud daisy dedede demon diddy dolly donkey duckhunt edge eflame elight falco fox gamewatch ganon gaogaen gekkouga " +
            "ice_climber ike inkling jack kamui ken kirby koopa koopajr krool link littlemac lucario lucas lucina luigi mario mariod marth master metaknight mewtwo " +
            "miifighter miigunner miiswordsman murabito ness packun pacman palutena peach pfushigisou pichu pickel pikachu pikmin pit pitb plizardon ptrainer purin pzenigame reflet " +
            "richter ridley robot rockman rosetta roy ryu samus samusd sheik shizue shulk simon snake sonic szerosuit tantan toonlink trail wario wiifit wolf yoshi younglink zelda").Split(' '));
        static readonly Dictionary<string, string> Other = new()
        {
            ["popo"] = "ice_climber", ["nana"] = "ice_climber", ["ptrainer_low"] = "ptrainer", ["element"] = "eflame",
            ["eflame_first"] = "eflame", ["eflame_only"] = "eflame", ["elight_first"] = "elight", ["elight_only"] = "elight",
        };
        static readonly Dictionary<ulong, string> ByHash = Icons.Concat(Other.Keys).ToDictionary(k => Hash40("ui_chara_" + k), k => Other.GetValueOrDefault(k, k));

        public static bool IsFighter(string key) => Icons.Contains(key);
        public static bool IsOwn(string picture) => Regex.IsMatch(picture, "^#[0-9A-F]{32}\\z");
        public static bool Valid(string picture) => IsFighter(picture) || IsOwn(picture);

        // (the game's own hash of a name: CRC-32 of the text, its length above)
        static ulong Hash40(string s)
        {
            uint c = 0xffffffff;
            foreach (char ch in s) { c ^= ch; for (int k = 0; k < 8; k++) c = c >> 1 ^ (0xedb88320u & (0u - (c & 1))); }
            return (ulong)s.Length << 32 | (c ^ 0xffffffff);
        }

        /// <summary>the fighters this PC's player took in a game's log, one for each match</summary>
        public static List<string> Played(IEnumerable<string> lines)
        {
            var played = new List<string>();
            foreach (string line in lines)
            {
                if (!line.StartsWith("[rb] handshake: this game's player ", StringComparison.Ordinal)) continue;
                var m = Regex.Match(line, "^\\[rb\\] handshake: this game's player \\d+(?: \\(panel \\d+\\): |: the choice it made on another panel \\()ui_chara ([0-9a-f]{16})");
                if (m.Success && ByHash.TryGetValue(Convert.ToUInt64(m.Groups[1].Value, 16) & 0xff_ffff_ffff, out var key)) played.Add(key);
            }
            return played;
        }

        public static string Folder(string data) => Path.Combine(data, "pictures");
        static string FileOf(string data, string picture) => Path.Combine(Folder(data), picture[1..] + ".565");
        public static string NameOf(byte[] pixels) => "#" + Convert.ToHexString(SHA256.HashData(pixels).AsSpan(0, 16));

        public static byte[]? Read(string data, string picture)
        {
            if (!IsOwn(picture)) return null;
            try
            {
                var file = new FileInfo(FileOf(data, picture));
                if (!file.Exists || file.Length != Bytes) return null;
                var pixels = File.ReadAllBytes(file.FullName);
                return pixels.Length == Bytes && NameOf(pixels) == picture ? pixels : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }

        /// <summary>its name, "" when it could not be kept</summary>
        public static string Keep(string data, byte[] pixels)
        {
            if (pixels.Length != Bytes) return "";
            string name = NameOf(pixels);
            if (Read(data, name) != null) return name;
            try
            {
                Directory.CreateDirectory(Folder(data));
                File.WriteAllBytes(FileOf(data, name) + ".new", pixels);
                File.Move(FileOf(data, name) + ".new", FileOf(data, name), true);
                return name;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
        }

        /// <summary>pictures nobody in the list has any more</summary>
        public static void Tidy(string data, IEnumerable<string> used)
        {
            var keep = used.Where(IsOwn).Select(p => p[1..] + ".565").ToHashSet(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!Directory.Exists(Folder(data))) return;
                foreach (string file in Directory.GetFiles(Folder(data), "*.565*")) if (Regex.IsMatch(Path.GetFileName(file), "^[0-9A-F]{32}\\.565(\\.new)?\\z") && !keep.Contains(Path.GetFileName(file))) File.Delete(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    public sealed partial class Friends
    {
        /// <summary>counts a closed game's matches, each log once: a log keeps its time when it becomes play.prev.log</summary>
        public void CountFighters(string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                long when = File.GetLastWriteTimeUtc(path).Ticks / TimeSpan.TicksPerSecond;
                if (Counted.Any(c => Math.Abs(c - when) <= 2)) return;
                var lines = new List<string>();
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var text = new StreamReader(file)) while (text.ReadLine() is { } line) lines.Add(line);
                foreach (string key in Pictures.Played(lines)) { Fighters[key] = Fighters.GetValueOrDefault(key) + 1; LastFighter = key; }
                Counted.Add(when);
                if (Counted.Count > 20) Counted.RemoveAt(0);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        /// <summary>the fighter played most (of two alike: the last one played), "" before the first match</summary>
        public string Fighter() => Fighters.Where(f => f.Value > 0 && Pictures.IsFighter(f.Key)).OrderByDescending(f => f.Value).ThenByDescending(f => f.Key == LastFighter).ThenBy(f => f.Key, StringComparer.Ordinal).FirstOrDefault().Key ?? "";
    }

    public sealed partial class Engine
    {
        sealed class Coming { public string Picture = ""; public byte[] Pixels = new byte[Pictures.Bytes]; public readonly HashSet<int> Have = new(); }
        readonly Dictionary<string, string> _worn = new();        // by friend's code: the picture they were told of
        readonly Dictionary<string, DateTime> _showing = new();    // ... and when they were last told, or are being told
        readonly HashSet<string> _sending = new();
        readonly Dictionary<Friend, Coming> _coming = new();

        /// <summary>this player's picture: their own, else the fighter they play most, else ""</summary>
        string MyPicture() => Data.Picture.Length > 0 && Pictures.Read(_dir, Data.Picture) != null ? Data.Picture : Data.Fighter();

        /// <summary>once for each friend who is there, and again when it is another one. Nothing goes to someone in a match.</summary>
        async void ShowPicture(Friend f, IPEndPoint to)
        {
            if (_presence is not { } line || !line.Online(to.Address) || line.StateOf(to.Address) != "idle") return;
            string mine = MyPicture(), code = f.Code;
            if (mine.Length == 0) mine = "-";
            // (said again now and then: a friend who was away from the list and is back has forgotten it)
            if (_showing.TryGetValue(code, out var last) && DateTime.UtcNow - last < TimeSpan.FromMinutes(_worn.GetValueOrDefault(code) == mine ? 30 : 1) || !_sending.Add(code)) return;
            _showing[code] = DateTime.UtcNow;
            bool Still() => !Playing() && MayTell(line, f, code);
            try
            {
                string got = await line.TellAsync(to, "pic", mine, Still, 3);
            if (got == "want" && Pictures.Read(_dir, mine) is { } pixels)
                for (int i = 0; i < Pictures.Parts; i++)
                {
                    if (!Still()) return;
                    int at = i * Pictures.Part;
                    got = await line.TellAsync(to, "bit", mine[1..] + "." + i + "." + Convert.ToBase64String(pixels, at, Math.Min(Pictures.Part, pixels.Length - at)), Still);
                    if (got != "ok") return;   // (tried anew a minute later)
                }
            if (got == "ok" && Still()) _worn[code] = mine;
            }
            finally { _sending.Remove(code); }
        }

        void Shown(Presence.Word w)
        {
            if (_presence is not { } line || Playing()) return;   // (no answer: it is said again after the match)
            var at = Data.List.Where(f => AddressOf(f.Code, _port)?.Address.Equals(w.From.Address) == true && f.By.Length == 0).ToList();
            if (at.Count != 1) return;   // (two friends in one home cannot be told apart)
            var friend = at[0];
            if (w.Kind == "pic")
            {
                if (w.Text != "-" && !Pictures.Valid(w.Text)) return;
                if (Pictures.IsOwn(w.Text) && Pictures.Read(_dir, w.Text) == null)
                {
                    if (!_coming.TryGetValue(friend, out var c) || c.Picture != w.Text) _coming[friend] = new Coming { Picture = w.Text };
                    line.Answer(w, "want");
                    return;
                }
                line.Answer(w, "ok");
                Wear(friend, w.Text == "-" ? "" : w.Text);
                return;
            }
            var m = Regex.Match(w.Text, "^([0-9A-F]{32})\\.([0-9]{1,2})\\.([A-Za-z0-9+/=]+)\\z");
            if (!m.Success) return;
            string picture = "#" + m.Groups[1].Value;
            if (friend.Picture == picture) { line.Answer(w, "ok"); return; }   // (the last part again: its answer was lost)
            if (!_coming.TryGetValue(friend, out var coming) || coming.Picture != picture) return;   // (only what was asked for)
            int part = int.Parse(m.Groups[2].Value), from = part * Pictures.Part;
            byte[] bytes;
            try { bytes = Convert.FromBase64String(m.Groups[3].Value); } catch (FormatException) { return; }
            if (part >= Pictures.Parts || bytes.Length != Math.Min(Pictures.Part, Pictures.Bytes - from)) return;
            bytes.CopyTo(coming.Pixels, from);
            coming.Have.Add(part);
            if (coming.Have.Count == Pictures.Parts)
            {
                _coming.Remove(friend);
                if (Pictures.NameOf(coming.Pixels) != picture || Pictures.Keep(_dir, coming.Pixels).Length == 0) { line.Answer(w, "no"); return; }
                Wear(friend, picture);
            }
            line.Answer(w, "ok");
        }

        void Wear(Friend friend, string picture)
        {
            _coming.Remove(friend);
            if (friend.Picture == picture) return;
            friend.Picture = picture;
            Save();
            TidyPictures();
            Changed();
        }

        void TidyPictures() => Pictures.Tidy(_dir, Data.List.Select(f => f.Picture).Append(Data.Picture));

        /// <summary>a picture of one's own (its pixels), or "" for the fighter played most</summary>
        void ChoosePicture(string pixels)
        {
            string name = "";
            if (pixels.Length > 0)
            {
                byte[] bytes;
                try { bytes = Convert.FromBase64String(pixels); } catch (FormatException) { return; }
                if (bytes.Length != Pictures.Bytes) return;
                name = Pictures.Keep(_dir, bytes);
                if (name.Length == 0) { Message = "The picture could not be saved."; return; }
            }
            Data.Picture = name;
            Save();
            TidyPictures();
            _showing.Clear();
            Message = name.Length > 0 ? "Your friends see your new picture when they are online." : Data.Fighter().Length > 0 ? "Your picture is the fighter you play most." : "Your picture will be the fighter you play most, from your next match on.";
            Tick();
        }
    }
}
