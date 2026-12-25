// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore;

// All calls (including continuations after a network answer) run on the companion's UI thread.
public sealed class Kart(string folder, Func<long> clock)
{
    const int Limit = 16 * 1024;
    static readonly UTF8Encoding Utf8 = new(false, true);
    /// <summary>Volume: the friends' in the game's own Settings, 0 to 100 %. Me, With: marks of this player and of the others in a matchmade lobby, where the server gives no voice; Me is "" anywhere else</summary>
    public record Game(string Name, string Server, string Version, bool Room, string Exe, string Me = "", string With = "", int Volume = 100)
    {
        public bool Shares(string mark) => Me.Length == 16 && mark.Length == 16 && mark != Me && With.Split(',').Contains(mark);
    }
    static bool Mark(string s) => s.Length == 16 && s.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');
    public record Player(bool Plays = false, bool Room = false, string Name = "");
    /// <summary>Hop: not an invite: the player is on the way to that friend</summary>
    public record Request(string N, string To, bool Hop = false);
    public Game Current { get; private set; }
    public bool Running => Current != null;
    public long Now => clock();
    readonly Dictionary<string, (long At, Player Value)> states = new();
    readonly Dictionary<string, long> notices = new();
    readonly List<string> said = new();
    record Entry(string Id, long End, string Line);
    readonly List<Entry> invites = new(), opened = new(), hops = new();
    string previous, lastTold;
    long written;
    public static bool Hex(string s) => s is { Length: 16 } && s.All(char.IsAsciiHexDigit);
    public static string Clean(string s)
    {
        var b = new StringBuilder();
        foreach (var r in (s ?? "").EnumerateRunes())
        {
            if (Rune.IsControl(r) || r.Value == '|') continue;
            if (b.Length + r.Utf16SequenceLength > 32) break;
            b.Append(r);
        }
        return b.ToString();
    }

    public static bool Host(string s) => s is { Length: > 0 and <= 253 } &&
        s.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-') &&
        s.Split('.').All(label => label.Length is > 0 and <= 63 && label[0] != '-' && label[^1] != '-') &&
        s.Any(char.IsAsciiLetter) && !IPAddress.TryParse(s, out _);
    public static bool Version(string s) => s is { Length: > 0 and <= 32 } && Regex.IsMatch(s, @"\A[0-9]+(\.[0-9]+){2}\z");
    public static bool Executable(string s) => !string.IsNullOrEmpty(s) && Path.IsPathFullyQualified(s) &&
        char.IsAsciiLetter(s[0]) && s[1] == ':' && !s.Skip(2).Any(c => c == ':' || char.IsControl(c) || c == '|') &&
        Path.GetFileName(s).Equals("mkw.exe", StringComparison.OrdinalIgnoreCase);

    Dictionary<string,string> Read(string file, int age, bool take = false)
    {
        string path = Path.Combine(folder, file);
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read |
                (take ? FileShare.None : FileShare.Delete), 4096, take ? FileOptions.DeleteOnClose : FileOptions.None);
            if (stream.Length > Limit) return null;
            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            if (!bytes.AsSpan().StartsWith("KART1\n"u8)) return null;
            var fields = new Dictionary<string,string>();
            for (int start = 6, i = 6; i <= bytes.Length; i++)
            {
                if (i < bytes.Length && bytes[i] != 10) continue;
                try
                {
                    string line = Utf8.GetString(bytes, start, i - start);
                    int eq = line.IndexOf('=');
                    if (eq > 0) fields[line[..eq]] = line[(eq + 1)..];
                }
                catch (DecoderFallbackException) { }
                start = i + 1;
            }
            return Fresh(fields.GetValueOrDefault("time"), Now, age) ? fields : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    static bool Fresh(string s, long now, int age) => s is { Length: > 0 and <= 12 } && s.All(char.IsAsciiDigit)
        && long.TryParse(s, out long t) && t <= now && t >= now - age;

    public Game ReadGame()
    {
        var d = Read("game.txt", 10);
        if (d == null) return null;
        string Field(string key) => d.GetValueOrDefault(key, "");
        string me = Field("me"), with = Field("with");
        if (Field("room") == "1" || !Mark(me) || with.Length > 600 || !with.Split(',').All(Mark)) me = with = "";
        return new(Clean(Field("name")), Field("server"), Field("game"), Field("room") == "1",
            Executable(Field("exe")) ? Field("exe") : "", me, with,
            int.TryParse(Field("volume"), System.Globalization.NumberStyles.None, null, out int v) && v is >= 0 and <= 100 ? v : 100);
    }

    public bool Poll()
    {
        if (!Directory.Exists(folder) && !Running) return false;
        Current = ReadGame();
        if (!Running) previous = lastTold = null;
        return true;
    }

    readonly Dictionary<string,long> asked = new();
    public Request Take()
    {
        var d = Read("ask.txt", 30, true);
        bool hop = d?.GetValueOrDefault("kind") == "hop";
        if (Current == null || !Current.Room && !hop || d == null || !d.TryGetValue("n", out var n) || !Hex(n) ||
            !d.TryGetValue("to", out var to) || !Hex(to)) return null;
        foreach (var key in asked.Where(x => x.Value < Now - 30).Select(x => x.Key).ToList()) asked.Remove(key);
        return asked.TryAdd(n, Now) ? new(n, to, hop) : null;
    }

    bool Write(string file, string text)
    {
        string path = Path.Combine(folder, file), tmp = path + ".tmp";
        try
        {
            if (Utf8.GetByteCount(text) > Limit) return false;
            File.WriteAllText(tmp, text, Utf8);
            File.Move(tmp, path, true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public Player State(string code) => states.TryGetValue(code, out var s) && Now - s.At < 60 ? s.Value : new();
    public bool Update(string code, Player player)
    {
        bool opens = player.Room && !State(code).Room;
        states[code] = (Now, player);
        return opens;
    }
    public void Forget(string code) => states.Remove(code);
    public bool Notice(string code)
    {
        if (notices.TryGetValue(code, out long at) && Now - at < 600) return false;
        notices[code] = Now;
        return true;
    }

    public void Publish(IEnumerable<(Friend Friend, bool Reachable)> list, bool sound = false)
    {
        if (!Running) return;
        var rows = new StringBuilder();
        int size = 32;
        var ids = new HashSet<string>();
        foreach (var (f, up) in list.OrderByDescending(x => x.Reachable))   // (the game shows 64)
        {
            ids.Add(f.KartId);
            var p = State(f.Code);
            string row = $"friend={f.KartId}|{(up ? 1 : 0)}|{(p.Plays ? 1 : 0)}|{(p.Room ? 1 : 0)}|{Clean(p.Name)}|{Clean(f.Name)}\n";
            if ((size += Utf8.GetByteCount(row)) > Limit) break;
            rows.Append(row);
            if (Tag(f.KartTag) is { Length: > 0 } tag && size + (tag.Length + 24) <= Limit) { size += tag.Length + 24; rows.Append($"tag={f.KartId}|{tag}\n"); }
        }
        invites.RemoveAll(x => x.End <= Now || !ids.Contains(x.Id));
        opened.RemoveAll(x => !ids.Contains(x.Id));
        hops.RemoveAll(x => x.End <= Now || !ids.Contains(x.Id));
        string body = (sound ? "sound=1\n" : "") + rows;
        if ((previous != body || Now - written >= 4) && Write("friends.txt", $"KART1\ntime={Now}\n" + body))
            (previous, written) = (body, Now);
        Flush();
    }

    static void Add<T>(List<T> lines, T row)
    {
        lines.Add(row);
        if (lines.Count > 8) lines.RemoveAt(0);
    }
    public void Said(string n, string result)
    {
        Add(said, $"said={n}|{result}\n");
        Flush();
    }
    public void Opened(Friend f, string name)
    {
        Add(opened, new Entry(f.KartId, Now, $"opened={f.KartId}|{Now}|{Clean(name)}|{Clean(f.Name)}\n"));
        Flush();
    }
    public void Invited(Friend f, long end, string name, string server, string version)
    {
        Add(invites, new Entry(f.KartId, end, $"invite={f.KartId}|{end}|{Clean(name)}|{server}|{version}|{Clean(f.Name)}\n"));
        Flush();
    }
    public const int HopLife = 90;
    /// <summary>that friend is on the way here: the game opens a room for them, and asks nobody</summary>
    public void Hopping(Friend f, long end, string name, string server, string version)
    {
        hops.RemoveAll(x => x.Id == f.KartId);
        Add(hops, new Entry(f.KartId, end, $"hop={f.KartId}|{end}|{Clean(name)}|{server}|{version}|{Clean(f.Name)}\n"));
        Flush();
    }
    /// <summary>into that friend's room, as soon as the game can: also when it is started after this. room: false when they have none yet, theirs is asked for</summary>
    public bool Go(Friend f, string name, string server, bool room = true)
    {
        try { Directory.CreateDirectory(folder); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        return Clean(name).Length > 0 && Write("go.txt", $"KART1\n{(room ? "join" : "hop")}={f.KartId}|{Now + 300}|{Clean(name)}|{(Host(server) ? server : "")}|{Clean(f.Name)}\n");
    }
    public void Dismiss(Friend f, long end) => invites.RemoveAll(x => x.Id == f.KartId && x.End == end);
    void Flush()
    {
        if (!Running) return;
        string body = "KART1\n" + string.Concat(said.Concat(invites.Concat(hops).Concat(opened).Select(x => x.Line)));
        if (lastTold != body && Write("told.txt", body)) lastTold = body;
    }

    /// <summary>server|gamertag, or "" when it is none</summary>
    public static string Tag(string text)
    {
        var a = (text ?? "").Split('|');
        return a.Length == 2 && Host(a[0]) && Regex.IsMatch(a[1], @"\A[A-Za-z0-9_-]{3,16}\z") ? text : "";
    }
    public static Player ParseState(string text)
    {
        if (text == "0|0|") return new();
        var a = text.Split('|');
        return a.Length == 3 && a[0] == "1" && a[1] is "0" or "1" && Clean(a[2]) == a[2]
            ? new(true, a[1] == "1", a[2]) : null;
    }
    public bool ValidInvite(string text, out long end, out string[] a)
    {
        a = text.Split('|');
        end = 0;
        // (two PCs' clocks differ: five minutes ahead is taken, and counts as fifteen minutes from now)
        if (a.Length != 4 || a[0].Length > 12 || !a[0].All(char.IsAsciiDigit) || !long.TryParse(a[0], out end) || end <= Now || end > Now + 1200) return false;
        end = Math.Min(end, Now + 900);
        return Clean(a[1]) == a[1] && Host(a[2]) && Version(a[3]);
    }
}

public sealed partial class Engine
{
    readonly Kart _kart;
    readonly Dictionary<string,(string Text,long At)> _sentKart = new();
    readonly Dictionary<string,long> _kartStates = new();
    readonly Dictionary<string,(Friend Friend,string Code,long End)> _kartCards = new();

    string _raceMe = "", _raceWith = "";   // the matchmade lobby that Mario Kart was in at the last look

    static bool Identify(Friend f)
    {
        if (Kart.Hex(f.KartId)) return false;
        f.KartId = Convert.ToHexString(RandomNumberGenerator.GetBytes(8));
        return true;
    }

    bool Allowed(Friend f, string code) => !_disposed && Data.Online && _presence != null && Data.List.Contains(f)
        && f.Code == code && f.By.Length == 0 && !Data.IsBlocked(f.Name) && !Data.BlockedAddress(code);

    public void PollKart()
    {
        if (_disposed) return;
        TellTag();
        if (!_kart.Poll()) return;
        var g = _kart.Current;
        if ((g?.Me ?? "") != _raceMe || (g?.With ?? "") != _raceWith) { (_raceMe, _raceWith) = (g?.Me ?? "", g?.With ?? ""); VoicePulse(true); }
        var ask = _kart.Take();
        if (g == null && _sentKart.Count == 0) return;
        bool changed = false;
        if (g?.Exe is { Length: > 0 } exe && exe != Data.KartExe) { Data.KartExe = exe; changed = true; }
        if (g != null && Kart.Tag(g.Server + "|" + g.Name) is { Length: > 0 } me && me != Data.KartMe) { Data.KartMe = me; changed = true; }
        var friends = Data.List.Where(f => f.By.Length == 0 && !Data.IsBlocked(f.Name) &&
            !Data.BlockedAddress(f.Code) && AddressOf(f.Code, _port) != null).ToList();
        string text = g == null ? "0|0|" : $"1|{(g.Room ? 1 : 0)}|{g.Name}";
        foreach (var f in friends)
        {
            if (g != null) changed |= Identify(f);
            string code = f.Code;
            if (g == null && !_sentKart.ContainsKey(code)) continue;
            if (!Allowed(f, code) || AddressOf(code, _port) is not { } to) continue;
            if (_sentKart.TryGetValue(code, out var last) && last.Text == text && _kart.Now - last.At < 25) continue;
            _sentKart[code] = (text, _kart.Now);
            bool on = g != null;   // (the players of a lobby come and go meanwhile: only the state itself counts)
            _ = _presence.TellAsync(to, "kartstate", text, () => Allowed(f, code) &&
                (_kart.Current != null) == on && (!on || _sentKart.GetValueOrDefault(code).Text == text), 2);
        }
        if (g == null || !Data.Online) _sentKart.Clear();
        if (changed) Save();
        _kart.Publish(friends.Select(f => (f, Data.Online && IsOnline(f.Code))), Data.Sound);
        if (ask != null) _ = AskKart(ask, friends.FirstOrDefault(f => string.Equals(f.KartId, ask.To, StringComparison.OrdinalIgnoreCase)), g);
        if (g != null) CloseKartCards();
    }

    // Friends hear once who this player is in Mario Kart, also while it does not run: the two games then make them friends there
    readonly Dictionary<string,(string Text,long Again)> _tagTold = new();
    void TellTag()
    {
        if (!Data.Online || _presence is not { } line || Kart.Tag(Data.KartMe) is not { Length: > 0 } me) return;
        foreach (var f in Data.List.ToList())
        {
            string code = f.Code;
            if (_tagTold.TryGetValue(code, out var t) && t.Text == me && _kart.Now < t.Again) continue;
            if (!Allowed(f, code) || !IsOnline(code) || AddressOf(code, _port) is not { } to) continue;
            _tagTold[code] = (me, _kart.Now + 60);
            _ = Tell();
            async Task Tell() { if (await line.TellAsync(to, "karttag", me, () => Allowed(f, code) && Data.KartMe == me, 2) == "ok") _tagTold[code] = (me, _kart.Now + 21600); }
        }
    }

    // HOP IN on a friend's card here: Mario Kart opens and goes to their room by itself, or does so when it is open already
    void HopKart(Friend f)
    {
        if (!Allowed(f, f.Code)) return;
        if (Playing()) { Message = "Close your game first."; return; }
        if (Identify(f)) Save();
        string tag = Kart.Tag(f.KartTag), name = _kart.State(f.Code).Name;
        if (name.Length == 0 && tag.Length > 0) name = tag.Split('|')[1];
        bool goes = _kart.Go(f, name, tag.Split('|')[0], _kart.State(f.Code).Room);
        if (_kart.ReadGame() == null) _shell.StartKart(Data.KartExe);
        Message = goes ? "Mario Kart takes you to " + f.Name + "." : "Mario Kart is open. Hold Start there to find " + f.Name + ".";
    }

    async Task AskKart(Kart.Request ask, Friend f, Kart.Game game)
    {
        string code = f?.Code ?? "";
        var line = _presence;
        long end = _kart.Now + (ask.Hop ? Kart.HopLife : 900);
        // (who hops in is walking through the menus meanwhile: only who and where they are must stay)
        bool Still() => line == _presence && Allowed(f, code) && _kart.Now < end && _kart.ReadGame() is { } now &&
            (ask.Hop ? now.Name == game.Name && now.Server == game.Server : now == game);
        if (f == null || !Kart.Host(game.Server) || !Kart.Version(game.Version) ||
            AddressOf(code, _port) is not { } to || !Still()) { _kart.Said(ask.N, "refused"); return; }
        string answer = await line.KartAsync(to, $"{end}|{game.Name}|{game.Server}|{game.Version}", Still, kind: ask.Hop ? "karthop" : "kart");
        if (!_disposed) _kart.Said(ask.N, Still() ? answer : "refused");
    }

    void CloseKartCards()
    {
        foreach (var (id, card) in _kartCards.ToArray())
            if (_kart.Running || _playing || _kart.Now >= card.End || !Allowed(card.Friend, card.Code))
            {
                _shell.EndNotice(id);
                _kartCards.Remove(id);
            }
    }

    void HearKart(Presence.Word w)
    {
        var f = Data.List.FirstOrDefault(x => AddressOf(x.Code, _port)?.Address.Equals(w.From.Address) == true && Allowed(x, x.Code));
        if (f == null) return;
        string code = f.Code, key = w.From.Address + "|" + w.Id;
        if (w.Kind == "kartcheck")
        {
            if (w.Text == "1") _presence.Answer(w, "kart1");
            return;
        }
        if (w.Kind == "karttag")
        {
            if (Kart.Tag(w.Text) is not { Length: > 0 } tag) return;
            _presence.Answer(w, "ok");
            if (f.KartTag == tag) return;
            f.KartTag = tag;
            Save();
            return;
        }
        if (w.Kind == "karthop")   // (a confirmed friend, and the game is open: they come without a question)
        {
            if (!_kart.ValidInvite(w.Text, out long until, out var who)) return;
            bool open = _kart.ReadGame() != null;
            _presence.Answer(w, open ? "sent" : "refused");
            if (!open || !_kartStates.TryAdd(key, _kart.Now + 60)) return;
            if (Identify(f)) Save();
            PollKart();
            _kart.Hopping(f, Math.Min(until, _kart.Now + Kart.HopLife), who[1], who[2], who[3]);
            return;
        }
        if (w.Kind == "kartstate")
        {
            if (Kart.ParseState(w.Text) is not { } player) return;
            foreach (var k in _kartStates.Where(x => x.Value <= _kart.Now).Select(x => x.Key).ToList()) _kartStates.Remove(k);
            if (_kartStates.Count >= 1000) return;
            _presence.Answer(w, "sent");
            if (!_kartStates.TryAdd(key, _kart.Now + 60)) return;
            if (_kart.Update(code, player) && Data.KartNotes && _kart.Notice("room " + code))
            {
                if (_kart.ReadGame() != null)
                {
                    if (!_kart.Running) PollKart();
                    if (Identify(f)) Save();
                    _kart.Opened(f, player.Name);
                }
                else if (Playing()) _shell.Told(f.Name, "opened a room in Mario Kart");
                else _shell.KartNotice(f.Name, "opened " + w.Id, 7, null);
            }
            Changed();
            return;
        }

        var now = DateTime.UtcNow;
        foreach (var old in _told.Where(x => now - x.Value.At > TimeSpan.FromMinutes(5)).Select(x => x.Key).ToList()) _told.Remove(old);
        if (!_told.TryGetValue(key, out var told))
        {
            if (_told.Count >= 200) return;
            string what = "refused";
            if (_kart.ValidInvite(w.Text, out long end, out var a))
            {
                var expires = DateTimeOffset.FromUnixTimeSeconds(end).UtcDateTime;
                what = CheckOffer(code, "kart|" + end, ref expires);
                if (what.Length == 0)
                {
                    foreach (var before in _kartCards.Where(x => x.Value.Code == code).ToArray())
                    {
                        _shell.EndNotice(before.Key);
                        _kartCards.Remove(before.Key);
                    }
                    if (Identify(f)) Save();
                    _kart.Invited(f, end, a[1], a[2], a[3]);
                    what = "sent";
                    if (_kart.ReadGame() != null) PollKart();
                    else if (Playing()) _shell.Told(f.Name, "invites you to Mario Kart World");
                    else
                    {
                        string id = "kart " + f.KartId + w.Id;
                        _kartCards[id] = (f, code, end);
                        bool shown = _shell.KartNotice(f.Name, id, (int)Math.Clamp(end - _kart.Now, 1, 30), join =>
                        {
                            if (!join) { _kartCards.Remove(id); _kart.Dismiss(f, end); }   // (not once more when the game starts)
                            else if (_kartCards.Remove(id) && Allowed(f, code) && _kart.Now < end && !Playing() && _kart.ReadGame() == null)
                            {
                                _kart.Dismiss(f, end);   // (answered: the game goes there and does not ask again)
                                _kart.Go(f, a[1], a[2]);
                                _shell.StartKart(Data.KartExe);
                            }
                        });
                        if (shown) what = Presence.Shown;
                        else _kartCards.Remove(id);
                    }
                }
            }
            _told[key] = told = (now, what);
        }
        _presence.Answer(w, told.What);
    }
}
