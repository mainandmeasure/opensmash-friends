// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System.Diagnostics;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    sealed partial class Companion
    {
        public Process? StartTennis(string exe)
        {
            using var install = _engine.TennisForInvite(exe);
            if (install?.Start() is { } game) return game;
            Card("tennis none", "Mario Tennis Fever", "could not be opened", "Start Windows 1.1.0 with only the verified Friends mod while the companion is running.", "OK", "CLOSE", "", 12, _ => { }, open: false, ownOnly: true);
            return null;
        }

        public bool TennisNotice(string friend, string id, int seconds, Action<bool>? answer)
        {
            if (Quiet) return false;
            bool invite = answer != null;
            Card(id, friend, invite ? "invites you to Mario Tennis Fever" : "opened a room in Mario Tennis Fever", "",
                invite ? "OPEN TENNIS" : "MESSAGE", invite ? "NOT NOW" : "CLOSE", invite ? Sounds.Invite : Sounds.Opened,
                seconds, word => { if (answer != null) { if (word is "yes" or "no") answer(word == "yes"); } else if (word == "yes") OpenChat(friend); },
                Face(friend), open: false, ownOnly: true);
            return _cards.ContainsKey(id);
        }
    }
}
