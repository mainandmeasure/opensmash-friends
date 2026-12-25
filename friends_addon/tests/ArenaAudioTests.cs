// SPDX-License-Identifier: GPL-3.0-or-later
using System.Net;
using System.Reflection;
using OpenSmash.FriendsCore;

static class ArenaAudioTests
{
    public static void Run(Action<bool,string> check)
    {
        var sounds = Enumerable.Range(0, 8).Select(ArenaSounds.Make).ToArray();
        check(sounds.Select(s => s.Length).Distinct().Count() == 8 && sounds.All(s =>
            s.Length <= VoiceCodec.Rate && s.All(v => Math.Abs((int)v) < 17000) && s.Any(v => v > 100)), "eight short sounds");
        check(ArenaSounds.Make(8).Length == 0, "no ninth sound");
        var wav = new MemoryStream();
        using var w = new BinaryWriter(wav, System.Text.Encoding.ASCII, true);
        const int bytes = 11 * 44100 * 4;
        w.Write("RIFF"u8); w.Write(36 + bytes); w.Write("WAVEfmt "u8); w.Write(16);
        w.Write((short)1); w.Write((short)2); w.Write(44100); w.Write(44100 * 4);
        w.Write((short)4); w.Write((short)16); w.Write("data"u8); w.Write(bytes);
        for (int i = 0; i < bytes / 4; i++) { w.Write((short)2000); w.Write((short)0); }
        wav.Position = 0;
        var song = ArenaSounds.Wave(wav);
        check(song.Length == 160000 && song[0] == 0 && song[320] == 500 && song[^1] == 0, "10 seconds, downmix, fade");
        wav.SetLength(wav.Length - 1); wav.Position = 0;
        check(ArenaSounds.Wave(wav).Length == 0, "truncated song refused");
        Near.Scene Scene(int a, int b) => new(0, 3, 0, 0, [], false, null, [(byte)a, (byte)b, 255, 255, 255, 255, 255, 255]);
        var seats = new Near.Scene(2, 6, 6, 4, [0, 0, 11, 12, 21, 22, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], true, null, [255, 3, 2, 255, 255, 255, 255, 255]).Packed();
        check(seats is { Local: 1, Present: 3, Positioned: 3, Silent: 2 } && seats.XY[0] == 11 && seats.XY[3] == 22 && seats.StocksOf(0) == 3 && seats.StocksOf(1) == 2, "seats 1 and 2 fight: places 0 and 1");
        check(new Near.Scene(-1, 6, 0, 0, []).Packed() is { Local: -1, Present: 3 } && Scene(1, 1).Packed().Local == 0, "a watcher, and places without a gap");
        var finish = new ArenaFinish();
        finish.Look(Scene(1, 0), 2);
        check(!finish.Won, "no win from an isolated frame");
        finish.Look(Scene(1, 1), 2); finish.Look(Scene(1, 255), 2);
        check(!finish.Won, "unknown count");
        finish.Look(Scene(0, 1), 2);
        check(!finish.Won && finish.Winner == 1, "opponent won");
        finish.Look(Scene(1, 0), 2);
        check(!finish.Won, "contradictory result cannot play a song");
        finish = new();
        finish.Look(Scene(1, 1), 2); finish.Look(Scene(1, 0), 2);
        check(finish.Won, "local last stock");
        finish = new();
        finish.Look(Scene(1, 1) with { Local = -1 }, 2); finish.Look(Scene(1, 0) with { Local = -1 }, 2);
        check(finish.Winner == 0 && !finish.Won, "watchers have no victory song");
        finish = new();
        finish.Look(Scene(3, 1), 2); finish.Over(Scene(3, 1) with { Local = -1 });
        check(finish.Winner == -1, "nobody lost the last stock");
        finish.Over(Scene(3, 0) with { Local = -1 });
        check(finish.Won, "the last stock is lost with the end");

        // Real group framing over in-memory callbacks only. No sockets or audio devices.
        var left = new IPEndPoint(IPAddress.Loopback, 0);
        var right = new IPEndPoint(IPAddress.IPv6Loopback, 0);
        string salt = Guid.NewGuid().ToString();
        var wire = new System.Collections.Concurrent.ConcurrentQueue<byte[]>();
        using var a = new LobbyVoice((_, data) => wire.Enqueue(data));
        using var b = new LobbyVoice((_, data) => a.Receive(right, data));
        void Drain() { while (wire.TryDequeue(out var packet)) b.Receive(left, packet); }
        for (int i = 0; i < 3; i++)
        {
            a.Refresh(new() { [right] = "guest" }, true, new() { [right] = salt }); Drain();
            b.Refresh(new() { [left] = "host" }, true, new() { [left] = salt });
        }
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        ulong scope = SmashList.IdOf(salt);
        void Board(LobbyVoice side, string who, bool mute = false) =>
            typeof(LobbyVoice).GetMethod("Board", flags)!.Invoke(side, [scope, new[] { who }, mute, -1]);
        bool Play() => (bool)typeof(LobbyVoice).GetMethod("PlayClip", flags)!.Invoke(a, [0, ""])!;
        check(!Play(), "off outside arena");
        Board(a, "outside"); check(!Play(), "only arena peers");
        Board(a, "guest"); Board(b, "host");
        a.Scene = Scene(1, 1);
        check(!Play(), "no play in match");
        a.Scene = Near.Scene.None;
        check(Play() && !Play(), "cooldown");
        check(SpinWait.SpinUntil(() => wire.Count >= 4, 1000), "voice frames sent");
        Drain();
        int[] mix = new int[VoiceCodec.Samples * 2];
        b.Mix(mix, b.Scene);
        check(mix.Any(x => x != 0), "board plays in voice mix");
        // the winner's song: heard by who only watched once the winner says so, not without
        string tuneFile = Path.GetTempFileName();
        File.WriteAllBytes(tuneFile, new byte[32000].Select((_, i) => (byte)(i % 50)).ToArray());
        int Song(bool told, bool fought)
        {
            typeof(LobbyVoice).GetField("_again", flags)!.SetValue(a, 0L);
            foreach (object p in ((System.Collections.IDictionary)typeof(LobbyVoice).GetField("_peers", flags)!.GetValue(b)!).Values) p.GetType().GetField("Sound")!.SetValue(p, null);
            typeof(LobbyVoice).GetField("_victoryUntil", flags)!.SetValue(b, 0L);
            typeof(LobbyVoice).GetField("_fought", flags)!.SetValue(b, long.MinValue / 2);
            if (fought) typeof(LobbyVoice).GetMethod("BeginFight", flags)!.Invoke(b, null);
            SpinWait.SpinUntil(() => !(bool)typeof(LobbyVoice).GetField("_busy", flags)!.GetValue(a)!, 1000);
            Board(a, "guest"); Board(b, "host");
            if (told) b.Winner("host");
            wire.Clear();
            check((bool)typeof(LobbyVoice).GetMethod("PlayClip", flags)!.Invoke(a, [8, tuneFile])!, "the song goes out");
            check(SpinWait.SpinUntil(() => wire.Count >= 4, 1000), "song frames sent");
            Drain(); Array.Clear(mix); b.Mix(mix, b.Scene);
            return mix.Count(x => x != 0);
        }
        check(Song(false, false) == 0, "no song of somebody who did not say that they won");
        check(Song(true, false) > 0, "the watcher hears the winner's song");
        check(Song(true, true) == 0, "who fought goes by their own game");
        File.Delete(tuneFile);
        Board(b, "host", true);
        Array.Clear(mix); b.Mix(mix, b.Scene);
        check(mix.All(x => x == 0), "board mute clears queue");
        int index = 0;
        for (ushort i = 0; i < 4; i++) a.Send(VoiceCodec.Pack(i, sounds[0], ref index));
        Drain(); b.Mix(mix, b.Scene);
        check(mix.Any(x => x != 0), "speech still heard");
    }
}
