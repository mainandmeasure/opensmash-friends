// SPDX-License-Identifier: GPL-3.0-or-later
// The owner's side of core/Ota.cs. release.ps1 runs it.
//   Sign newkey <private.pem>                              a new key; its public half is printed
//   Sign public <private.pem>                              the public half again
//   Sign make <friends_addon> <out> <private.pem> <notes>  the three files of a release, looked at with the players' own code
//   Sign check <friends_addon> <out> [changekey]           looks at them again, and that they are this very source
//   Sign list <friends_addon> <out> <private.pem>          the list of game versions that were tried (versions.json) with its signature
// The password is typed once: Windows keeps it beside the key (<private.pem>.pass), readable only by this Windows account on this PC.
// A signing key that the package itself does not trust is refused, but for "changekey" (make has it last too).
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenSmash.FriendsCore;

static string Secret(string what)
{
    if (Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_KEY_PASS") is { Length: > 0 } told) return told;   // (tests)
    Console.Error.Write(what + ": ");   // (what is printed can be read by release.ps1)
    var typed = new StringBuilder();
    while (true)
    {
        var k = Console.ReadKey(true);
        if (k.Key == ConsoleKey.Enter) { Console.Error.WriteLine(); return typed.ToString(); }
        if (k.Key == ConsoleKey.Backspace) { if (typed.Length > 0) { typed.Length--; Console.Error.Write("\b \b"); } }
        else if (!char.IsControl(k.KeyChar)) { typed.Append(k.KeyChar); Console.Error.Write('*'); }
    }
}
static string Kept(string pem) => pem + ".pass";
static void Keep(string pem, string pass)
{
    if (!OperatingSystem.IsWindows()) return;
    try { File.WriteAllBytes(Kept(pem), Dpapi.Turn(Encoding.UTF8.GetBytes(pass), true)); Console.Error.WriteLine("The password is remembered on this PC."); }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException) { Console.Error.WriteLine("The password could not be remembered: it is asked for again next time."); }
}
static ECDsa Open(string pem)
{
    var k = ECDsa.Create();
    if (OperatingSystem.IsWindows() && File.Exists(Kept(pem)) && Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_KEY_PASS") is null or "")
        try { k.ImportFromEncryptedPem(File.ReadAllText(pem), Encoding.UTF8.GetString(Dpapi.Turn(File.ReadAllBytes(Kept(pem)), false))); return k; }
        catch (Exception e) when (e is CryptographicException or ArgumentException or IOException) { }   // (of another PC or key: asked for)
    try { string pass = Secret("Password of the signing key"); k.ImportFromEncryptedPem(File.ReadAllText(pem), pass); Keep(pem, pass); return k; }
    catch (Exception e) when (e is CryptographicException or ArgumentException) { throw new InvalidOperationException("the signing key did not open: wrong password?"); }
}
static string Check(string addon, string outDir, bool change)
{
    var (_, keys) = Ota.Source(addon);
    string signer = File.ReadAllText(Path.Combine(outDir, "signer.txt"));
    var r = Ota.Read(File.ReadAllBytes(Path.Combine(outDir, Ota.Manifest)), File.ReadAllText(Path.Combine(outDir, Ota.Signature)), new[] { signer });
    if (r == null) return "the signature is not good: players would refuse it";
    if (!keys.Contains(signer) && !change) return "it is signed with a key that is not in update_source.json. Is it the right key file? (To take a key out of use: -ChangeKey, RELEASES.md)";
    string look = Path.Combine(outDir, "look");
    try
    {
        string why = Ota.Unpack(Path.Combine(outDir, Ota.Package), r, look);
        if (why.Length > 0) return why;
        if (r.Version != Ota.Installed(addon) || !File.ReadAllBytes(Path.Combine(look, "friends_addon", "files.txt")).SequenceEqual(File.ReadAllBytes(Path.Combine(addon, "files.txt")))) return "the package is not made of this source";
    }
    finally { if (Directory.Exists(look)) Directory.Delete(look, true); }
    Console.WriteLine($"Friends {r.Version}: {r.Size} bytes, SHA-256 {r.Sha256}, signature good");
    return "";
}

try
{
    switch (args[0])
    {
        case "newkey":
            if (File.Exists(args[1])) throw new InvalidOperationException("there is a key already: " + args[1] + ". Players trust it, so it is not replaced");
            string pass = Secret("Choose a password for the signing key (12 letters or more)");
            if (pass.Length < 12) throw new InvalidOperationException("the password is too short");
            if (Secret("Once more") != pass) throw new InvalidOperationException("the two are not the same");
            using (var k = ECDsa.Create(ECCurve.NamedCurves.nistP256))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(args[1]))!);
                File.WriteAllText(args[1], k.ExportEncryptedPkcs8PrivateKeyPem(pass, new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 600000)));
                Keep(args[1], pass);
                Console.WriteLine("KEY " + Convert.ToBase64String(k.ExportSubjectPublicKeyInfo()));
            }
            return 0;
        case "public":
            using (var k = Open(args[1])) Console.WriteLine("KEY " + Convert.ToBase64String(k.ExportSubjectPublicKeyInfo()));
            return 0;
        case "make":
        {
            string addon = args[1], to = args[2], zip = Path.Combine(to, Ota.Package);
            // (what was made and tried once is what is published: it is never made over)
            if (File.Exists(Path.Combine(to, "signer.txt"))) throw new InvalidOperationException(to + " is there already. Take a higher version, or delete that folder yourself if nobody got it");
            Directory.CreateDirectory(to);
            foreach (var f in new[] { zip, Path.Combine(to, Ota.Manifest), Path.Combine(to, Ota.Signature) }) File.Delete(f);   // (one that was not finished)
            var names = File.ReadAllLines(Path.Combine(addon, "files.txt")).Where(l => l.Length > 66).Select(l => l[66..].Replace('\\', '/')).Append("files.txt").Order(StringComparer.Ordinal).ToList();
            if (names.FirstOrDefault(n => !Ota.Allowed(n)) is { } odd) throw new InvalidOperationException("players would refuse this file: " + odd);
            using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
                foreach (var n in names)
                {   // (the same source gives the same package)
                    var e = z.CreateEntry(Ota.Top + n, CompressionLevel.SmallestSize);
                    e.LastWriteTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
                    using var s = e.Open(); using var from = File.OpenRead(Path.Combine(addon, n)); from.CopyTo(s);
                }
            byte[] all = File.ReadAllBytes(zip);
            if (all.LongLength > Ota.PackageMax)
            {
                File.Delete(zip);
                throw new InvalidOperationException($"Package {Ota.Package} is {all.LongLength:N0} bytes, exceeding the {Ota.PackageMax:N0}-byte OTA client cap. Trim or exclude oversized assets before signing.");
            }
            byte[] manifest = JsonSerializer.SerializeToUtf8Bytes(new { name = Ota.App, version = Ota.Installed(addon).ToString(), size = all.LongLength, sha256 = Convert.ToHexString(SHA256.HashData(all)), notes = File.ReadAllText(args[4]).Trim() }, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllBytes(Path.Combine(to, Ota.Manifest), manifest);
            using (var k = Open(args[3]))
            {
                File.WriteAllText(Path.Combine(to, Ota.Signature), Convert.ToBase64String(k.SignData(manifest, HashAlgorithmName.SHA256)));
                File.WriteAllText(Path.Combine(to, "signer.txt"), Convert.ToBase64String(k.ExportSubjectPublicKeyInfo()));
            }
            if (Check(addon, to, args.Length > 5) is { Length: > 0 } why) { File.Delete(Path.Combine(to, "signer.txt")); throw new InvalidOperationException(why); }
            return 0;
        }
        case "list":
        {
            byte[] data = File.ReadAllBytes(Path.Combine(args[1], TriedList.File));
            if (TriedList.Parse(data) is not { } list) throw new InvalidOperationException(TriedList.File + " cannot be read");
            string sig;
            using (var k = Open(args[3])) sig = Convert.ToBase64String(k.SignData(data, HashAlgorithmName.SHA256));
            if (TriedList.Read(data, sig, Ota.Source(args[1]).Keys) == null) throw new InvalidOperationException("players would refuse the list: is it the right key file?");
            Directory.CreateDirectory(args[2]);
            File.WriteAllBytes(Path.Combine(args[2], TriedList.File), data);
            File.WriteAllText(Path.Combine(args[2], TriedList.Sig), sig);
            Console.WriteLine("The list number " + list.Number + ", signature good");
            return 0;
        }
        case "check":
            if (Check(args[1], args[2], args.Length > 3) is { Length: > 0 } bad) throw new InvalidOperationException(bad);
            return 0;
    }
    return 2;
}
catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { Console.Error.WriteLine("NOT DONE: " + e.Message); return 1; }

/// <summary>Windows' own protection of small secrets (CryptProtectData), for this account on this PC</summary>
static class Dpapi
{
    [StructLayout(LayoutKind.Sequential)] struct Blob { public int Size; public nint Data; }
    [DllImport("crypt32.dll", SetLastError = true)] static extern bool CryptProtectData(ref Blob from, nint name, nint more, nint none, nint ask, int flags, out Blob to);
    [DllImport("crypt32.dll", SetLastError = true)] static extern bool CryptUnprotectData(ref Blob from, nint name, nint more, nint none, nint ask, int flags, out Blob to);
    [DllImport("kernel32.dll")] static extern nint LocalFree(nint what);

    public static byte[] Turn(byte[] what, bool hide)
    {
        var held = GCHandle.Alloc(what, GCHandleType.Pinned);
        try
        {
            var from = new Blob { Size = what.Length, Data = held.AddrOfPinnedObject() };
            if (!(hide ? CryptProtectData(ref from, 0, 0, 0, 0, 1, out var to) : CryptUnprotectData(ref from, 0, 0, 0, 0, 1, out to))) throw new CryptographicException("Windows did not take it");
            var got = new byte[to.Size];
            Marshal.Copy(to.Data, got, 0, got.Length);
            LocalFree(to.Data);
            return got;
        }
        finally { held.Free(); }
    }
}
