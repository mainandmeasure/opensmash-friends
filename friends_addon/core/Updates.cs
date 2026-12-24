// SPDX-License-Identifier: GPL-3.0-or-later
// Which version of every game is here, which one is out, and what cannot be told. Only the games' public release pages on GitHub are
// asked, each once an hour at most; nothing about the player or their games is sent, and nothing is installed from here.
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore
{
    public static class Updates
    {
        public const string Smash = "OpenSmash-Ultimate/OpenSmash-Ultimate";
        static readonly TimeSpan Fresh = TimeSpan.FromHours(1), Again = TimeSpan.FromMinutes(10);
        static readonly Dictionary<string, (string Tag, DateTime When)> Said = new(StringComparer.OrdinalIgnoreCase);   // (tag "": no answer)
        /// <summary>asks for a project's newest release: its tag, or "" without an answer. Tests put their own here</summary>
        public static Func<string, Task<string>> Ask = Latest;

        public static string RepoOf(GameEntry g) => g.Id == "smash" ? Smash : g.Repo.Length > 0 ? g.Repo : GameLibrary.More.FirstOrDefault(m => m.Name == g.Name).Repo ?? "";

        public static string Here(GameEntry g)
        {
            if (g.Id == "smash")
                try { return Regex.Match(FileVersionInfo.GetVersionInfo(Path.Combine(g.Folder, "OpenSmash.exe")).ProductVersion ?? "", @"\A\d+(\.\d+){1,3}").Value; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
            if (GameLibrary.VersionOf(g) is { Length: > 0 } said) return said;
            // (as makers name their own folder: "kar-recomp-0.2.9". Only the game's own folder: one above may count something else)
            return Regex.Match(Path.GetFileName(g.Folder.TrimEnd('\\', '/')), @"[-_ ](\d+(\.\d+){2,3})\z").Groups[1].Value;
        }

        public static async Task Look(IEnumerable<GameEntry> games)
        {
            foreach (var g in games)
            {
                string repo = RepoOf(g);
                g.Version = Here(g);
                if (repo.Length == 0) { g.Checked = "norepo"; continue; }
                (string Tag, DateTime When) had;
                bool known;
                lock (Said) known = Said.TryGetValue(repo, out had);
                if (!known || DateTime.UtcNow - had.When > (had.Tag.Length > 0 ? Fresh : Again))
                {
                    string tag = await Ask(repo).ConfigureAwait(false);
                    had = (tag, DateTime.UtcNow);
                    lock (Said) Said[repo] = had;
                }
                g.Newer = GameLibrary.IsNewer(had.Tag, g.Version) ? had.Tag : "";
                g.Checked = had.Tag.Length == 0 ? "noanswer" : g.Newer.Length > 0 ? "newer" : g.Version.Length == 0 || !Regex.IsMatch(had.Tag, @"\Av?\d+(\.\d+){1,3}\z") ? "noversion" : "latest";
            }
        }
        public static void Forget() { lock (Said) Said.Clear(); }

        static async Task<string> Latest(string repo)
        {
            try
            {
                using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(8) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("OpenSmashFriends");
                using var ask = new HttpRequestMessage(HttpMethod.Head, "https://github.com/" + repo + "/releases/latest");
                using var said = await http.SendAsync(ask).ConfigureAwait(false);
                return said.Headers.Location?.ToString().Split("/releases/tag/") is [_, var t] ? Uri.UnescapeDataString(t) : "";
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { return ""; }
        }

        /// <summary>how a game stands, in words for the player: what is under its name, and at the end of the line</summary>
        public static (string Why, string Says) Words(GameEntry g) => g.Checked switch
        {
            "newer" => ("You have " + g.Version + ". " + g.Newer.TrimStart('v') + " is out", g.Id == "smash" ? "Installs itself" : "Get It"),
            "latest" => ("Version " + g.Version, "Up to date"),
            "norepo" => ("Its maker has no page to look at", "Can't check"),
            "noversion" => ("This copy does not say its version", "Can't check"),
            "noanswer" => ("No answer from the internet. It looks again soon", "Can't check"),
            _ => ("Looking...", ""),
        };
    }
}
