// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace OpenSmash.FriendsCore;

public static class GameIndex
{
    public static bool Live => OperatingSystem.IsWindows() && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("OSF_LIBRARY_DATA")) &&
        string.IsNullOrEmpty(Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_DIR"));
    public static string Steam => Live && OperatingSystem.IsWindows() ? Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam","SteamPath","") as string ?? "" : "";
    static readonly Regex NoiseTailRegex = new(
        @"(?i)\s*(?:[-–—|, ]+|\[|\()+(?:v\d+(?:\.\d+)*\b|build\s*\d+|fitgirl(?: repacks?)?|elamigos|gamedrive|dodi(?: repacks?)?|steamrip|nxbrew|romslab|ziperto|sakura\s*shop|win64-shipping|recomp(?:iled|ilation)?\b|(?:nsp|xci|nsz|xcz)\b|free\s+download|full\s+unlocked|portable|repack|pc\s*edition|pc\b).*$",
        RegexOptions.Compiled);

    static readonly Regex EditionGroupNoiseRegex = new(
        @"(?i)\b(?:legacy|enhanced|remastered|complete\s+edition|deluxe\s+edition|ultimate\s+edition|definitive\s+edition|goty|game\s+of\s+the\s+year|gold\s+edition|standard\s+edition|pc|windows|repack|portable|unlocked|multi\d*|incl\s+dlcs?|all\s+dlcs?)\b",
        RegexOptions.Compiled);

    public static string Title(string source)
    {
        if (string.IsNullOrWhiteSpace(source)) return source;
        string raw = System.Net.WebUtility.HtmlDecode(source).Replace('_', ' ').Trim();

        // Handle slash-separated aliases like "GTA 6 / Grand Theft Auto VI" or "Grand Theft Auto V / GTA 5 (Legacy)"
        if (raw.Contains(" / ") || raw.Contains(" | "))
        {
            var parts = raw.Split(new[] { " / ", " | " }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            string best = "";
            foreach (string part in parts)
            {
                string cleaned = CleanSingleTitle(part);
                if (cleaned.Length == 0) continue;
                bool cleanedFull = !Regex.IsMatch(cleaned, @"^(?i)gta\b");
                bool bestFull = best.Length > 0 && !Regex.IsMatch(best, @"^(?i)gta\b");
                if (best.Length == 0 || (cleanedFull && !bestFull) || (cleanedFull == bestFull && cleaned.Length > best.Length))
                    best = cleaned;
            }
            if (best.Length > 0) raw = best;
        }
        else
        {
            raw = CleanSingleTitle(raw);
        }

        if (raw.Length == 0) return source.Trim();
        return raw.ToLowerInvariant() switch
        {
            "heylisten" or "ship of harkinian" => "The Legend of Zelda: Ocarina of Time",
            "2 ship 2 harkinian" or "zelda64recompiled" => "The Legend of Zelda: Majora's Mask",
            "spaghettikart" => "Mario Kart 64",
            "mkw" => "Mario Kart World",
            "splat2recomp" => "Splatoon 2",
            "project lumen etherion" => "Paper Mario: Color Splash",
            "gta 6" or "gta vi" or "gtavi" or "grand theft auto 6" => "Grand Theft Auto VI",
            "gta 5" or "gta v" or "gtav" or "grand theft auto 5" => "Grand Theft Auto V",
            "gta 4" or "gta iv" or "gtaiv" or "grand theft auto 4" => "Grand Theft Auto IV",
            _ => raw
        };
    }

    static string CleanSingleTitle(string input)
    {
        string s = NoiseTailRegex.Replace(input, "").Trim(' ', '-', '–', '—', '[', ']', '(', ')', '/', '|');
        // Strip trailing parenthetical platform/alias/edition tags, including unclosed "(" left after suffix stripping
        s = Regex.Replace(s, @"(?i)\s*[\(\[](?:pc|win\d*|x64|repack|portable|free\s*download|gta\s*\d+|gta\s*[ivx]+)[\)\]]?\s*$", "").Trim(' ', '-', '–', '—');
        // Strip dangling "– The" / ": The" / "The" left when upstream titles truncate "The Definitive/Complete Edition"
        s = Regex.Replace(s, @"(?i)(?:[\s:\-–—]+the)+\s*$", "").Trim(' ', '-', '–', '—', ':', '+');
        s = Regex.Replace(s, @"\s{2,}", " ").Trim();
        return s;
    }

    /// <summary>
    /// Canonical deduplication key that merges alias/edition duplicates (e.g. "GTA 6 / Grand Theft Auto VI - PC"
    /// and "Grand Theft Auto VI", or "Grand Theft Auto V Enhanced" and "GTA 5 Legacy") into one clean catalog entry
    /// while preserving sequel numbers and distinct spin-offs (Vice City vs Vice City Stories, IV vs V vs VI).
    /// </summary>
    public static string CanonicalGroupKey(string displayTitle)
    {
        if (string.IsNullOrWhiteSpace(displayTitle)) return "";
        string s = Title(displayTitle)
            .Replace("\u2122", "").Replace("\u00ae", "").Replace("\u00a9", "")
            .Replace("’", "").Replace("'", "").Replace("`", "");
        s = Regex.Replace(s, @"\([^)]*\)|\[[^\]]*\]|\([^)]*$|\[[^\]]*$", " ");
        s = EditionGroupNoiseRegex.Replace(s, " ");
        // Expand common franchise abbreviations before tokenizing
        s = Regex.Replace(s, @"(?i)\bgtavi\b", "grand theft auto 6");
        s = Regex.Replace(s, @"(?i)\bgtav\b", "grand theft auto 5");
        s = Regex.Replace(s, @"(?i)\bgtaiv\b", "grand theft auto 4");
        s = Regex.Replace(s, @"(?i)\bgta\b", "grand theft auto");
        s = Regex.Replace(s, @"(?i)\brdr2\b", "red dead redemption 2");
        s = Regex.Replace(s, @"(?i)\brdr\b", "red dead redemption");
        s = Regex.Replace(s, @"[^\p{L}\p{N}]+", " ").Trim().ToLowerInvariant();
        if (s.Length == 0) return "";
        var tokens = s.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        while (tokens.Count > 1 && tokens[^1] == "the") tokens.RemoveAt(tokens.Count - 1);
        for (int i = 1; i < tokens.Count; i++)
        {
            tokens[i] = tokens[i] switch
            {
                "ii" => "2", "iii" => "3", "iv" => "4", "v" => "5", "vi" => "6",
                "vii" => "7", "viii" => "8", "ix" => "9", "x" => "10",
                "xi" => "11", "xii" => "12", "xiii" => "13", "xiv" => "14", "xv" => "15", "xvi" => "16",
                _ => tokens[i]
            };
        }
        return string.Join(' ', tokens);
    }

    public static bool IsGtaSixTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return false;
        string key = CanonicalGroupKey(title);
        return key == "grand theft auto 6" || key.StartsWith("grand theft auto 6 ", StringComparison.Ordinal);
    }

    /// <summary>Fast genre inference for catalog filtering (checks local metadata first, falls back to title/platform cues).</summary>
    public static string InferCatalogGenre(string title, string platform, string? cachedGenre = null)
    {
        if (!string.IsNullOrWhiteSpace(cachedGenre))
        {
            string g = cachedGenre.Split(',', '/', ';')[0].Trim();
            if (g.Length > 0 && !g.Equals("Unclassified", StringComparison.OrdinalIgnoreCase)) return NormalizeGenreBucket(g);
        }
        string t = title.ToLowerInvariant();
        if (Regex.IsMatch(t, @"\b(kart|racing|race|forza|need for speed|gran turismo|f1\b|dirt|rally|drift|riders republic|air riders|assetto|burnout|supercar)\b")) return "Racing";
        if (Regex.IsMatch(t, @"\b(smash|street fighter|tekken|mortal kombat|guilty gear|marvel vs|fighting|dragon ball|brawl|soulcalibur|king of fighters)\b")) return "Fighting";
        if (Regex.IsMatch(t, @"\b(simulator|sim\b|tycoon|farming|cleaner|shop|builder|city skylines|factorio|planet coaster|train|flight|reentry)\b")) return "Simulation";
        if (Regex.IsMatch(t, @"\b(horror|resident evil|silent hill|halloween|outlast|amnesia|dead space|alien|phasmophobia|layers of fear|abyss)\b")) return "Horror";
        if (Regex.IsMatch(t, @"\b(call of duty|battlefield|halo|doom|counter-strike|splatoon|shooter|sniper|borderlands|far cry|metro|wolfenstein|titanfall|payday)\b")) return "Shooter";
        if (Regex.IsMatch(t, @"\b(rpg|final fantasy|persona|witcher|elder scrolls|skyrim|fallout|baldurs|diablo|pokemon|xenoblade|dragon quest|fire emblem|kingdom hearts|elden ring|dark souls|cyberpunk|masquerade|metaphor)\b")) return "RPG";
        if (Regex.IsMatch(t, @"\b(tennis|fifa|nba|nfl|madden|mlb|nhl|golf|wwe|ufc|skate|tony hawk|soccer|football|basketball|sports)\b")) return "Sports";
        if (Regex.IsMatch(t, @"\b(mario|sonic|kirby|donkey kong|celeste|hollow knight|rayman|crash bandicoot|spyro|astro|metroid|ori |cuphead|platform)\b")) return "Platformer";
        if (Regex.IsMatch(t, @"\b(civilization|total war|age of empires|starcraft|xcom|strategy|tactics|command|crusader|hearts of iron|stellaris|anno )\b")) return "Strategy";
        if (Regex.IsMatch(t, @"\b(zelda|uncharted|tomb raider|red dead|grand theft auto|gta|assassin|god of war|spider-man|batman|horizon|last of us|ghost of|metal gear|yakuza|hell is us)\b")) return "Action-Adventure";
        if (platform == "NES") return "Classic";
        return "Action";
    }

    static string NormalizeGenreBucket(string raw)
    {
        string g = raw.ToLowerInvariant();
        if (g.Contains("racing") || g.Contains("driving")) return "Racing";
        if (g.Contains("fight")) return "Fighting";
        if (g.Contains("sim")) return "Simulation";
        if (g.Contains("horror") || g.Contains("survival")) return "Horror";
        if (g.Contains("shoot") || g.Contains("fps")) return "Shooter";
        if (g.Contains("rpg") || g.Contains("role")) return "RPG";
        if (g.Contains("sport")) return "Sports";
        if (g.Contains("platform")) return "Platformer";
        if (g.Contains("strat") || g.Contains("tactic")) return "Strategy";
        if (g.Contains("adventure")) return "Action-Adventure";
        if (g.Contains("indie") || g.Contains("casual") || g.Contains("puzzle")) return "Indie";
        return "Action";
    }
    public static string Platform(GameEntry g) => g.Kind!="Recomp" ? g.Kind : g.Name switch {
        "Mario Kart World" or "Mario Tennis Fever" or "Kirby Air Riders" or "Donkey Kong Bananza"=>"Switch 2",
        "Super Smash Bros. Ultimate" or "Splatoon 2" or "The Legend of Zelda: Tears of the Kingdom"=>"Switch",
        "Mario Kart 64" or "The Legend of Zelda: Ocarina of Time" or "The Legend of Zelda: Majora's Mask"=>"Nintendo 64",
        "Paper Mario: Color Splash"=>"Wii U",_=>"Recomp" };
    public static string Category(GameEntry g) => g.Name switch {
        "Mario Kart World" or "Mario Kart 64" or "Kirby Air Riders"=>"Racing","Mario Tennis Fever"=>"Sports",
        "Super Smash Bros. Ultimate"=>"Fighting","Splatoon 2"=>"Shooter",_ when g.Name.StartsWith("The Legend of Zelda:")=>"Adventure",
        _=>CoverArt.ReadInfo(FriendsPlace.Folder,g.Name)?.Genre is {Length:>0} genre ? genre : "Unclassified" };

    static string[] Files(string dir,string pattern)
    {
        try {return Directory.GetFiles(dir,pattern);} catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException){return Array.Empty<string>();}
    }
    public static void Discover(List<GameEntry> games)
    {
        var steam=Steam;
        var roots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(steam)) {
            roots.Add(steam);
            var vdf=Path.Combine(steam,"steamapps","libraryfolders.vdf");
            try { foreach(Match m in Regex.Matches(File.ReadAllText(vdf),""" "path"\s+"([^"]+)" """.Trim()))
                if(Path.IsPathFullyQualified(m.Groups[1].Value)) roots.Add(m.Groups[1].Value.Replace(@"\\",@"\")); }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        }
        foreach(var root in roots)
        foreach(var file in Files(Path.Combine(root,"steamapps"),"appmanifest_*.acf"))
        try {
            var text=File.ReadAllText(file);
            string Field(string name)=>Regex.Match(text,"\""+name+"\"\\s+\"([^\"]+)\"",RegexOptions.IgnoreCase).Groups[1].Value;
            if(!uint.TryParse(Field("appid"),out var id)||!int.TryParse(Field("StateFlags"),out var flags)||(flags&4)==0)continue;
            string dir=Field("installdir"), title=Field("name");
            if(dir.Length==0||dir!=Path.GetFileName(dir)||dir is "." or ".."||title.Length==0||title.Contains("Steamworks Common"))continue;
            var folder=Path.Combine(root,"steamapps","common",dir);
            if(!Directory.Exists(folder)||games.Any(g=>g.SteamId==id))continue;
            var art=Path.Combine(steam,"appcache","librarycache");
            var cover=Files(Path.Combine(art,id.ToString()),"library_600x900*.jpg").FirstOrDefault()??Path.Combine(art,id+"_library_600x900.jpg");
            var entry=games.FirstOrDefault(g=>g.Kind=="PC" && g.File.StartsWith(folder+@"\",StringComparison.OrdinalIgnoreCase));
            if(entry==null) games.Add(entry=new GameEntry{Id="steam|"+id,Kind="PC",Folder=folder,File=folder});
            entry.SteamId=id; entry.Name=title;
            if(File.Exists(cover))entry.Cover=cover;
        } catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException){}
        void Add(string name,string file){
            if(string.IsNullOrWhiteSpace(name)||!Path.IsPathFullyQualified(file)||!file.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)||!File.Exists(file)||
                games.Any(g=>g.File.Equals(file,StringComparison.OrdinalIgnoreCase)||g.SteamId!=0 && file.StartsWith(g.Folder+@"\",StringComparison.OrdinalIgnoreCase)))return;
            games.Add(new GameEntry{Id="own|"+file.ToLowerInvariant(),File=file,Folder=Path.GetDirectoryName(file)!,Name=Title(name),Kind="PC"});
        }
        foreach(var manifest in Files(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),@"Epic\EpicGamesLauncher\Data\Manifests"),"*.item"))
        try {
            using var doc=JsonDocument.Parse(File.ReadAllText(manifest));
            var item=doc.RootElement;
            if(item.TryGetProperty("bIsIncompleteInstall",out var incomplete)&&incomplete.ValueKind==JsonValueKind.True)continue;
            string dir=item.GetProperty("InstallLocation").GetString()!;
            var path=Path.GetFullPath(Path.Combine(dir,item.GetProperty("LaunchExecutable").GetString()!));
            if(path.StartsWith(dir.TrimEnd('\\')+@"\",StringComparison.OrdinalIgnoreCase))Add(item.GetProperty("DisplayName").GetString()!,path);
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException){}
        if(OperatingSystem.IsWindows()){
            using var gog=Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games");
            if(gog!=null)foreach(var key in gog.GetSubKeyNames()){
                using var game=gog.OpenSubKey(key);
                if(game?.GetValue("exe") is string exe && game.GetValue("gameName") is string name)Add(name,exe);
            }
        }
        foreach(var drive in DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed))
        foreach(var sub in new[]{"Games","GOG Games","XboxGames","Program Files (x86)\\Games","Program Files\\Games"})
        try {
            var dir=Path.Combine(drive.Name,sub);
            foreach(var folder in Directory.EnumerateDirectories(dir,"*",new EnumerationOptions{AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.System|FileAttributes.Hidden,IgnoreInaccessible=true})){
                var name=Path.GetFileName(folder);
                if(name.Contains("Lumina",StringComparison.OrdinalIgnoreCase)||Regex.IsMatch(name,@"(?i)setup|install|backup|tools|update|launcher|emulator|server|_dev"))continue;
                foreach(var file in Files(folder,"*.exe").Concat(Files(Path.Combine(folder,"Content"),"*.exe")))
                    if(CoverArt.TitleKey(name).Length>0 && CoverArt.TitleKey(name)==CoverArt.TitleKey(Path.GetFileNameWithoutExtension(file)))Add(name,file);
            }
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
    }
}
