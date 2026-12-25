// SPDX-License-Identifier: GPL-3.0-or-later
// What the big screen of an arena plays from YouTube, the same at everybody there: each PC plays it itself, and only a video's name of
// 11 characters, where it is, and what comes next go from friend to friend. Nothing else can be said, so no other page can be opened.
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace OpenSmash.FriendsCore
{
    public static class TvLinks
    {
        static readonly Regex One = new(@"^[A-Za-z0-9_-]{11}\z", RegexOptions.CultureInvariant);
        public static bool IsId(string id) => One.IsMatch(id);

        /// <summary>the video of a YouTube link, "" for anything else</summary>
        public static string Read(string text)
        {
            text = text.Trim();
            if (text.Length is 0 or > 2000 || text.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))) return "";
            if (!text.Contains("://")) text = "https://" + text;
            if (!Uri.TryCreate(text, UriKind.Absolute, out var u) || u.Scheme is not ("https" or "http") || !u.IsDefaultPort || u.UserInfo.Length > 0) return "";
            string host = u.IdnHost.ToLowerInvariant(), id = "";
            var way = u.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (host is "youtu.be" or "www.youtu.be") id = way.Length == 1 ? way[0] : "";
            else if (host is "youtube.com" or "www.youtube.com" or "m.youtube.com" or "music.youtube.com")
            {
                if (way is ["watch"]) id = u.Query.TrimStart('?').Split('&').Where(p => p.StartsWith("v=", StringComparison.Ordinal)).Select(p => p[2..]).FirstOrDefault() ?? "";
                else if (way is ["shorts" or "live" or "embed" or "v", _]) id = way[1];
            }
            return IsId(id) ? id : "";
        }
    }

    /// <summary>what is on, as it is said: "1 number id milliseconds playing next,next"; id "-": nothing</summary>
    public sealed record TvState(int Number, string Id, int At, bool Playing, IReadOnlyList<string> Next)
    {
        public const int MostNext = 10, Longest = 12 * 3600 * 1000;
        public static readonly TvState Nothing = new(0, "", 0, false, Array.Empty<string>());

        public string What => Id + (Playing ? " 1 " : " 0 ") + string.Join(",", Next);
        public string Text => string.Create(CultureInfo.InvariantCulture, $"1 {Number} {(Id.Length == 0 ? "-" : Id)} {At} {(Playing ? 1 : 0)} {(Next.Count == 0 ? "-" : string.Join(",", Next))}");

        /// <summary>null: it is not one, or something in it cannot be</summary>
        public static TvState? Read(string text)
        {
            if (text.Length > 220) return null;
            var p = text.Split(' ');
            if (p.Length != 6 || p[0] != "1" || p[4] is not ("0" or "1")
                || !int.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out int number) || number < 1
                || !int.TryParse(p[3], NumberStyles.None, CultureInfo.InvariantCulture, out int at) || at > Longest) return null;
            string id = p[2] == "-" ? "" : p[2];
            var next = p[5] == "-" ? Array.Empty<string>() : p[5].Split(',');
            if (id.Length > 0 && !TvLinks.IsId(id) || next.Length > MostNext || !next.All(TvLinks.IsId) || id.Length == 0 && (next.Length > 0 || p[4] == "1")) return null;
            return new TvState(number, id, at, p[4] == "1", next);
        }
    }

    /// <summary>the show of one arena. Whoever changed it last says it again every few seconds, so who comes later has it too, and all
    /// stay in step; when that one is gone another goes on with it</summary>
    public sealed class TvShow
    {
        const int EveryMs = 5000, AloneMs = 16000, EndMs = 5000, Ahead = 1000000;
        readonly Func<long> _clock;
        readonly Action<string> _tell;
        readonly Dictionary<string, (long Since, int Count)> _rate = new();
        long _from, _told, _heard, _ended;
        bool _mine;

        public TvState Now { get; private set; } = TvState.Nothing;
        /// <summary>counts up when something else is on, it stops or goes on, or it is to go to another place</summary>
        public int Turn { get; private set; }

        public TvShow(Action<string> tell, Func<long>? clock = null) { _tell = tell; _clock = clock ?? (() => Environment.TickCount64); _from = _clock(); }

        /// <summary>where the video is now</summary>
        public int At => (int)Math.Clamp(Now.At + (Now.Playing ? _clock() - _from : 0), 0, TvState.Longest);

        void Set(TvState s, bool mine)
        {
            (Now, _from, _mine, _ended) = (s, _clock(), mine, 0);
            Turn++;
            if (mine) Say(); else _heard = _clock();
        }
        void Say() { _told = _clock(); _tell((Now with { At = At }).Text); }
        void Change(string id, int at, bool playing, IReadOnlyList<string> next) => Set(new TvState(Math.Min(int.MaxValue - Ahead - 1, Now.Number) + 1, id, at, playing, next), true);

        /// <summary>0: it plays now, 1 and more: its place among those that come next, -1: it is there already, -2: too many wait</summary>
        public int Add(string id)
        {
            if (!TvLinks.IsId(id)) throw new ArgumentException("not a video");
            if (Now.Id.Length == 0) { Change(id, 0, true, Array.Empty<string>()); return 0; }
            if (Now.Id == id || Now.Next.Contains(id)) return -1;
            if (Now.Next.Count >= TvState.MostNext) return -2;
            Change(Now.Id, At, Now.Playing, Now.Next.Append(id).ToArray());
            return Now.Next.Count;
        }
        public void PlayPause() { if (Now.Id.Length > 0) Change(Now.Id, At, !Now.Playing, Now.Next); }
        public void Skip()
        {
            if (Now.Id.Length == 0) return;
            if (Now.Next.Count == 0) Change("", 0, false, Array.Empty<string>());
            else Change(Now.Next[0], 0, true, Now.Next.Skip(1).ToArray());
        }
        /// <summary>the player says that this video is over (or cannot be shown): the one whose show it is goes on, else, a little later, this PC</summary>
        public void Ended(string id) { if (id != Now.Id || id.Length == 0 || _ended != 0) return; if (_mine) Skip(); else _ended = _clock(); }

        /// <summary>a friend in this arena said it. False: it was no such thing, or too often</summary>
        public bool Hear(string friend, string text)
        {
            long now = _clock();
            var r = _rate.TryGetValue(friend, out var had) && now - had.Since < 10000 ? (had.Since, had.Count + 1) : (now, 1);
            if (_rate.Count > 64) _rate.Clear();
            _rate[friend] = r;
            if (r.Item2 > 12 || TvState.Read(text) is not { } s) return false;
            if (s.Number > (long)Now.Number + Ahead || s.Number < Now.Number) return s.Number < Now.Number;   // (an old one is no fault: it is told the newer one soon)
            if (s.Number == Now.Number)
            {
                if (s.What == Now.What)
                {
                    if (_mine) return true;
                    _heard = now;
                    if (Now.Playing && Math.Abs(s.At - At) > 2500) { (Now, _from) = (s, now); Turn++; }
                    return true;
                }
                if (string.CompareOrdinal(s.What, Now.What) < 0) return true;   // (both changed it at once: the same one wins at everybody)
            }
            Set(s, false);
            return true;
        }

        /// <summary>once in a while while this player is in the arena</summary>
        public void Tick()
        {
            long now = _clock();
            if (_ended != 0 && now - _ended > EndMs) { Skip(); return; }
            if (Now.Number == 0) return;
            if (!_mine && now - _heard > AloneMs) _mine = true;
            if (_mine && now - _told >= EveryMs) Say();
        }

        /// <summary>another arena, or none</summary>
        public void Clear() { if (Now.Number == 0) return; (Now, _mine, _ended) = (TvState.Nothing, false, 0); Turn++; }
    }

    public sealed partial class Engine
    {
        /// <summary>a friend who is in this arena said something about its TV</summary>
        public Action<string, string>? TvHeard { get; set; }
        /// <summary>the arena this PC's game is in, 0: none</summary>
        public uint ArenaNow => _room;

        IPEndPoint? WithMe(Friend f) => f.By.Length == 0 && f.Seen != null && f.Code.Length > 0 && !Data.IsBlocked(f.Name) && !Data.BlockedAddress(f.Code) && AddressOf(f.Code, _port) is { } to
            && (Here is { Arena: not 0 } here && There(f.Code) == here || Together(to, new())) ? to : null;

        void HearTv(Presence.Word w)
        {
            if (Data.List.FirstOrDefault(f => WithMe(f)?.Address.Equals(w.From.Address) == true) is not { } friend) return;
            _presence?.Answer(w, "ok");
            TvHeard?.Invoke(friend.Name, w.Text);
        }

        /// <summary>to every friend who is in this arena</summary>
        public void TellTv(string text)
        {
            if (_presence is not { } line) return;
            foreach (var f in Data.List.ToList())
                if (WithMe(f) is { } to) _ = line.TellAsync(to, "tv", text, () => _presence == line && to.Equals(WithMe(f)), 3);
        }
    }
}
