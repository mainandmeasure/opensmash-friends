// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace OpenSmash.FriendsCore;

public static class SteamLibrary
{
    static readonly ConcurrentDictionary<string,ulong> Ready=new();
    static string PrefFile => Path.Combine(FriendsPlace.Folder, "steam_sync.txt");
    static string QueueFile => Path.Combine(FriendsPlace.Folder, "steam_sync_queue.json");
    static string ReadyMapFile => Path.Combine(FriendsPlace.Folder, "steam_ready_map.json");
    static System.Threading.Timer? _exitWatcher;
    static Func<GameEntry[]>? _watcherGames;
    static bool _lastSteamRunning;
    static bool _readyLoaded;
    static readonly object _stateLock = new();

    public sealed record QueuedSyncItem(string GameId, string Title, string Exe, string StartDir, string Args, string Cover, string AccountConfig, DateTime QueuedAtUtc);

    static void EnsureReadyLoaded()
    {
        if (_readyLoaded) return;
        lock (_stateLock)
        {
            if (_readyLoaded) return;
            _readyLoaded = true;
            try
            {
                if (!File.Exists(ReadyMapFile)) return;
                var map = JsonSerializer.Deserialize<Dictionary<string, ulong>>(File.ReadAllText(ReadyMapFile));
                if (map != null)
                    foreach (var kv in map) Ready.TryAdd(kv.Key, kv.Value);
            }
            catch { }
        }
    }

    static void SaveReadyMap()
    {
        try
        {
            Directory.CreateDirectory(FriendsPlace.Folder);
            string temp = ReadyMapFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new Dictionary<string, ulong>(Ready)), Encoding.UTF8);
            File.Move(temp, ReadyMapFile, true);
        }
        catch { }
    }

    public static List<QueuedSyncItem> ReadQueue()
    {
        try
        {
            if (!File.Exists(QueueFile)) return new();
            return JsonSerializer.Deserialize<List<QueuedSyncItem>>(File.ReadAllText(QueueFile)) ?? new();
        }
        catch { return new(); }
    }

    static void WriteQueue(List<QueuedSyncItem> items)
    {
        try
        {
            Directory.CreateDirectory(FriendsPlace.Folder);
            if (items.Count == 0)
            {
                if (File.Exists(QueueFile)) File.Delete(QueueFile);
                return;
            }
            string temp = QueueFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(items, new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);
            File.Move(temp, QueueFile, true);
        }
        catch { }
    }

    /// <summary>Watches for steam.exe to exit cleanly and automatically flushes any persisted sync queue without force-closing Steam.</summary>
    public static void StartExitWatcher(Func<GameEntry[]> getGames)
    {
        lock (_stateLock)
        {
            _watcherGames = getGames;
            if (_exitWatcher != null) return;
            _lastSteamRunning = Running();
            _exitWatcher = new System.Threading.Timer(_ =>
            {
                try
                {
                    if (!IsAutoSyncEnabled()) return;
                    bool nowRunning = Running();
                    bool exited = _lastSteamRunning && !nowRunning;
                    _lastSteamRunning = nowRunning;
                    if (!nowRunning && (exited || ReadQueue().Count > 0))
                    {
                        var games = _watcherGames?.Invoke();
                        Sync(games ?? Array.Empty<GameEntry>());
                    }
                }
                catch { }
            }, null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
        }
    }

    public static bool IsAutoSyncEnabled()
    {

        try
        {
            string value = File.ReadAllText(PrefFile).Trim();
            return value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
        }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
        catch { return false; }
    }

    public static void SetAutoSyncEnabled(bool enabled)
    {
        Directory.CreateDirectory(FriendsPlace.Folder);
        string file = PrefFile, temp = file + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, enabled ? "1" : "0", Encoding.UTF8);
            File.Move(temp, file, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    static string Account()
    {
        if(!GameIndex.Live || !OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_STEAM") is {Length:>0})return "";
        var steam=GameIndex.Steam;
        if(!File.Exists(Path.Combine(steam,"steam.exe")))return "";
        uint user=unchecked((uint)(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam\ActiveProcess","ActiveUser",0) as int? ?? 0));
        if(user==0){
            var file=Path.Combine(steam,"config","loginusers.vdf");
            if(!File.Exists(file))return "";
            user = ResolveOfflineAccount(File.ReadAllText(file), Path.Combine(steam, "userdata"));
        }
        var path=Path.Combine(steam,"userdata",user.ToString(),"config");
        return user!=0&&Directory.Exists(path)?path:"";
    }

    internal static uint ResolveOfflineAccount(string loginUsersVdf, string userdataRoot)
    {
        var candidates = new List<(uint Id32, bool MostRecent, bool AutoLogin, long Timestamp)>();
        foreach (Match m in Regex.Matches(loginUsersVdf, "\"(7656\\d{13})\"\\s*\\{([^}]+)\\}"))
        {
            if (!ulong.TryParse(m.Groups[1].Value, out ulong id64)) continue;
            uint id32 = unchecked((uint)id64);
            if (id32 == 0) continue;
            if (!string.IsNullOrEmpty(userdataRoot) && !Directory.Exists(Path.Combine(userdataRoot, id32.ToString(), "config")))
                continue;
            string block = m.Groups[2].Value;
            bool mostRecent = Regex.IsMatch(block, "\"MostRecent\"\\s*\"1\"", RegexOptions.IgnoreCase);
            bool autoLogin = Regex.IsMatch(block, "\"AutoLogin\"\\s*\"1\"", RegexOptions.IgnoreCase);
            long ts = 0;
            var tm = Regex.Match(block, "\"timestamp\"\\s*\"(\\d+)\"", RegexOptions.IgnoreCase);
            if (tm.Success) long.TryParse(tm.Groups[1].Value, out ts);
            candidates.Add((id32, mostRecent, autoLogin, ts));
        }
        if (candidates.Count == 0) return 0;
        var picked = candidates
            .OrderByDescending(c => c.MostRecent)
            .ThenByDescending(c => c.AutoLogin)
            .ThenByDescending(c => c.Timestamp)
            .First();
        return picked.Id32;
    }

    static string NormalizeName(string s) => Regex.Replace((s ?? "").ToLowerInvariant(), @"[^a-z0-9]+", "");

    static bool SameGameFolder(string? exeA, string? folderB)
    {
        if (string.IsNullOrWhiteSpace(exeA) || string.IsNullOrWhiteSpace(folderB)) return false;
        try
        {
            string dirA = Path.GetFullPath(Path.GetDirectoryName(exeA.Trim('"')) ?? "").TrimEnd('\\');
            string dirB = Path.GetFullPath(folderB.Trim('"')).TrimEnd('\\');
            if (dirA.Length == 0 || dirB.Length == 0) return false;
            return string.Equals(dirA, dirB, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    static string ResolveLauncherExe(string? overrideExe = null)
    {
        if (!string.IsNullOrWhiteSpace(overrideExe) && File.Exists(overrideExe)) return overrideExe;
        string? proc = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(proc)
            && Path.GetFileName(proc).Equals("OpenSmash.Friends.exe", StringComparison.OrdinalIgnoreCase)
            && File.Exists(proc))
            return proc;
        return "";
    }

    internal static string EnsureTrayShim(string? shimSourcePath = null)
    {
        try
        {
            string src = shimSourcePath ?? "";
            if (string.IsNullOrWhiteSpace(src) || !File.Exists(src))
            {
                string? proc = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(proc))
                {
                    string appDir = Path.GetDirectoryName(proc) ?? "";
                    string addonDir = Path.GetDirectoryName(appDir) ?? "";
                    string cand = Path.Combine(addonDir, "steam", "LuminaLaunch.cs");
                    if (File.Exists(cand)) src = cand;
                }
            }
            if (string.IsNullOrWhiteSpace(src) || !File.Exists(src)) return "";
            string outDir = Path.Combine(FriendsPlace.Folder, "steam");
            Directory.CreateDirectory(outDir);
            string outExe = Path.Combine(outDir, "LuminaLaunch.exe");
            string stamp = Path.Combine(outDir, "LuminaLaunch.sha256");
            string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(src)));
            if (File.Exists(outExe) && File.Exists(stamp) && string.Equals(File.ReadAllText(stamp).Trim(), hash, StringComparison.OrdinalIgnoreCase))
                return outExe;
            string csc = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Microsoft.NET\Framework64\v4.0.30319\csc.exe");
            if (!File.Exists(csc)) return File.Exists(outExe) ? outExe : "";
            string tmpExe = outExe + "." + Guid.NewGuid().ToString("N") + ".new";
            var psi = new ProcessStartInfo(csc, $"/nologo /target:winexe /optimize+ /out:\"{tmpExe}\" \"{src}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi);
            if (p == null) return File.Exists(outExe) ? outExe : "";
            p.WaitForExit(30000);
            if (p.ExitCode == 0 && File.Exists(tmpExe))
            {
                File.Move(tmpExe, outExe, true);
                File.WriteAllText(stamp, hash, Encoding.ASCII);
                return outExe;
            }
            if (File.Exists(tmpExe)) File.Delete(tmpExe);
        }
        catch { }
        return "";
    }

    public static bool Play(GameEntry game)
    {
        if(!GameIndex.Live)return false;
        EnsureReadyLoaded();
        try {
            ulong id=game.SteamId;
            if(id==0 && !Ready.TryGetValue(Account()+"|"+game.Id,out id))return false;
            Process.Start(new ProcessStartInfo("steam://rungameid/"+id){UseShellExecute=true})?.Dispose();
            return true;
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){return false;}
    }
    static bool Running(){
        var clients=Process.GetProcessesByName("steam");
        foreach(var p in clients)p.Dispose();
        return clients.Length>0;
    }
    static uint Shortcut(string key)=>BitConverter.ToUInt32(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes("Lumina Play|"+key)))|0x80000000u;
    static string Quote(string s)=>"\""+Regex.Replace(s,@"(\\*)""",@"$1$1\""").TrimEnd('\\')+new string('\\',2*(s.Length-s.TrimEnd('\\').Length))+"\"";
    static string Zero(BinaryReader reader){
        var bytes=new List<byte>();
        for(byte b;(b=reader.ReadByte())!=0;)bytes.Add(b);
        return Encoding.UTF8.GetString(bytes.ToArray());
    }
    static (int Start,int End) Map(BinaryReader reader,Dictionary<string,string> fields,int depth=0){
        (int Start,int End) name = default;
        if(depth>12)throw new InvalidDataException();
        for(byte type;(type=reader.ReadByte())!=8;){
            var key=Zero(reader);
            switch(type){
                case 0: Map(reader,new(),depth+1);break;
                case 1:
                    int start = (int)reader.BaseStream.Position;
                    fields[key]=Zero(reader);
                    if (key.Equals("AppName",StringComparison.OrdinalIgnoreCase))
                        name = (start,(int)reader.BaseStream.Position);
                    break;
                case 2: fields[key]=reader.ReadUInt32().ToString();break;
                case 7: reader.ReadUInt64();break;
                default: throw new InvalidDataException();
            }
        }
        return name;
    }
    static byte[] Entry(uint id,string title,string exe,string dir,string args){
        using var stream=new MemoryStream();
        using var writer=new BinaryWriter(stream);
        void String(string key,string value){writer.Write((byte)1);writer.Write(Encoding.UTF8.GetBytes(key+"\0"+value+"\0"));}
        void Number(string key,uint value){writer.Write((byte)2);writer.Write(Encoding.UTF8.GetBytes(key+"\0"));writer.Write(value);}
        Number("appid",id);String("AppName",title);String("Exe",Quote(exe));String("StartDir",Quote(dir));
        String("LaunchOptions",args);String("icon","");String("ShortcutPath","");
        Number("IsHidden",0);Number("AllowDesktopConfig",1);Number("AllowOverlay",1);Number("OpenVR",0);Number("LastPlayTime",0);
        writer.Write("\0tags\0\u00010\0Lumina Play\0\b\b"u8);
        return stream.ToArray();
    }
    static (byte[]? Data, string Ext) FindCachedHeroArt(string gameTitle)
    {
        if (string.IsNullOrWhiteSpace(gameTitle)) return (null, "");
        try
        {
            var autoDir = Path.Combine(FriendsPlace.Folder, "covers", "auto");
            var info = CoverArt.ReadInfo(FriendsPlace.Folder, gameTitle);
            string url = CatalogExtras.About(gameTitle)?.Hero ?? "";
            if (url.Length == 0 && info is { AppId: > 0 })
                url = $"https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/{info.AppId}/library_hero.jpg";
            if (url.Length > 0)
            {
                string heroKey = CoverArt.HeroCacheKey(url);
                foreach (string hExt in new[] { ".jpg", ".png" })
                {
                    string candidate = Path.Combine(autoDir, heroKey + hExt);
                    if (File.Exists(candidate) && new FileInfo(candidate).Length <= CoverArt.MaxImageBytes)
                    {
                        var hBytes = File.ReadAllBytes(candidate);
                        if (CoverArt.ValidateImage(hBytes, out string validExt)) return (hBytes, validExt);
                    }
                }
            }
        }
        catch { }
        return (null, "");
    }
    static void Art(string config,uint id,string cover,string gameTitle=""){
        byte[]? data = null;
        string ext = "";
        if (File.Exists(cover) && Path.GetExtension(cover).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png"
            && new FileInfo(cover).Length <= CoverArt.MaxImageBytes)
        {
            var bytes = File.ReadAllBytes(cover);
            if (CoverArt.ValidateImage(bytes, out ext)) data = bytes;
        }
        var (heroBytes, heroExt) = FindCachedHeroArt(gameTitle);
        if (data == null && heroBytes == null) return;
        var grid=Directory.CreateDirectory(Path.Combine(config,"grid")).FullName;

        // Only replace art whose exact bytes are recorded as ours.
        string markerFile = Path.Combine(grid, "lumina_placeholders.txt");
        var placeholders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try { if (File.Exists(markerFile)) foreach (var l in File.ReadAllLines(markerFile)) if (!string.IsNullOrWhiteSpace(l)) placeholders.Add(l.Trim()); } catch { }
        bool markersChanged = false;
        static string Marker(string file, byte[] bytes) =>
            Path.GetFileName(file) + "|" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));

        foreach (string suffix in new[] { "p", "", "_hero" })
        {
            bool wide = suffix != "p";
            bool realHero = wide && heroBytes != null;
            var payload = realHero ? heroBytes : data;
            if (payload == null) continue;
            string target = Path.Combine(grid, id + suffix + (realHero ? heroExt : ext));
            var existing = Directory.EnumerateFiles(grid, id + suffix + ".*").ToList();
            string? old = existing.FirstOrDefault();
            string? marker = null;
            if (old != null)
            {
                if (existing.Count != 1 || (wide && !realHero) || new FileInfo(old).Length > CoverArt.MaxImageBytes) continue;
                marker = Marker(old, File.ReadAllBytes(old));
                if (!placeholders.Contains(marker) || marker == Marker(target, payload)) continue;
            }
            string stage = Path.Combine(grid, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllBytes(stage, payload);
                if (string.Equals(old, target, StringComparison.OrdinalIgnoreCase)) File.Replace(stage, target, null);
                else
                {
                    File.Move(stage, target);
                    if (old != null) File.Delete(old);
                }
                if (marker != null) placeholders.Remove(marker);
                if (!realHero) placeholders.Add(Marker(target, payload));
                markersChanged = true;
            }
            catch (IOException) { }
            finally { if (File.Exists(stage)) File.Delete(stage); }
        }
        if (markersChanged)
        {
            try { File.WriteAllLines(markerFile, placeholders.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)); } catch { }
        }
    }
    public static string Sync(GameEntry[] games){
        if (!IsAutoSyncEnabled()) return "Steam sync disabled";
        try{
            var config=Account();
            if(!GameIndex.Live || !OperatingSystem.IsWindows() || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_STEAM"))
                || !File.Exists(Path.Combine(GameIndex.Steam,"steam.exe"))) return "Steam account unavailable";
            using var gate=new Mutex(false,@"Local\LuminaPlayLibrarySync");
            try{if(!gate.WaitOne(0))return "Steam sync in progress";}catch(AbandonedMutexException){}
            try {
                // Resolve paths from Steam's own account directories, never from a queued write destination.
                if (!Running() && ReadQueue().Count > 0) {
                    var users = Path.Combine(GameIndex.Steam, "userdata");
                    if (Directory.Exists(users))
                        foreach (var user in Directory.EnumerateDirectories(users)) {
                            var other = Path.Combine(user, "config");
                            if (!uint.TryParse(Path.GetFileName(user), out uint uid) || uid == 0 ||
                                !Directory.Exists(other) || SameAccount(other,config) || !ReadQueue().Any(q=>SameAccount(q.AccountConfig,other))) continue;
                            try { Merge(other, Array.Empty<GameEntry>(), Running); }
                            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { /* leave this account pending */ }
                        }
                }
                return config.Length==0 ? "Steam account unavailable" : Merge(config,games,Running);
            } finally{gate.ReleaseMutex();}
        }catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException){return "Steam sync deferred · "+e.Message;}
    }
    static bool SameAccount(string a, string b) => string.Equals(a,b,StringComparison.OrdinalIgnoreCase);

    static string Target(string exe, string options)
    {
        if (!string.Equals(Path.GetFileName(exe), "LuminaLaunch.exe", StringComparison.OrdinalIgnoreCase)) return exe;
        var target = Regex.Match(options, @"^(?:--lumina ""[^""]+"" )?--target ""([^""]+)"" --dir ");
        return target.Success ? target.Groups[1].Value : "";
    }

    sealed record ParsedShortcut(string IndexKey, uint AppId, Dictionary<string,string> Fields, int StartOffset, int EndOffset, int NameStart=0, int NameEnd=0);

    static string Merge(string config,GameEntry[] games,Func<bool> clientOpen)=>Merge(config,games,clientOpen,null,null);

    internal static string Merge(string config,GameEntry[] games,Func<bool> clientOpen,string? launcherExeOverride,string? shimSourceOverride){
        EnsureReadyLoaded();
        var path=Path.Combine(config,"shortcuts.vdf");
        byte[] before=File.Exists(path)?File.ReadAllBytes(path):"\0shortcuts\0\b\b"u8.ToArray();
        using var input=new MemoryStream(before);
        using var reader=new BinaryReader(input);
        if(reader.ReadByte()!=0||Zero(reader)!="shortcuts")throw new InvalidDataException();
        int headerEnd = (int)input.Position;
        var parsedList = new List<ParsedShortcut>();
        var entries=new Dictionary<uint,ParsedShortcut>();
        var indexes=new HashSet<string>();
        while(reader.ReadByte()==0){
            int start = (int)input.Position - 1;
            string idxKey = Zero(reader);
            indexes.Add(idxKey);
            var fields=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            var name = Map(reader,fields);
            int end = (int)input.Position;
            uint number = uint.TryParse(fields.GetValueOrDefault("appid"), out uint parsed) ? parsed : 0;
            var ps = new ParsedShortcut(idxKey, number, fields, start, end, name.Start, name.End);
            parsedList.Add(ps);
            if(number != 0 && !entries.TryAdd(number,ps)) throw new InvalidDataException("Duplicate Steam shortcut ID");
        }
        if(input.Position!=before.Length-1||before[^2]!=8||before[^1]!=8)throw new InvalidDataException();
        bool running=clientOpen();
        var pending=new List<(string Key,uint Id)>();
        var queue = ReadQueue();
        var queuedItems = queue.Where(q => !SameAccount(q.AccountConfig, config)).ToList();
        var backlog = queue.Where(q => SameAccount(q.AccountConfig, config)).GroupBy(q=>q.GameId).Select(g=>g.Last()).ToList();
        var appended=new List<byte[]>();
        var replacements=new Dictionary<uint,byte[]>();
        int index=0,waiting=0,skipped=0;

        string launcherExe = ResolveLauncherExe(launcherExeOverride);
        string trayShimExe = EnsureTrayShim(shimSourceOverride);
        if (launcherExe.Length == 0 && backlog.FirstOrDefault(q=>q.GameId=="lumina-play") is { } launch) {
            if (File.Exists(launch.Exe)) launcherExe = launch.Exe;
            else queuedItems.Add(launch);
        }

        // 1. Ensure LUMINA Play itself has a dedicated separate Steam shortcut (preserving existing entry untouched).
        if (!string.IsNullOrEmpty(launcherExe))
        {
            var existingLumina = entries.FirstOrDefault(pair =>
            {
                string ex = pair.Value.Fields.GetValueOrDefault("exe")?.Trim('"') ?? "";
                string nm = pair.Value.Fields.GetValueOrDefault("AppName") ?? "";
                return Path.GetFileName(ex).Equals("OpenSmash.Friends.exe", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(nm.Trim(), "LUMINA Play", StringComparison.OrdinalIgnoreCase);
            });
            string lumKey = config + "|lumina-play";
            if (existingLumina.Key != 0)
            {
                Ready[lumKey] = ((ulong)existingLumina.Key << 32) | 0x02000000;
            }
            else if (running)
            {
                waiting++;
                queuedItems.Add(new QueuedSyncItem("lumina-play", "LUMINA Play", launcherExe, Path.GetDirectoryName(launcherExe) ?? "", "--show", "", config, DateTime.UtcNow));
            }
            else
            {
                uint lumId = Shortcut("lumina-play-launcher");
                while (entries.ContainsKey(lumId)) lumId = lumId == uint.MaxValue ? 0x80000000u : lumId + 1;
                while (!indexes.Add(index.ToString())) index++;
                using var ms = new MemoryStream();
                ms.Write(Encoding.UTF8.GetBytes("\0" + index++ + "\0"));
                string lumDir = Path.GetDirectoryName(launcherExe) ?? "";
                var body = Entry(lumId, "LUMINA Play", launcherExe, lumDir, "--show");
                ms.Write(body, 0, body.Length);
                appended.Add(ms.ToArray());
                pending.Add((lumKey, lumId));
                entries[lumId] = new ParsedShortcut("", lumId, new(StringComparer.OrdinalIgnoreCase) { ["exe"] = launcherExe, ["AppName"] = "LUMINA Play", ["LaunchOptions"] = "--show" }, 0, 0);
            }
        }

        var requests = new List<(QueuedSyncItem Item,string Original,bool Emulator,string Direct,string Options)>();
        foreach(var g in games){
            if(g.SteamId!=0)continue;
            if(g.Id=="smash")continue;
            if(g.FilesLost){skipped++;continue;}
            bool classic=g.Id.StartsWith("classic|");
            var emulator=classic||g.Kind.StartsWith("Switch");
            string exe=classic?Path.Combine(FriendsPlace.Folder,"emulators","Mesen-2.1.1","Mesen.exe"):emulator?g.Emulator:g.File;
            if(!File.Exists(exe)||!File.Exists(g.File)){skipped++;continue;}
            var args=classic?Quote(g.File):emulator?(Path.GetFileName(exe).Equals("ryujinx.exe",StringComparison.OrdinalIgnoreCase)?"--fullscreen ":"-f -g ")+Quote(g.File):string.Join(" ",g.Args.Select(Quote));
            if(g.Env.Count>0&&!emulator){skipped++;continue;}
            string cleanTitle = GameIndex.Title(g.Name);
            if (string.IsNullOrWhiteSpace(cleanTitle)) cleanTitle = g.Name;
            string dir = emulator ? Path.GetDirectoryName(exe)! : g.Folder;

            // Route newly created non-Steam shortcuts through the tray-wake shim when available so Path 1
            // launches the game promptly while starting/keeping LUMINA Play in the system tray.
            bool useShim = !string.IsNullOrEmpty(trayShimExe) && File.Exists(trayShimExe);
            string launchExe = useShim ? trayShimExe : exe;
            string launchDir = dir;
            string launchArgs = useShim
                ? (string.IsNullOrEmpty(launcherExe) ? "" : $"--lumina {Quote(launcherExe)} ") + $"--target {Quote(exe)} --dir {Quote(dir)}" + (string.IsNullOrWhiteSpace(args) ? "" : " -- " + args)
                : args;

            requests.Add((new QueuedSyncItem(g.Id, cleanTitle, launchExe, launchDir, launchArgs, g.Cover, config, DateTime.UtcNow), g.Name, emulator, exe, args));
        }
        foreach (var old in backlog) {
            if (old.GameId=="lumina-play" || requests.Any(r=>r.Item.GameId==old.GameId)) continue;
            string target = Target(old.Exe, old.Args);
            if (!File.Exists(old.Exe) || !File.Exists(target)) { queuedItems.Add(old); continue; }
            int split = old.Args.IndexOf(" -- ", StringComparison.Ordinal);
            string options = target==old.Exe ? old.Args : split<0 ? "" : old.Args[(split+4)..];
            requests.Add((old,old.Title,old.GameId.StartsWith("classic|") || options.Length>0,target,options));
        }
        foreach (var (item,original,emulator,exe,args) in requests) {
            string cleanTitle=item.Title, launchExe=item.Exe, launchDir=item.StartDir, dir=launchDir, launchArgs=item.Args;
            bool useShim = !string.Equals(launchExe,exe,StringComparison.OrdinalIgnoreCase);
            string key=config+"|"+item.GameId;
            uint id=Shortcut(item.GameId);
            Ready.TryRemove(key,out _);
            if(entries.TryGetValue(id,out var saved)){
                string savedExe = saved.Fields.GetValueOrDefault("exe")?.Trim('"') ?? "";
                string savedOpts = saved.Fields.GetValueOrDefault("LaunchOptions", "");
                bool exactDirect = string.Equals(savedExe, exe, StringComparison.OrdinalIgnoreCase) && savedOpts == args;
                bool exactShim = useShim && string.Equals(savedExe, launchExe, StringComparison.OrdinalIgnoreCase) && savedOpts == launchArgs;
                if(!exactDirect && !exactShim){skipped++;continue;}
                if (saved.EndOffset == 0) { pending.Add((key,id)); continue; }
                Ready[key]=((ulong)id<<32)|0x02000000;
                // Reconcile dirty/stale owned AppName safely when Steam is closed
                if (!string.Equals(saved.Fields.GetValueOrDefault("AppName"), cleanTitle, StringComparison.Ordinal))
                {
                    if (running) { waiting++; queuedItems.Add(item); }
                    else if (saved.NameStart > 0 && !cleanTitle.Contains('\0'))
                        replacements[id] = Encoding.UTF8.GetBytes(cleanTitle + "\0");
                }
            }else{
                // 1. Exact exe + args match (either direct or shim-routed)
                var prior=entries.FirstOrDefault(pair=>{
                    string pe = pair.Value.Fields.GetValueOrDefault("exe")?.Trim('"') ?? "";
                    string po = pair.Value.Fields.GetValueOrDefault("LaunchOptions", "");
                    return (string.Equals(pe, exe, StringComparison.OrdinalIgnoreCase) && po == args)
                        || (useShim && string.Equals(pe, launchExe, StringComparison.OrdinalIgnoreCase) && po == launchArgs);
                });
                // 2. Conservative fallback for non-emulator PC/Recomp games (e.g. fefw-launcher.exe vs fefw.exe in same folder + same normalized title)
                if (prior.Key == 0 && !emulator)
                {
                    string normTitle = NormalizeName(cleanTitle);
                    string normOrig = NormalizeName(original);
                    prior = entries.FirstOrDefault(pair =>
                    {
                        string pe = pair.Value.Fields.GetValueOrDefault("exe")?.Trim('"') ?? "";
                        string pn = NormalizeName(pair.Value.Fields.GetValueOrDefault("AppName") ?? "");
                        return SameGameFolder(Target(pe, pair.Value.Fields.GetValueOrDefault("LaunchOptions", "")), dir) && pn.Length > 0 && (pn == normTitle || pn == normOrig);
                    });
                }
                if (prior.Key != 0) {
                    if (prior.Value.EndOffset == 0) pending.Add((key,prior.Key));
                    else Ready[key]=((ulong)prior.Key<<32)|0x02000000;
                    Art(config,prior.Key,item.Cover,cleanTitle);
                    continue;
                }
                if(running){
                    waiting++;
                    queuedItems.Add(item);
                    continue;
                }
                while(!indexes.Add(index.ToString()))index++;
                using var ms = new MemoryStream();
                ms.Write(Encoding.UTF8.GetBytes("\0" + index++ + "\0"));
                var body = Entry(id, cleanTitle, launchExe, launchDir, launchArgs);
                ms.Write(body, 0, body.Length);
                appended.Add(ms.ToArray());
                pending.Add((key,id));
                entries[id] = new ParsedShortcut("", id, new(StringComparer.OrdinalIgnoreCase) { ["exe"] = launchExe, ["AppName"] = cleanTitle, ["LaunchOptions"] = launchArgs }, 0, 0);
            }
            Art(config,id,item.Cover,cleanTitle);
        }
        if(pending.Count>0 || replacements.Count>0){
            using var output=new MemoryStream();
            output.Write(before, 0, headerEnd);
            foreach (var ps in parsedList)
            {
                if (ps.AppId != 0 && replacements.TryGetValue(ps.AppId, out var rep))
                {
                    output.Write(before, ps.StartOffset, ps.NameStart - ps.StartOffset);
                    output.Write(rep, 0, rep.Length);
                    output.Write(before, ps.NameEnd, ps.EndOffset - ps.NameEnd);
                }
                else
                {
                    output.Write(before, ps.StartOffset, ps.EndOffset - ps.StartOffset);
                }
            }
            foreach (var chunk in appended) output.Write(chunk, 0, chunk.Length);
            output.Write("\b\b"u8);
            string tmp=path+"."+Guid.NewGuid().ToString("N")+".new";
            try {
            File.WriteAllBytes(tmp,output.ToArray());
            if(clientOpen()||File.Exists(path)&&!File.ReadAllBytes(path).SequenceEqual(before))return "Steam changed · retrying later";
            if(File.Exists(path))File.Replace(tmp,path,path+".lumina.bak");else File.Move(tmp,path);
            } finally {if(File.Exists(tmp))File.Delete(tmp);}
            foreach(var item in pending)Ready[item.Key]=((ulong)item.Id<<32)|0x02000000;
        }
        // Persist matched Ready mappings and deferred sync queue to disk
        SaveReadyMap();
        WriteQueue(queuedItems);
        if (waiting>0) return $"{waiting} queued until Steam closes" + (skipped>0 ? $" · {skipped} skipped" : "");
        return skipped>0 ? $"Steam sync · {skipped} skipped" : "Steam library synced";
    }
}
