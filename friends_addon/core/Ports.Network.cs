// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenSmash.FriendsCore;

public sealed partial class Ports
{
    public string Status { get; private set; } = "";
    bool _permanent;
    static string Stamp => Path.Combine(FriendsPlace.Folder, "network-39420.txt");

    static bool Verified(string key)
    {
        try { return File.Exists(Stamp) && string.Equals(File.ReadAllText(Stamp), key, StringComparison.OrdinalIgnoreCase); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    static void SaveVerified(string key)
    {
        try
        {
            Directory.CreateDirectory(FriendsPlace.Folder);
            File.WriteAllText(Stamp + ".new", key);
            File.Move(Stamp + ".new", Stamp, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // Run the build's own immutable helper. Only interactive setup can request Windows consent.
    bool Firewall(string addon, bool manual)
    {
        try
        {
            using var source = typeof(Ports).Assembly.GetManifestResourceStream("Lumina.firewall.ps1");
            if (source == null) { Status = "Windows Firewall helper unavailable"; return false; }
            using var reader = new StreamReader(source);
            string command = "$ProgressPreference = 'SilentlyContinue'; & {\n" + reader.ReadToEnd() + "\n} -Folder '" + addon.Replace("'", "''") +
                (manual ? "' -Apply" : "' -Background");
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                "-NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(command)))
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            using var child = Process.Start(start);
            if (child != null && child.WaitForExit(55000) && child.ExitCode == 0 && child.StandardOutput.ReadToEnd().Trim() == "ready")
                return true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException) { }
        Status = (Status.Length > 0 ? Status + ". " : "") + "Windows Firewall access unconfirmed";
        return false;
    }

    sealed record Mapping(string Client, string Port, string Name, int Lease, bool Enabled)
    {
        public bool Launcher => Regex.IsMatch(Name, @"^(?:OpenSmash(?: Friends)?|LUMINA Play)(?:$|[ \-:(])", RegexOptions.IgnoreCase);
        public bool Correct(string me) => Client == me && Port == "39420" && Enabled;
    }

    // IGD identifies wildcard UDP mappings by external port. Some routers only implement enumeration.
    static List<Mapping>? Scan(Gate u)
    {
        static Mapping Parse(Dictionary<string,string> v) => new(v.GetValueOrDefault("NewInternalClient",""),
            v.GetValueOrDefault("NewInternalPort",""), v.GetValueOrDefault("NewPortMappingDescription",""),
            int.TryParse(v.GetValueOrDefault("NewLeaseDuration"), out int life) ? life : -1,
            v.GetValueOrDefault("NewEnabled") is not ("0" or "false"));
        var (specific, error) = Call(u, "GetSpecificPortMappingEntry", ("NewRemoteHost",""), ("NewExternalPort","39420"), ("NewProtocol","UDP"));
        var found = new List<Mapping>();
        if (error == 0 && specific.ContainsKey("NewInternalClient")) found.Add(Parse(specific));
        if (error == Missing) return found;
        // Read the full list when possible so duplicates never hide an unrelated owner.
        var rows = new List<Mapping>();
        var elapsed = Stopwatch.StartNew();
        for (int index = 0; index < 256 && elapsed.Elapsed < TimeSpan.FromSeconds(8); index++)
        {
            Dictionary<string,string> v;
            int code;
            try { (v, code) = Call(u, "GetGenericPortMappingEntry", ("NewPortMappingIndex",index.ToString())); }
            catch (Exception e) when (Usual(e) && found.Count == 1 && found[0].Correct(u.Me)) { return found; }
            if (code is 713 or Missing)
            {
                if (found.Count > 0 && !rows.Exists(r => r.Client == found[0].Client && r.Port == found[0].Port &&
                    r.Name == found[0].Name && r.Enabled == found[0].Enabled)) rows.Add(found[0]);
                return rows;
            }
            if (code != 0 || !v.ContainsKey("NewExternalPort")) return index == 0 && found.Count > 0 ? found : null;
            if (v["NewExternalPort"] == "39420" && v.GetValueOrDefault("NewProtocol") == "UDP" &&
                string.IsNullOrEmpty(v.GetValueOrDefault("NewRemoteHost"))) rows.Add(Parse(v));
        }
        return null;
    }

    PortState ManualForward()
    {
        Status = "Already configured (existing manual port forward)";
        try { Directory.CreateDirectory(FriendsPlace.Folder); File.AppendAllText(Path.Combine(FriendsPlace.Folder,"network.log"),
            $"{DateTime.UtcNow:O} UDP 39420: {Status}\n"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return PortState.ByHand;
    }

    PortState GameMapping(Gate u, bool persistent)
    {
        _permanent = false;
        var rows = Scan(u);
        if (rows == null) return PortState.None;
        for (int attempt = 0; rows.Count > 0; attempt++)
        {
            foreach (var row in rows)
                if (!row.Launcher && !row.Correct(u.Me))
                {
                    Status = IPAddress.TryParse(row.Client, out var ip) ? $"Port 39420 is currently forwarded to {ip}" : "Port 39420 is in use";
                    return PortState.Taken;
                }
            if ((rows.Count == 1 && rows[0].Correct(u.Me)) || rows.Exists(r => !r.Launcher))
            {
                var valid = rows.Find(r=>r.Correct(u.Me))!;
                if (!persistent && Ours(u,(valid.Client, valid.Port, valid.Name, valid.Lease),39420))
                    _mine[(39420,u.Id)] = valid.Name;
                _permanent = valid.Lease == 0;
                if (valid.Lease > 0 && valid.Lease + 5 < Renew.TotalSeconds) Renew = TimeSpan.FromSeconds(valid.Lease + 5);
                Status = "Already configured";
                return PortState.Open;
            }
            if (rows.Exists(r => !IPAddress.TryParse(r.Client, out _))) return PortState.None;
            if (attempt >= 16) return PortState.None;
            var result = Call(u,"DeletePortMapping",("NewRemoteHost",""),("NewExternalPort","39420"),("NewProtocol","UDP"));
            if (result.Error is not (0 or Missing)) return ManualForward();
            rows = Scan(u);
            if (rows == null) return PortState.None;
        }
        int Add(int lease) => Call(u,"AddPortMapping",("NewRemoteHost",""),("NewExternalPort","39420"),("NewProtocol","UDP"),
            ("NewInternalPort","39420"),("NewInternalClient",u.Me),("NewEnabled","1"),
            ("NewPortMappingDescription",Tag),("NewLeaseDuration",lease.ToString())).Error;
        int error = Add(persistent ? 0 : Lease);
        if (!persistent && error is 725 or 402 && u.Id.Length > 0 && Remember(new Left(39420,u.Id,u.Me,Tag),true))
            error = Add(0);
        if (error == 718) return ManualForward();
        if (error != 0) return PortState.None;
        var after = Scan(u);
        if (after == null || after.Count != 1 || !after[0].Correct(u.Me)) return PortState.None;
        _permanent = after[0].Lease == 0;
        if (after[0].Name.Length > 0 && Tag.StartsWith(after[0].Name,StringComparison.Ordinal))
        {
            if (!persistent) _mine[(39420,u.Id)] = after[0].Name;
            // Remember ownership for an explicit opt-out, without deleting the game rule on OTA shutdown.
            if (_permanent && u.Id.Length > 0) Remember(new Left(39420,u.Id,u.Me,Tag,after[0].Name == Tag ? "" : after[0].Name),true);
        }
        if (after[0].Lease > 0 && Half(after[0].Lease) < Renew) Renew = Half(after[0].Lease);
        Status = "Configured";
        return PortState.Open;
    }
}
