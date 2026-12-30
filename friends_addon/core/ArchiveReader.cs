// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

namespace OpenSmash.FriendsCore;

public sealed record ArchivePart(Uri Link, string Name, string Set, string Format, int Number)
{
    public string? BrowserMirror
    {
        get
        {
            string host = Link.IdnHost.ToLowerInvariant();
            if (host == "datanodes.to" || host.EndsWith(".datanodes.to", StringComparison.Ordinal)) return "DataNodes";
            if (host == "fuckingfast.co" || host.EndsWith(".fuckingfast.co", StringComparison.Ordinal)) return "FuckingFast";
            if (host == "filekeeper.net" || host.EndsWith(".filekeeper.net", StringComparison.Ordinal)) return "FileKeeper.net";
            if (host.StartsWith("tunnel", StringComparison.Ordinal) && host.EndsWith(".dlproxy.uk", StringComparison.Ordinal)) return "FileKeeper.net";
            if (host == "keeplinks.org" || host.EndsWith(".keeplinks.org", StringComparison.Ordinal)) return "Keeplinks";
            if (host == "gofile.io" || host.EndsWith(".gofile.io", StringComparison.Ordinal)) return "Gofile";
            return null;
        }
    }

    static readonly Regex Parts = new(@"^(?:(.+?)[._-]part[._-]?(\d{1,5})\.(rar|zip|7z)|(.+)\.(7z|zip|rar)\.(\d{3,5})|(.+)\.r(\d{2,3}))$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    internal static bool ReservedName(string name) =>
        Regex.IsMatch(name, @"^(con|prn|aux|nul|com[0-9¹²³]|lpt[0-9¹²³]) *(\.|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static ArchivePart Parse(Uri link)
    {
        string name = FeedFetcher.ArchiveFileName(link);
        if (name.Length is 0 or > 210 || ReservedName(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.Any(c => char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
            throw new InvalidDataException("Invalid download name.");
        var m = Parts.Match(name);
        if (!m.Success) return new(link, name, name, Path.GetExtension(name).TrimStart('.').ToLowerInvariant(), 0);
        if (m.Groups[7].Success) return new(link, name, m.Groups[7].Value + ".rar", "rar", int.Parse(m.Groups[8].Value) + 2);
        bool part = m.Groups[1].Success;
        int n = int.Parse(m.Groups[part ? 2 : 6].Value);
        if (n < 1) throw new InvalidDataException("Part numbers must start at 1.");
        string ext = m.Groups[part ? 3 : 5].Value.ToLowerInvariant();
        return new(link, name, m.Groups[part ? 1 : 4].Value + (part ? ".part*." + ext : "." + ext + ".*"), ext, n);
    }

    public static List<ArchivePart[]> Group(IEnumerable<Uri> links)
    {
        var parts = new List<ArchivePart>();
        foreach (var link in links)
        {
            if (!FeedFetcher.IsArchiveLink(link.AbsoluteUri) || link.IsLoopback || link.UserInfo.Length > 0 || !link.IsDefaultPort) continue;
            try { parts.Add(Parse(link)); } catch (InvalidDataException) { }
        }
        return parts.GroupBy(p => (p.Link.IdnHost, p.Set.ToUpperInvariant()))
            .Select(g => g.Select(p => p.Number == 0 && g.Any(q => q.Number > 0) ? p with { Number = 1 } : p)
                .DistinctBy(p => p.Name, StringComparer.OrdinalIgnoreCase).OrderBy(p => p.Number).ToArray()).ToList();
    }

    public static void Validate(IReadOnlyList<ArchivePart> parts) => Validate(parts, false);

    internal static void Validate(IReadOnlyList<ArchivePart> parts, bool combined)
    {
        if (parts.Count == 0) throw new InvalidDataException("Select at least one file.");
        var first = parts[0];
        for (int i = 0; i < parts.Count; i++)
        {
            var p = parts[i];
            if ((!combined && p.Link.IdnHost != first.Link.IdnHost) || !p.Set.Equals(first.Set, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Choose one mirror and archive at a time.");
            if ((parts.Count > 1 || p.Number != 0) && p.Number != i + 1)
                throw new InvalidDataException($"Missing or duplicate part {i + 1}. Choose another source or download without unpacking.");
        }
    }
}

// Stream regular files ourselves. Archive entries cannot create links, choose absolute paths or launch programs.
public static class ArchiveReader
{
    const string Lib = "archiveint.dll";
    [DllImport(Lib), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern nint archive_read_new();
    [DllImport(Lib), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int archive_read_support_format_rar(nint a);
    [DllImport(Lib), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int archive_read_support_format_rar5(nint a);
    [DllImport(Lib), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int archive_read_support_format_7zip(nint a);
    [DllImport(Lib), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int archive_read_support_format_zip(nint a);
    [DllImport(Lib), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int archive_read_open_filenames(nint a, [In] nint[] names, nuint size);
    [DllImport(Lib), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int archive_read_next_header(nint a, out nint entry);
    [DllImport(Lib), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern nint archive_entry_pathname_w(nint entry);
    [DllImport(Lib), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int archive_entry_filetype(nint entry);
    [DllImport(Lib), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern nint archive_entry_hardlink(nint entry);
    [DllImport(Lib), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern nint archive_entry_symlink(nint entry);
    [DllImport(Lib), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern long archive_entry_size(nint entry);
    [DllImport(Lib), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern nint archive_read_data(nint a, [Out] byte[] buffer, nuint size);
    [DllImport(Lib), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int archive_read_free(nint a);

    [DllImport(Lib), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern nint archive_error_string(nint a);

    public static int? MissingVolume(string message, ArchivePart first)
    {
        if (first.Number <= 0 || !Regex.IsMatch(message, @"(?i)missing|not found|cannot open|could not open|no such file|failed to open")) return null;
        var stem = first.Set[..first.Set.LastIndexOf('.')];
        if (first.Set.EndsWith(".*", StringComparison.Ordinal)) stem = stem[..stem.LastIndexOf('.')];
        else if (stem.EndsWith(".part*", StringComparison.OrdinalIgnoreCase)) stem = stem[..^6];
        var match = Regex.Match(message, @"(?i)(?<![\w.-])" + Regex.Escape(stem) +
            @"(?:[._-]part[._-]?\d{1,5}\.(?:rar|zip|7z)|\.(?:7z|zip|rar)\.\d{3,5}|\.r\d{2,3})(?![\w.])",
            RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
        if (!match.Success) return null;
        try
        {
            var volume = ArchivePart.Parse(new Uri(first.Link.GetLeftPart(UriPartial.Authority) + "/" + Uri.EscapeDataString(match.Value)));
            return volume.Set.Equals(first.Set, StringComparison.OrdinalIgnoreCase) ? volume.Number : null;
        }
        catch (InvalidDataException) { return null; }
    }

    public static void Unpack(string[] paths, string destination, CancellationToken ct, Action? tick = null, ArchivePart? listing = null)
    {
        if (paths.Length == 0 || Directory.Exists(destination) || File.Exists(destination))
            throw new IOException("Choose a new folder for the unpacked files.");
        string final = Path.GetFullPath(destination);
        string stage = final + ".partial-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(stage);
        try
        {
            Read(paths, stage, ct, tick, listing);
            ct.ThrowIfCancellationRequested();
            Directory.Move(stage, final);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        { throw new IOException("Windows archive support unavailable. The downloaded parts were kept.", e); }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
    }

    static void Read(string[] paths, string stage, CancellationToken ct, Action? tick, ArchivePart? listing)
    {
        var a = archive_read_new();
        if (a == 0) throw new IOException("Unable to allocate archive reader.");
        var names = new nint[paths.Length + 1];
        try
        {
            archive_read_support_format_rar(a);
            archive_read_support_format_rar5(a);
            archive_read_support_format_7zip(a);
            archive_read_support_format_zip(a);
            for (int i = 0; i < paths.Length; i++)
            {
                names[i] = Marshal.StringToCoTaskMemAnsi(Path.GetFullPath(paths[i]));
                if (Marshal.PtrToStringAnsi(names[i]) != Path.GetFullPath(paths[i])) throw new IOException("Archive path is not supported by Windows.");
            }
            const string bad = "Incomplete, encrypted or damaged archive. Check the parts or try another mirror.";
            InvalidDataException Failure()
            {
                var error = new InvalidDataException(bad);
                if (listing != null)
                {
                    try
                    {
                        if (MissingVolume(Marshal.PtrToStringAnsi(archive_error_string(a)) ?? "", listing) is int n)
                            error.Data["MissingVolume"] = n;
                    }
                    catch (EntryPointNotFoundException) { }
                }
                return error;
            }
            if (archive_read_open_filenames(a, names, 131072) != 0) throw Failure();
            int files = 0, entries = 0;
            var buffer = new byte[131072];
            var drive = new DriveInfo(Path.GetPathRoot(stage)!);
            for (;;)
            {
                ct.ThrowIfCancellationRequested();
                int status = archive_read_next_header(a, out var entry);
                if (status == 1) break;
                if (status != 0 || ++entries > 200000) throw Failure();
                string name = (Marshal.PtrToStringUni(archive_entry_pathname_w(entry)) ?? "").Replace('/', '\\');
                int kind = archive_entry_filetype(entry);
                while (name.StartsWith(".\\", StringComparison.Ordinal)) name = name[2..];
                if (kind == 0x4000 && name is "" or ".") continue;
                if (kind == 0x4000) name = name.TrimEnd('\\');
                if (archive_entry_hardlink(entry) != 0 || archive_entry_symlink(entry) != 0 ||
                    kind is not (0x4000 or 0x8000) || Path.IsPathRooted(name) || name.Split('\\').Any(s =>
                        s.Length == 0 || s.EndsWith('.') || s.EndsWith(' ') || s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                        ArchivePart.ReservedName(s)))
                    throw new InvalidDataException("Unsafe path or link in archive.");
                string file = Path.GetFullPath(Path.Combine(stage, name));
                if (!file.StartsWith(stage + "\\", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Unsafe archive path.");
                if (kind == 0x4000) { Directory.CreateDirectory(file); continue; }
                long remaining = archive_entry_size(entry);
                if (remaining < 0 || remaining > drive.AvailableFreeSpace - (256L << 20)) throw new IOException("Not enough free space for this archive.");
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                using (var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    for (;;)
                    {
                        ct.ThrowIfCancellationRequested();
                        tick?.Invoke();
                        long count = archive_read_data(a, buffer, (nuint)buffer.Length);
                        if (count < 0 || count > remaining) throw Failure();
                        if (count == 0) break;
                        output.Write(buffer, 0, (int)count);
                        remaining -= count;
                    }
                    if (remaining != 0) throw Failure();
                }
                File.WriteAllText(file + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
                files++;
            }
            if (files == 0) throw Failure();
        }
        finally
        {
            archive_read_free(a);
            foreach (var name in names) Marshal.FreeCoTaskMem(name);
        }
    }
}

