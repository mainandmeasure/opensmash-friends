// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using OpenSmash.FriendsCore;

internal static class LobbyTests
{
    sealed record Frame(IPEndPoint From, IPEndPoint To, byte[] Data);

    public static int Run()
    {
        int bad = 0;
        void Check(bool ok, string what)
        {
            Console.WriteLine((ok ? "PASS " : "FAIL ") + what);
            if (!ok) bad++;
        }

        const string room = "p-00000000000000000000";
        var endpoints = Enumerable.Range(1, 4).Select(i => new IPEndPoint(IPAddress.Loopback, 6300 + i)).ToArray();
        var names = new[] { "A", "B", "C", "D" };
        var wire = new List<Frame>();
        LobbyVoice Join(int slot, string invite) => new(invite, (to, bytes) => wire.Add(new(endpoints[slot], to, bytes)))
        {
            Scene = Scene(slot)
        };
        using var a = Join(0, room);
        using var b = Join(1, room);
        using var c = Join(2, room);
        using var d = Join(3, "p-00000000000000000001");
        var peers = new[] { a, b, c, d };
        var routes = peers.Select((_, i) => endpoints.Where(e => e != endpoints[i]).ToDictionary(e => e, e => names[Array.IndexOf(endpoints, e)])).ToArray();
        void Deliver(Frame frame) => peers[Array.IndexOf(endpoints, frame.To)].Receive(frame.From, frame.Data);
        void Drain()
        {
            foreach (var frame in wire) Deliver(frame);
            wire.Clear();
        }
        for (int tick = 0; tick < 3; tick++)
        {
            for (int i = 0; i < peers.Length; i++) peers[i].Refresh(routes[i], true);
            Drain();
        }
        Check(a.Names == "B, C" && b.Names == "A, C" && c.Names == "A, B" && d.Names == "", "same-room peers join and the other room stays excluded");

        var mix = new int[2 * VoiceCodec.Samples];
        ushort[] counters = new ushort[peers.Length];
        byte[] Audio(int slot, short level)
        {
            int index = 0;
            var pcm = new short[VoiceCodec.Samples];
            Array.Fill(pcm, level);
            return VoiceCodec.Pack(counters[slot]++, pcm, ref index);
        }
        void Send(int slot, short level = 6000)
        {
            peers[slot].Send(Audio(slot, level));
            Drain();
        }
        (int Left, int Right) Energy(int slot)
        {
            Array.Clear(mix);
            peers[slot].Mix(mix, peers[slot].Scene);
            int left = 0, right = 0;
            for (int i = 0; i < mix.Length; i += 2)
            {
                left += Math.Abs(mix[i]);
                right += Math.Abs(mix[i + 1]);
            }
            return (left, right);
        }
        (int Left, int Right) Play(int listener, int sender, short level)
        {
            for (int frame = 0; frame < 3; frame++) Send(sender, level);
            (int Left, int Right) energy = default;
            for (int frame = 0; frame < 20; frame++)
            {
                Send(sender, level);
                energy = Energy(listener);
            }
            return energy;
        }

        a.ListenSlot = 1;
        var leftOnly = Play(0, 1, 6000);
        a.ListenSlot = -1;
        for (int i = 0; i < 12; i++) Energy(0);
        var rightOnly = Play(0, 2, 3000);
        Check(leftOnly.Left > 10 * leftOnly.Right && rightOnly.Right > 10 * rightOnly.Left, "peer slots pan to their corresponding sides");
        for (int i = 0; i < 12; i++) Energy(0);
        for (int i = 0; i < 7; i++)
        {
            Send(1, 6000);
            Send(2, 3000);
        }
        var both = Energy(0);
        Check(both.Left > 900000 && both.Right > 400000, "two voices are mixed in one frame");
        Check(Energy(3) == default, "other room receives no playable audio");

        for (int i = 0; i < 14; i++) Energy(0);
        a.Silent = new[] { "B" };
        string Who() { var rows = new List<(string Name, int Level, int Slot)>(); a.Speakers(rows); return string.Join(",", rows.Select(r => r.Name)); }
        for (int i = 0; i < 7; i++) { Send(1); Send(2, 3000); }
        Check(Energy(0) is var only && only.Right > 10 * only.Left && Who() == "C", "one muted friend is not heard and not shown, the others are");
        a.Silent = Array.Empty<string>();
        for (int i = 0; i < 14; i++) Energy(0);
        Check(Play(0, 1, 6000).Left > 0, "heard again after that");
        for (int i = 0; i < 14; i++) Energy(0);
        c.Scene = Scene(1);
        a.Scene = Scene(0, 1 << 1);
        for (int i = 0; i < 7; i++) { Send(1); Send(2); }
        Check(Energy(0) == default, "duplicate fighter slots cannot bypass a KO with queued speech");
        a.Scene = Scene(0);
        Check(Play(0, 2, 3000).Left > 0, "duplicate slots remain audible at center after respawn");
        c.Scene = Scene(2);
        Send(2);
        for (int i = 0; i < 14; i++) Energy(0);

        b.Muted = true;
        b.Send(Audio(1, 6000));
        Check(wire.Count == 0, "manual mute suppresses outgoing voice");
        b.Scene = Scene(1, 1 << 1);
        b.Muted = false;
        b.Send(Audio(1, 6000));
        Check(wire.Count == 0, "stock mute suppresses outgoing voice");
        Check(Play(1, 0, 6000) is var spectating && spectating.Left > 0 && spectating.Left == spectating.Right,
              "a stock-muted player hears a living player at center");
        b.Scene = Scene(1);
        Check(Play(0, 1, 6000).Left > 0, "respawn resumes outgoing voice");

        for (int i = 0; i < 14; i++) Energy(0);
        var recorded = new List<Frame>();
        for (int i = 0; i < 6; i++)
        {
            b.Send(Audio(1, 6000));
            recorded.Add(wire.Single(f => f.To == endpoints[0]));
            wire.Clear();
        }
        foreach (int i in new[] { 0, 1, 2, 4, 5 }) Deliver(recorded[i]);
        Deliver(recorded[3]); // A late copy of the lost frame.
        Deliver(recorded[5]); // A duplicate of the most recent frame.
        int[] energy = Enumerable.Range(0, 6).Select(_ => Energy(0).Left).ToArray();
        Check(energy[0] > 0 && energy[1] > 0 && energy[2] > 0 && energy[3] > 0 &&
              energy[3] < energy[2] * 3 / 4 && energy[4] > energy[3] && energy[5] > energy[3],
              "one lost frame is concealed and reordered and duplicated arrivals do not replace it");

        b.Dispose();
        Drain();
        Check(a.Names == "C" && c.Names == "A", "hangup removes the peer");
        foreach (var frame in recorded) Deliver(frame);
        Check(Energy(0) == default && a.Names == "C", "replayed voice does not revive a hung-up peer");
        using var again = Join(1, room);
        peers[1] = again;
        for (int tick = 0; tick < 3; tick++)
        {
            for (int i = 0; i < peers.Length; i++) peers[i].Refresh(routes[i], true);
            Drain();
        }
        Check(a.Names == "B, C" && Play(0, 1, 6000).Left > 0, "a fresh join recovers after leaving voice");
        c.Scene = Scene(1);
        a.Scene = Scene(0, 1 << 1);
        for (int i = 0; i < 6; i++) { Send(1); Send(2); }
        Check(Energy(0) == default, "KO still silences duplicate slots after rejoining");
        // A clean receiver avoids carrying over sounds from the earlier stock and respawn checks.
        using var watcher = Join(0, room);
        a.Dispose();
        Drain();
        peers[0] = watcher;
        c.Scene = Scene(2);
        for (int tick = 0; tick < 3; tick++)
        {
            for (int i = 0; i < peers.Length; i++) peers[i].Refresh(routes[i], true);
            Drain();
        }
        watcher.Scene = Scene(-1);
        var flat = Play(0, 1, 6000);
        Check(flat.Left > 0 && flat.Left == flat.Right, "spectator starts with centered audio");
        watcher.ListenSlot = 2;
        var through = Play(0, 1, 6000);
        Check(through.Left > 10 * through.Right && watcher.Scene.Local == -1, "spectator listens through a fighter without claiming that slot");
        watcher.Scene = Scene(-1, 1 << 2);
        var ko = Play(0, 1, 6000);
        Check(ko.Left > 0 && Math.Abs(ko.Left - ko.Right) < ko.Left / 10, "KO of the chosen fighter returns to normal voice");
        watcher.Scene = Scene(-1, 1 << 1);
        watcher.ListenSlot = 2;
        Check(Play(0, 1, 6000) == default, "following a fighter never unmutes a KO");
        return bad == 0 ? 0 : 1;
    }

    static Near.Scene Scene(int local, int silent = 0)
    {
        const int players = 0b1111;
        return new Near.Scene(local, players, players, silent, new float[] { 0, 0, -100, 0, 100, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
    }
}
