// SPDX-License-Identifier: GPL-3.0-or-later
// Messages and voice calls between two friends, straight from PC to PC. Runs on the engine's thread. Nothing of it is written
// to the disk: a chat is gone when Friends ends.
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore
{
    public sealed class ChatLine
    {
        public bool Mine { get; init; }
        public string Text { get; init; } = "";
        public DateTime At { get; init; } = DateTime.Now;
        public long Born { get; } = Environment.TickCount64;   // (when it came, for the chat window: a new one slides in)
        public string State { get; set; } = "";   // mine: "sending", "" when it arrived, else why it did not
    }

    public enum CallState { None, Calling, Ringing, On }

    /// <summary>what it needs from Windows</summary>
    public interface ITalkShell
    {
        void Said(string friend, ChatLine line);           // a friend wrote
        void ChatChanged();
        void CallChanged(string friend, CallState state);  // also: ring, or stop ringing
        /// <summary>microphone and speakers on: send takes packets, the return value gets the friend's. null: no sound device</summary>
        Action<byte[]>? OpenSound(Action<byte[]> send);
        void CloseSound();
    }

    public sealed class Talk
    {
        public ArenaMessages Messages { get; } = new();
        const int Kept = 200;
        static readonly TimeSpan RingFor = TimeSpan.FromSeconds(35), Lost = TimeSpan.FromSeconds(15);
        readonly ITalkShell _shell;
        readonly Func<string, IPEndPoint?> _address;       // of a friend, by name: null when removed, blocked or without one
        readonly Func<IPAddress, string> _friend;          // the friend at an address, "" when there is none
        readonly Dictionary<string, List<ChatLine>> _chats = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, int> _unread = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, (DateTime At, string What)> _told = new();
        public Presence? Line { get; set; }
        public bool GroupActive { get; set; }
        public bool Closed { get; set; }   // no calls now: this Friends is being replaced

        public CallState State { get; private set; }
        public string With { get; private set; } = "";
        public string Message { get; private set; } = "";
        public string LastFrom { get; private set; } = "";
        IPEndPoint? _to;
        string _number = "";
        /// <summary>the running call's number</summary>
        public string Number => _number;
        int _last;   // the number of the friend's newest sound packet, -1 before the first
        DateTime _since, _heard;

        public Talk(ITalkShell shell, Func<string, IPEndPoint?> address, Func<IPAddress, string> friend) { _shell = shell; _address = address; _friend = friend; }

        public IReadOnlyList<ChatLine> Chat(string friend) => _chats.TryGetValue(friend, out var c) ? c : Array.Empty<ChatLine>();
        public int Unread(string friend) => _unread.GetValueOrDefault(friend);
        public void Read(string friend) { if (_unread.Remove(friend)) _shell.ChatChanged(); }

        void Add(string friend, ChatLine line)
        {
            if (!_chats.TryGetValue(friend, out var c)) _chats[friend] = c = new();
            c.Add(line);
            if (c.Count > Kept) c.RemoveAt(0);
        }

        /// <summary>a line that did not arrive is taken away: it is said again</summary>
        public void Drop(string friend, ChatLine line) { if (_chats.TryGetValue(friend, out var c)) c.Remove(line); }

        /// <summary>one line without control characters or marks that turn the text around, short enough for one packet; whole emojis</summary>
        public static string Clean(string text)
        {
            text = string.Concat(text.Replace("\r\n", " ").Select(c => c is '\n' or '\r' or '\t' ? ' ' : c).Where(c => !char.IsControl(c) && c is not (>= '\u202a' and <= '\u202e') and not (>= '\u2066' and <= '\u2069'))).Trim();
            if (Encoding.UTF8.GetByteCount(text) <= Presence.TextMax) return text;
            var s = new StringBuilder();
            int bytes = 0;
            for (var e = StringInfo.GetTextElementEnumerator(text); e.MoveNext();)
            {
                string one = e.GetTextElement();
                if ((bytes += Encoding.UTF8.GetByteCount(one)) > Presence.TextMax) break;
                s.Append(one);
            }
            return s.ToString();
        }

        /// <summary>a friend asks this player to come and play: true when it is shown as an invite, with Join and Decline</summary>
        public Func<string, bool>? Invited { get; set; }

        /// <summary>true: it arrived</summary>
        public async Task<bool> Say(string friend, string text)
        {
            text = Clean(text);
            if (text.Length == 0) return false;
            var line = new ChatLine { Mine = true, Text = text, State = "sending" };
            Add(friend, line);
            _shell.ChatChanged();
            string got = Line is { } p && _address(friend) is { } to ? await p.TellAsync(to, "msg", text, () => Line == p && to.Equals(_address(friend))) : "";
            line.State = got == "ok" ? "" : "not delivered";
            _shell.ChatChanged();
            return got == "ok";
        }

        // (someone writes to me: said by their Friends every few seconds while they type, gone with their message)
        readonly Dictionary<string, DateTime> _writes = new(StringComparer.OrdinalIgnoreCase);
        DateTime _wrote;
        public bool Writes(string friend) => _writes.TryGetValue(friend, out var at) && DateTime.UtcNow - at < TimeSpan.FromSeconds(6);
        /// <summary>a key was pressed in the chat with them: they are told at most every 3 s, and nothing of what is typed</summary>
        public void Typed(string friend)
        {
            if (DateTime.UtcNow - _wrote < TimeSpan.FromSeconds(3) || Line is not { } p || _address(friend) is not { } to) return;
            _wrote = DateTime.UtcNow;
            _ = p.TellAsync(to, "typing", "0000000000000000", () => Line == p, 1);
        }

        /// <summary>in a call, or a message to them is on its way</summary>
        public bool Busy(string friend) => With == friend || Chat(friend).Any(l => l.State == "sending");

        public void Rename(string before, string name)
        {
            Messages.Rename(before, name);
            if (_chats.Remove(before, out var chat)) _chats[name] = chat;
            if (_unread.Remove(before, out int unread)) _unread[name] = unread;
            if (LastFrom == before) LastFrom = name;
            if (With == before) With = name;
        }

        public void Forget(string friend)
        {
            Messages.Forget(friend);
            _chats.Remove(friend);
            _unread.Remove(friend);
            if (LastFrom.Equals(friend, StringComparison.OrdinalIgnoreCase)) LastFrom = "";
            if (With.Equals(friend, StringComparison.OrdinalIgnoreCase)) End("", true);
        }

        // ---- what a friend's PC says

        public void Got(Presence.Word w)
        {
            string friend = _friend(w.From.Address);
            if (friend.Length == 0) return;
            foreach (var old in _told.Where(x => DateTime.UtcNow - x.Value.At > TimeSpan.FromMinutes(3)).Select(x => x.Key).ToList()) _told.Remove(old);
            string key = w.From.Address + "|" + w.Id;
            if (_told.TryGetValue(key, out var told)) { Line?.Answer(w, told.What); return; }   // (a repetition: the same answer, nothing twice)
            if (_told.Count >= 1000) return;
            string what = "ok";
            switch (w.Kind)
            {
                case "msg":
                    string text = Clean(w.Text);
                    if (text.Length == 0 || (text == Engine.ComePlay ? Messages.Muted(friend) : !Messages.Allow(friend, Environment.TickCount64))) break;   // (an invite is not lost among quick messages)
                    var line = new ChatLine { Text = text };
                    Add(friend, line);
                    _writes.Remove(friend);
                    LastFrom = friend;
                    _told[key] = (DateTime.UtcNow, what);
                    Line?.Answer(w, what);
                    if (text == Engine.ComePlay && Invited?.Invoke(friend) == true) { _shell.ChatChanged(); return; }
                    _unread[friend] = Unread(friend) + 1;
                    _shell.Said(friend, line);
                    return;
                case "typing":
                    _writes[friend] = DateTime.UtcNow;
                    Line?.Answer(w, what);
                    _shell.ChatChanged();
                    return;
                case "call":
                    if (State == CallState.Calling && With == friend)
                    {   // (both called at once: the smaller number is the call, for both)
                        if (string.CompareOrdinal(w.Text, _number) < 0) _number = w.Text;
                        Connect();
                    }
                    else if (State != CallState.None || Closed || GroupActive) what = "busy";
                    else { With = friend; _to = _address(friend); _number = w.Text; Turn(CallState.Ringing); }
                    break;
                case "yes": if (State == CallState.Calling && w.Text == _number && With == friend) Connect(); break;
                case "no": if (State == CallState.Calling && w.Text == _number && With == friend) End(friend + " did not take the call.", false); break;
                case "bye": if (State != CallState.None && w.Text == _number && With == friend) End("The call with " + friend + " ended.", false); break;
            }
            _told[key] = (DateTime.UtcNow, what);
            Line?.Answer(w, what);
        }

        // ---- calls

        void Turn(CallState state) { State = state; _since = DateTime.UtcNow; _shell.CallChanged(With, state); }

        public async Task Call(string friend)
        {
            Message = "";
            if (GroupActive) { Message = "Leave lobby voice before calling one friend."; return; }
            if (Closed) { Message = "Friends is being updated: call in a minute."; return; }
            if (State != CallState.None) { Message = "You are in a call with " + With + "."; return; }
            if (Line is not { } line || _address(friend) is not { } to) { Message = friend + " cannot be reached: ONLINE is off, or they have no address here."; return; }
            string number = _number = Convert.ToHexString(RandomNumberGenerator.GetBytes(8));
            With = friend; _to = to;
            Turn(CallState.Calling);
            string got = await line.TellAsync(to, "call", number, () => State == CallState.Calling && _number == number && to.Equals(_address(friend)));
            if (State != CallState.Calling || _number != number) return;
            if (got == "busy") End(friend + " is in another call.", false);
            else if (got.Length == 0) End(friend + "'s PC does not answer: they may be offline, or have an older Friends.", false);
        }

        public void Accept()
        {
            if (State != CallState.Ringing || _to == null || Line == null) return;
            var (to, number) = (_to, _number);
            Connect();
            if (State == CallState.On) _ = Line.TellAsync(to, "yes", number, () => State == CallState.On && _number == number);   // (only when there is a sound device: else they hear "no")
        }

        void Connect()
        {
            _heard = DateTime.UtcNow;
            if (Line is not { } line || _to == null) { End("", false); return; }
            // (the line first: whatever fails there, the microphone is not open yet)
            Action<byte[]>? sound = null;
            _last = -1;
            line.OpenCall(_to, _number, p =>
            {   // (only a whole packet that is newer than the last says that they are still there)
                if (!VoiceCodec.Unpack(p, out ushort n, out _)) return;
                if (_last < 0 || (short)(n - (ushort)_last) > 0) { _last = n; _heard = DateTime.UtcNow; }
                sound?.Invoke(p);
            });
            try { sound = _shell.OpenSound(line.SendSound); }
            catch (Exception e) when (e is InvalidOperationException or OutOfMemoryException or System.Threading.ThreadStateException) { }
            if (sound == null) { End("No microphone or speakers were found.", true); return; }
            Turn(CallState.On);
        }

        /// <summary>hang up, or not take it</summary>
        public void Hang() => End("", true);

        void End(string why, bool say)
        {
            if (State == CallState.None) return;
            if (say && Line is { } line && _to != null) Bye(line, With, _to, State == CallState.Ringing ? "no" : "bye", _number);
            Message = why;
            Line?.CloseCall();
            _shell.CloseSound();   // (whatever became of the call: no microphone stays open)
            string with = With;
            _to = null; _number = "";
            State = CallState.None;
            With = "";
            _shell.CallChanged(with, CallState.None);
        }

        void Bye(Presence line, string friend, IPEndPoint to, string kind, string number) => _ = line.TellAsync(to, kind, number, () => to.Equals(_address(friend)));

        /// <summary>every second or so while there is a call</summary>
        public void Tick()
        {
            if (State == CallState.None) return;
            if (Line == null || _address(With) is not { } now || !now.Equals(_to)) End("The call ended: that friend was changed, or ONLINE is off.", false);
            else if (State is CallState.Calling or CallState.Ringing && DateTime.UtcNow - _since > RingFor) End(State == CallState.Calling ? With + " did not answer." : "You missed a call from " + With + ".", State == CallState.Calling);
            else if (State == CallState.On && DateTime.UtcNow - _heard > Lost) End("The call with " + With + " was lost.", true);
        }
    }
}
