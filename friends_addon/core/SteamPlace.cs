#nullable enable
using System.Runtime.InteropServices;
using System.Text;

namespace OpenSmash.FriendsCore
{
    /// <summary>Steam's folder and signed-in account, from this user's registry (read only)</summary>
    static class SteamPlace
    {
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        static extern int RegGetValueW(nint key, string sub, string name, uint flags, nint type, byte[] data, ref uint size);
        static readonly nint User = unchecked((nint)(int)0x80000001);

        public static string Folder(out uint account)
        {
            // (tests: "off", or a folder and an account in place of the real ones; @ and a file that names the account)
            string test = System.Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_STEAM") ?? "";
            account = 0;
            if (test.Length > 0) return test.Split('|') is [var folder, var id] && uint.TryParse(id.StartsWith('@') ? System.IO.File.ReadAllText(id[1..]) : id, out account) ? folder : "";
            var number = new byte[4];
            uint n = 4;
            account = RegGetValueW(User, @"Software\Valve\Steam\ActiveProcess", "ActiveUser", 0x10, 0, number, ref n) == 0 ? System.BitConverter.ToUInt32(number) : 0;
            var text = new byte[2048];
            n = (uint)text.Length;
            return RegGetValueW(User, @"Software\Valve\Steam", "SteamPath", 0x2, 0, text, ref n) == 0 ? Encoding.Unicode.GetString(text, 0, (int)n).TrimEnd('\0') : "";
        }
    }
}
