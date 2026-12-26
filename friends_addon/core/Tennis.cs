// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace OpenSmash.FriendsCore;

public sealed partial class Friends
{
    internal bool TennisIdsChanged;

    // Reserve every old ID, including blocked and unconfirmed rows. No member
    // of a collision may inherit an old ask, even the first one in file order.
    internal void RepairTennisIds(IEnumerable<Friend> assign = null, Action<Friend> cancel = null)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var conflicts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in List)
            if (Kart.Hex(f.TennisId) && !used.Add(f.TennisId)) conflicts.Add(f.TennisId);
        void Replace(Friend f)
        {
            string id;
            do id = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)); while (!used.Add(id));
            f.TennisId = id;
            TennisIdsChanged = true;
        }
        if (conflicts.Count > 0)
            foreach (var f in List.Where(f => conflicts.Contains(f.TennisId)))
            {
                cancel?.Invoke(f);
                Replace(f);
            }
        if (assign != null)
            foreach (var f in assign) if (!Kart.Hex(f.TennisId)) Replace(f);
    }

    internal Friend? TennisDestination(string id)
    {
        if (!Kart.Hex(id)) return null;
        var matches = List.Where(f => string.Equals(f.TennisId, id, Same)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }
}

// All calls (including continuations after a network answer) run on the companion's UI thread.
public sealed class Tennis(string folder, Func<long> clock)
{
    const int Limit = 16 * 1024;
    static readonly UTF8Encoding Utf8 = new(false, true);
    public record Game(string Name, string Server, string Version, bool Room, string Exe, bool Available, int Pid = 0);
    public static bool Word(string kind) => kind is "tennis" or "tennisstate" or "tennischeck" or "tennistag";
    public record Player(bool Plays = false, bool Room = false, string Name = "");
    public record Request(string N, string To);
    public Game Current { get; private set; }
    public bool Running => Current != null;
    public long Now => clock();
    readonly Dictionary<string, (long At, Player Value)> states = new();
    readonly Dictionary<string, long> notices = new();
    readonly List<string> said = new();
    record Entry(string Id, long End, string Line);
    readonly List<Entry> invites = new(), opened = new();
    string previous, lastTold;
    long written;
    static bool Hex(string s) => Kart.Hex(s);
    static string Clean(string s) => Kart.Clean(s);
    static bool Host(string s) => Kart.Host(s);
    static bool Version(string s) => Kart.Version(s);
    public static string Tag(string s) => Kart.Tag(s);

    public static bool Executable(string s) => s is { Length: > 3 } && char.IsAsciiLetter(s[0]) &&
        s[1] == ':' && Path.IsPathFullyQualified(s) && !s.Skip(2).Any(c => ":|<>\"?*".Contains(c) || char.IsControl(c)) &&
        !s.Split('\\', '/').Any(p => p is "." or ".." || p.EndsWith(' ') || p.EndsWith('.')) &&
        Path.GetFileName(s).Equals("mtf-recomp.exe", StringComparison.OrdinalIgnoreCase);

    // SHA-256 of the reviewed Windows x64 1.1.0 port. A filename or a path in
    // friends.json (including one learned by an older build) conveys no trust.
    const string PortHash = "7A2CE0CDE9B707A3B901F7BA031ED4C5ADED7D67BB5E85F96648F890DE563812";
    public static FileStream VerifiedImage(string exe)
    {
        if (!Executable(exe)) return null;
        FileStream file = null;
        try
        {
            file = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length == 22004224 && Convert.ToHexString(SHA256.HashData(file)) == PortHash) return file;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        file?.Dispose();
        return null;
    }

    public static bool RunningImage(Game game)
    {
        if (game.Pid <= 0 || !Executable(game.Exe)) return false;
        try
        {
            using var process = Process.GetProcessById(game.Pid);
            if (!string.Equals(process.MainModule?.FileName, game.Exe, StringComparison.OrdinalIgnoreCase)) return false;
            using var image = TennisInstall.Open(game.Exe);
            return image != null && !process.HasExited;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or
            NotSupportedException or ArgumentException or UnauthorizedAccessException) { return false; }
    }

    // Open the entry itself. Pin both directories without delete sharing
    // until the last read, replacement or cleanup has finished.
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security,
        FileMode mode, uint flags, IntPtr template);
    [DllImport("kernel32.dll")]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out long attributesAndTag, uint size);

    static SafeFileHandle OpenPlain(string path, bool directory, bool take = false)
    {
        const uint openReparse = 0x00200000, backup = 0x02000000, deleteOnClose = 0x04000000;
        const uint readAttributes = 0x80, read = 0x80000000, delete = 0x10000;
        const int fileAttributeTagInfo = 9;
        if (!OperatingSystem.IsWindows()) return null;
        var file = CreateFileW(path, directory ? readAttributes : read | (take ? delete : 0),
            directory || take ? FileShare.Read : FileShare.Read | FileShare.Delete, IntPtr.Zero, FileMode.Open,
            openReparse | (directory ? backup : take ? deleteOnClose : 0), IntPtr.Zero);
        if (!file.IsInvalid && GetFileInformationByHandleEx(file, fileAttributeTagInfo, out long info, 8) &&
            ((FileAttributes)info & (FileAttributes.Directory | FileAttributes.ReparsePoint)) ==
                (directory ? FileAttributes.Directory : 0)) return file;
        file.Dispose();
        return null;
    }

    Dictionary<string,string> Read(string file, int age, bool take = false)
    {
        string path = Path.Combine(folder, file);
        try
        {
            using var parent = OpenPlain(Path.GetDirectoryName(folder), true);
            using var dir = parent == null ? null : OpenPlain(folder, true);
            using var handle = dir == null ? null : OpenPlain(path, false, take);
            if (handle == null) return null;
            using var stream = new FileStream(handle, FileAccess.Read);
            if (stream.Length > Limit) return null;
            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            if (!bytes.AsSpan().StartsWith("TENNIS1\n"u8)) return null;
            var fields = new Dictionary<string,string>();
            for (int start = 8, i = 8; i <= bytes.Length; i++)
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
        if (Field("room") is not ("0" or "1")) return null;
        return new(Clean(Field("name")), Host(Field("server")) ? Field("server") : "",
            Version(Field("game")) ? Field("game") : "", Field("room") == "1",
            Executable(Field("exe")) ? Field("exe") : "", Field("room") == "1" && Field("available") == "1",
            int.TryParse(Field("pid"), out int pid) && pid > 0 ? pid : 0);
    }

    public bool Poll()
    {
        if (!Directory.Exists(folder) && !Running) return false;
        Current = ReadGame();
        if (!Running) previous = lastTold = null;
        return true;
    }

    readonly Dictionary<string,long> asked = new(StringComparer.OrdinalIgnoreCase);
    public Request Take()
    {
        var d = Read("ask.txt", 30, true);
        if (d == null || Current?.Available != true || ReadGame() != Current || !d.TryGetValue("n", out var n) || !Hex(n) ||
            !d.TryGetValue("to", out var to) || !Hex(to)) return null;
        foreach (var key in asked.Where(x => x.Value < Now - 30).Select(x => x.Key).ToList()) asked.Remove(key);
        return asked.TryAdd(n, Now) ? new(n, to) : null;
    }

    bool Write(string file, string text)
    {
        string path = Path.Combine(folder, file), tmp = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            if (Utf8.GetByteCount(text) > Limit) return false;
            using var parent = OpenPlain(Path.GetDirectoryName(folder), true);
            using var dir = parent == null ? null : OpenPlain(folder, true);
            if (dir == null) return false;
            var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                using (output) output.Write(Utf8.GetBytes(text));
                File.Move(tmp, path, true);
                return true;
            }
            catch
            {
                File.Delete(tmp); // only after successful exclusive creation
                throw;
            }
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
    public void Forget(string code)
    {
        states.Remove(code);
        notices.Remove("room " + code);
    }
    public void RemoveIdentity(string id)
    {
        invites.RemoveAll(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
        opened.RemoveAll(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
        Flush();
    }
    public bool Notice(string code)
    {
        if (notices.TryGetValue(code, out long at) && Now - at < 600) return false;
        notices[code] = Now;
        return true;
    }

    public void Publish(IEnumerable<(Friend Friend, bool Reachable)> list)
    {
        if (!Running) return;
        var rows = new StringBuilder();
        int size = 32;
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unique = list.Where(x => Hex(x.Friend.TennisId))
            .GroupBy(x => x.Friend.TennisId, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1).Select(group => group.First());
        // The mod resolves notices against its first 64 rows. Reserve space for
        // all eight pending invites before applying either roster limit.
        var pending = invites.Where(x => x.End > Now).Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (f, up) in unique.OrderByDescending(x => pending.Contains(x.Friend.TennisId)).ThenByDescending(x => x.Reachable))
        {
            var p = State(f.Code);
            // Native display() discards an empty name. A local nickname made
            // entirely of separators must not discard the inviter's ID too.
            string name = Clean(f.Name);
            if (string.IsNullOrWhiteSpace(name)) name = "Friend";
            string row = $"friend={f.TennisId}|{(up ? 1 : 0)}|{(p.Plays ? 1 : 0)}|{(p.Room ? 1 : 0)}|{Clean(p.Name)}|{name}\n";
            if ((size += Utf8.GetByteCount(row)) > Limit) break;
            ids.Add(f.TennisId);
            rows.Append(row);
            if (Tag(f.TennisTag) is { Length: > 0 } tag)
            {
                string hint = $"tag={f.TennisId}|{tag}\n";
                int bytes = Utf8.GetByteCount(hint);
                if (size + bytes <= Limit) { size += bytes; rows.Append(hint); }
            }
        }
        invites.RemoveAll(x => x.End <= Now || !ids.Contains(x.Id));
        opened.RemoveAll(x => !ids.Contains(x.Id));
        string body = rows.ToString();
        if ((previous != body || Now - written >= 4) && Write("friends.txt", $"TENNIS1\ntime={Now}\n" + body))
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
        Add(opened, new Entry(f.TennisId, Now, $"opened={f.TennisId}|{Now}|{Clean(name)}|{Clean(f.Name)}\n"));
        Flush();
    }
    public void Invited(Friend f, long end, string name, string server, string version)
    {
        Add(invites, new Entry(f.TennisId, end, $"invite={f.TennisId}|{end}|{Clean(name)}|{server}|{version}|{Clean(f.Name)}\n"));
        Flush();
    }
    public void Dismiss(Friend f, long end)
    {
        invites.RemoveAll(x => string.Equals(x.Id, f.TennisId, StringComparison.OrdinalIgnoreCase) && x.End == end);
        Flush();
    }
    void Flush()
    {
        if (!Running) return;
        string body = "TENNIS1\n" + string.Concat(said.Concat(invites.Concat(opened).Select(x => x.Line)));
        if (lastTold != body && Write("told.txt", body)) lastTold = body;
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
        return Tag(a[2] + "|" + a[1]).Length > 0 && Version(a[3]);
    }
}

public sealed partial class Presence
{
    // Use the same OSF3 transport, with a separate capability check for Tennis.
    public async Task<string> TennisAsync(IPEndPoint to, string invite, Func<bool> still, int waitMs = 700)
    {
        if (!still()) return "refused";
        var before = SeenAt(to.Address);
        Send(to, "ping " + Says(to.Address));
        string check = await TellAsync(to, "tennischeck", "1", still, 3, waitMs);
        if (!still()) return "refused";
        if (check != "tennis1") return check == "" ? SeenAt(to.Address) != before ? "old" : "noanswer" : "refused";
        return await TellAsync(to, "tennis", invite, still, 5, waitMs) switch
        {
            "shown" => "shown", "waiting" or "sent" or "again" => "sent", "" => "noanswer", _ => "refused"
        };
    }
}

public sealed partial class Engine
{
    readonly Tennis _tennis;
    // Only an observed, verified process can select an installation this session.
    // The persistent library hint is never sufficient to authorize a start.
    string? _selectedTennis;
    (int Pid, string Exe) _checkedTennis;
    Process? _startedTennis;
    bool _startingTennis;

    public TennisInstall? TennisForInvite(string exe) =>
        _selectedTennis != null && exe == _selectedTennis ? TennisInstall.Open(exe) : null;

    void ReapTennis()
    {
        if (_startedTennis == null) return;
        try { if (!_startedTennis.HasExited) return; }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return; }
        _startedTennis.Dispose();
        _startedTennis = null;
    }

    void StartInvitedTennis()
    {
        if (_startingTennis) return;
        _startingTennis = true;
        try
        {
            ReapTennis();
            if (_startedTennis == null && !TennisInstall.InUse())
                _startedTennis = _shell.StartTennis(Data.TennisExe);
        }
        finally { _startingTennis = false; }
    }
    readonly Dictionary<string,(string Text,long At)> _sentTennis = new();
    readonly Dictionary<string,long> _tennisStates = new();
    readonly Dictionary<string,(Friend Friend,string Code,string TennisId,long End)> _tennisCards = new();

    void IdentifyTennis(IEnumerable<Friend> assign)
    {
        Data.RepairTennisIds(assign, CancelTennisIdentity);
        if (Data.TennisIdsChanged && Save()) Data.TennisIdsChanged = false;
    }

    // A proof-verified move in Meet keeps the identity. A replacement does not.
    void ResetTennis(Friend f, string before)
    {
        CancelTennisIdentity(f);
        f.TennisId = f.TennisTag = "";
        ForgetTennis(before);
    }

    void CancelTennisIdentity(Friend f)
    {
        _tennis.RemoveIdentity(f.TennisId);
        if (_tennisOpened.Remove(f.Code, out string notice)) _shell.EndNotice(notice);
        foreach (var card in _tennisCards.Where(x => x.Value.Friend == f).ToArray())
        {
            _tennisCards.Remove(card.Key);
            _shell.EndNotice(card.Key);
        }
    }

    void ForgetTennis(string code)
    {
        _tennis.Forget(code);
        _tennisOffers.Remove(code);
        if (_tennisOpened.Remove(code, out string id)) _shell.EndNotice(id);
        _sentTennis.Remove(code);
        _tennisTagTold.Remove(code);
        CloseTennisCards();
    }

    public void PollTennis()
    {
        if (_disposed) return;
        ReapTennis();
        if (Data.TennisIdsChanged && Save()) Data.TennisIdsChanged = false;
        if (_tennisCards.Count > 0) CloseTennisCards();
        bool polling = _tennis.Poll();
        var g = _tennis.Current;
        if (g == null) _checkedTennis = default;
        string me = g == null ? Data.TennisMe ?? "" : Tennis.Tag(g.Server + "|" + g.Name);
        bool changed = false;
        if (me.Length > 0 && me != Data.TennisMe) { Data.TennisMe = me; changed = true; }
        if (me.Length > 0) TellTennisTag();
        if (!polling) return;
        var ask = _tennis.Take();
        if (g == null && _sentTennis.Count == 0) return;
        if (g?.Exe is { Length: > 0 } exe && _checkedTennis != (g.Pid, exe))
        {
            _checkedTennis = (g.Pid, exe);
            if (Tennis.RunningImage(g))
            {
                _selectedTennis = exe;
                if (exe != Data.TennisExe) { Data.TennisExe = exe; changed = true; }
            }
        }
        var friends = Data.List.Where(f => Data.Online && f.By.Length == 0 && !Data.IsBlocked(f.Name) &&
            !Data.BlockedAddress(f.Code) && AddressOf(f.Code, _port) != null).ToList();
        if (g != null) Data.RepairTennisIds(friends, CancelTennisIdentity);
        string text = g == null ? "0|0|" : $"1|{(g.Room ? 1 : 0)}|{g.Name}";
        foreach (var f in friends)
        {
            string code = f.Code;
            if (g == null && !_sentTennis.ContainsKey(code)) continue;
            if (!Allowed(f, code) || AddressOf(code, _port) is not { } to) continue;
            if (_sentTennis.TryGetValue(code, out var last) && last.Text == text && _tennis.Now - last.At < 25) continue;
            _sentTennis[code] = (text, _tennis.Now);
            bool on = g != null;
            _ = _presence.TellAsync(to, "tennisstate", text, () => Allowed(f, code) &&
                (_tennis.Current != null) == on && (!on || _sentTennis.GetValueOrDefault(code).Text == text), 2);
        }
        if (g == null || !Data.Online) _sentTennis.Clear();
        if (changed || Data.TennisIdsChanged)
        {
            if (Save()) Data.TennisIdsChanged = false;
            Changed();
        }
        _tennis.Publish(friends.Select(f => (f, IsOnline(f.Code))));
        if (ask != null) _ = AskTennis(ask, Data.TennisDestination(ask.To), g);
        if (g != null && _tennisCards.Count > 0) CloseTennisCards();
    }

    readonly Dictionary<string,(string Text,long Again)> _tennisTagTold = new();
    void TellTennisTag()
    {
        if (!Data.Online || _presence is not { } line || Tennis.Tag(Data.TennisMe) is not { Length: > 0 } me) return;
        foreach (var f in Data.List.ToList())
        {
            string code = f.Code;
            if (_tennisTagTold.TryGetValue(code, out var t) && t.Text == me && _tennis.Now < t.Again) continue;
            if (!Allowed(f, code) || !IsOnline(code) || AddressOf(code, _port) is not { } to) continue;
            _tennisTagTold[code] = (me, _tennis.Now + 60);
            _ = Tell();
            async Task Tell() { if (await line.TellAsync(to, "tennistag", me, () => Allowed(f, code) && Data.TennisMe == me, 2) == "ok") _tennisTagTold[code] = (me, _tennis.Now + 21600); }
        }
    }

    async Task AskTennis(Tennis.Request ask, Friend f, Tennis.Game game)
    {
        string code = f?.Code ?? "";
        var line = _presence;
        long end = _tennis.Now + 900;
        bool Still() => line == _presence && TennisRecipient(f, code, ask.To) && game.Available &&
            _tennis.Now < end && _tennis.ReadGame() == game;
        if (f == null || !IsOnline(code) || Tennis.Tag(game.Server + "|" + game.Name).Length == 0 || !Kart.Version(game.Version) ||
            AddressOf(code, _port) is not { } to || !Still()) { _tennis.Said(ask.N, "refused"); return; }
        string answer = await line.TennisAsync(to, $"{end}|{game.Name}|{game.Server}|{game.Version}", Still);
        if (!_disposed) _tennis.Said(ask.N, Still() ? answer : "refused");
    }

    void CloseTennisCards()
    {
        foreach (var (id, card) in _tennisCards.ToArray())
            if (_tennis.Running || _kart.Running || _playing || _tennis.Now >= card.End ||
                !TennisRecipient(card.Friend, card.Code, card.TennisId))
            {
                _shell.EndNotice(id);
                _tennisCards.Remove(id);
            }
    }

    readonly Dictionary<string,(long At,string What)> _tennisReceipts = new();
    readonly Dictionary<string,(long At,long End)> _tennisOffers = new();
    readonly Dictionary<string,string> _tennisOpened = new();

    string CheckTennisOffer(string code, long end)
    {
        long now = _tennis.Now;
        foreach (var key in _tennisOffers.Where(x => now - x.Value.At >= Resend.TotalSeconds).Select(x => x.Key).ToList())
            _tennisOffers.Remove(key);
        if (_tennisOffers.TryGetValue(code, out var last))
        {
            if (last.End == end) return Presence.Again;
            if (now - last.At < Flood.TotalSeconds) return Presence.Limited;
        }
        if (_tennisOffers.Count >= 500) return Presence.Limited;
        _tennisOffers[code] = (now, end);
        return "";
    }

    // OSF3 identifies a peer by address only. Check again on a later click
    // or retry in case another confirmed friend now shares that address.
    Friend? TennisPeer(IPAddress address)
    {
        var matches = Data.List.Where(x => AddressOf(x.Code, _port)?.Address.Equals(address) == true &&
            Allowed(x, x.Code)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    bool TennisRecipient(Friend f, string code, string id) => f.Code == code && Data.TennisDestination(id) == f &&
        AddressOf(code, _port) is { } to && TennisPeer(to.Address) == f;

    void HearTennis(Presence.Word w)
    {
        if (!Tennis.Word(w.Kind) || TennisPeer(w.From.Address) is not { } f) return;
        string code = f.Code, key = "tennis|" + w.From.Address + "|" + w.Id;
        if (w.Kind == "tennischeck")
        {
            if (w.Text == "1") _presence.Answer(w, "tennis1");
            return;
        }
        if (w.Kind == "tennistag")
        {
            if (Tennis.Tag(w.Text) is not { Length: > 0 } tag) return;
            _presence.Answer(w, "ok");
            if (f.TennisTag == tag) return;
            f.TennisTag = tag;
            Save();
            return;
        }
        if (w.Kind == "tennisstate")
        {
            if (Tennis.ParseState(w.Text) is not { } player) return;
            foreach (var k in _tennisStates.Where(x => x.Value <= _tennis.Now).Select(x => x.Key).ToList()) _tennisStates.Remove(k);
            if (_tennisStates.Count >= 1000) return;
            _presence.Answer(w, "sent");
            if (!_tennisStates.TryAdd(key, _tennis.Now + 60)) return;
            if (_tennis.Update(code, player) && _tennis.Notice("room " + code))
            {
                if (_tennis.ReadGame() != null)
                {
                    if (!_tennis.Running) PollTennis();
                    IdentifyTennis(new[] { f });
                    _tennis.Opened(f, player.Name);
                }
                else if (Playing() || _kart.Running) _shell.Told(f.Name, "opened a room in Mario Tennis Fever");
                else
                {
                    string id = "tennis opened " + w.Id;
                    if (_shell.TennisNotice(f.Name, id, 7, null)) _tennisOpened[code] = id;
                }
            }
            Changed();
            return;
        }

        long now = _tennis.Now;
        foreach (var old in _tennisReceipts.Where(x => now - x.Value.At > 300).Select(x => x.Key).ToList())
            _tennisReceipts.Remove(old);
        if (!_tennisReceipts.TryGetValue(key, out var told))
        {
            // Like malformed state/tag words, discard invalid offers without
            // generating a flood of unsolicited receipts at the other end.
            if (!_tennis.ValidInvite(w.Text, out long end, out var a)) return;
            if (_tennisReceipts.Count >= 200) return;
            string what = CheckTennisOffer(code, end);
            if (what.Length == 0)
            {
                foreach (var before in _tennisCards.Where(x => x.Value.Code == code).ToArray())
                {
                    _shell.EndNotice(before.Key);
                    _tennisCards.Remove(before.Key);
                }
                IdentifyTennis(new[] { f });
                _tennis.Invited(f, end, a[1], a[2], a[3]);
                what = "sent";
                if (_tennis.ReadGame() != null) PollTennis();
                else if (Playing() || _kart.Running) _shell.Told(f.Name, "invites you to Mario Tennis Fever");
                else
                {
                    string tennisId = f.TennisId, id = "tennis " + tennisId + w.Id;
                    _tennisCards[id] = (f, code, tennisId, end);
                    bool shown = _shell.TennisNotice(f.Name, id, (int)Math.Clamp(end - _tennis.Now, 1, 30), join =>
                    {
                        if (!_tennisCards.Remove(id) || !TennisRecipient(f, code, tennisId)) return;
                        if (!join) _tennis.Dismiss(f, end);
                        else if (_tennis.Now < end && !Playing() && !_kart.Running && _tennis.ReadGame() == null)
                            StartInvitedTennis();
                    });
                    if (shown) what = Presence.Shown;
                    else _tennisCards.Remove(id);
                }
            }
            _tennisReceipts[key] = told = (now, what);
        }
        _presence.Answer(w, told.What);
    }
}
