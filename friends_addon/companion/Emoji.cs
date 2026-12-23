// SPDX-License-Identifier: GPL-3.0-or-later
// The emojis with their names, and the line a message is typed in: the chat window and the one over the game share both.
#nullable enable
using System.Globalization;
using System.Text.RegularExpressions;

namespace OpenSmash.Launcher
{
    static class Emoji
    {
        static readonly Lazy<(string Sign, string[] Names)[]> List = new(() =>
        {
            using var s = new StreamReader(typeof(Emoji).Assembly.GetManifestResourceStream("emoji.txt")!);
            return s.ReadToEnd().Split('\n').Where(l => l.Contains('\t')).Select(l => l.Split('\t')).Select(p => (p[0], p[1].Split(", "))).ToArray();
        });
        public static (string Sign, string[] Names)[] All => List.Value;

        public static List<string> Find(string word, int most)
        {
            if (word.Length == 0) return All.Take(most).Select(e => e.Sign).ToList();
            int Rank(string[] names) => names.Min(n => n == word ? 0 : n.StartsWith(word) ? 1 : n.Contains(" " + word) ? 2 : n.Contains(word) ? 3 : 9);
            return All.Select(e => (e.Sign, R: Rank(e.Names))).Where(e => e.R < 9).OrderBy(e => e.R).Take(most).Select(e => e.Sign).ToList();
        }
    }

    /// <summary>what is typed so far. ":" and a word offers emojis; Tab takes the marked one.</summary>
    sealed class Typing
    {
        public const int Offers = 9;
        public string Text { get; private set; } = "";
        public List<string> Offer { get; private set; } = new();
        public int Marked { get; private set; }

        public void Clear() { Text = ""; Look(); }
        public void Add(string s)
        {
            Text += string.Concat(s.Replace("\r\n", " ").Select(c => c is '\n' or '\r' or '\t' ? ' ' : c).Where(c => !char.IsControl(c)));
            if (Text.Length > 500) Text = Text[..(char.IsHighSurrogate(Text[499]) ? 499 : 500)];
            Look();
        }

        public void Back(bool word)
        {
            if (Text.Length == 0) return;
            var starts = StringInfo.ParseCombiningCharacters(Text);
            int at = starts[^1];
            if (word) { string t = Text.TrimEnd(); at = t.LastIndexOf(' ') + 1; }
            Text = Text[..at];
            Look();
        }

        void Look()
        {
            var m = Regex.Match(Text, @"(?:^|[\s\W]):([a-z0-9' ]{0,24})$", RegexOptions.IgnoreCase);
            // (":" alone shows the usual ones; two spaces end it)
            Offer = m.Success && !m.Groups[1].Value.StartsWith(' ') && !m.Groups[1].Value.Contains("  ") ? Emoji.Find(m.Groups[1].Value.TrimEnd().ToLowerInvariant(), Offers) : new();
            Marked = 0;
        }

        public void Move(int by) { if (Offer.Count > 0) Marked = (Marked + by + Offer.Count) % Offer.Count; }
        /// <summary>false: there was none to take</summary>
        public bool Take(int which = -1)
        {
            if (which < 0) which = Marked;
            if (which >= Offer.Count) return false;
            string sign = Offer[which];
            Text = Text[..Text.LastIndexOf(':')] + sign;
            Offer = new(); Marked = 0;
            return true;
        }
    }
}
