// SPDX-License-Identifier: GPL-3.0-or-later
// The Discord client against a stand-in for the Discord app, and what goes into a card.
#nullable disable
using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore;

public static class DiscordTests
{
    public static void Words(Action<bool, string> check)
    {
        string open = Friends.RoomCode(System.Net.IPAddress.Parse("8.8.8.8"), 39420), home = Friends.RoomCode(System.Net.IPAddress.Parse("192.168.1.5"), 39420);
        string room = "a-" + new string('7', 20), url = "https://github.com/a/b/releases/latest";
        string secret = DiscordWords.Secret(open, room);
        check(secret.Length is > 0 and <= 128 && DiscordWords.Read(secret, out var c, out var r) && c == open && r == room, "the way in goes there and back whole, within Discord's 128 letters");
        check(new[] { "", null, "osf1|", secret + "x", secret + "|x", secret + "\n", " " + secret, secret.Replace("a-", "b-"), secret.Replace(open, "UUUUU-UUUUU"), "os2|a|1.2.3.4:1||7" }.All(s => !DiscordWords.Read(s, out var x, out var y) && x == "" && y == ""), "a way in that is not whole is none");
        check(DiscordWords.Secret(open, "smash") == "", "an ordinary room has none");
        var host = DiscordWords.Card(true, true, 3, open, room, url, DateTime.UtcNow);
        check(host.JoinSecret == secret && host.Buttons == null && host.PartySize == 3 && host.PartyMax == 8 && !(host.PartyId + host.Details + host.State + host.LargeText).Contains(new string('7', 6)) && !(host.PartyId + host.Details + host.State).Contains(open), "the host's card: a way in, no buttons, and neither room nor address in what everybody sees");
        foreach (var (what, card) in new[] { ("a guest's", DiscordWords.Card(false, true, 2, open, room, url, DateTime.UtcNow)), ("a host's that only the home network reaches", DiscordWords.Card(true, true, 1, home, room, url, DateTime.UtcNow)), ("a host's without a code yet", DiscordWords.Card(true, false, 1, "", room, url, DateTime.UtcNow)) })
            check(card.JoinSecret == null && card.PartyId == null && card.Buttons.Length == 2 && card.Buttons[1].Url == url && card.Buttons.All(b => b.Url.StartsWith("https://")), what + " card: the downloads, and no way in");
        var now = DateTimeOffset.FromUnixTimeSeconds(1800000000).UtcDateTime;
        check(DiscordWords.Official("os2|r|1.2.3.4:39420||10.0.0.7", now) == "r 1.2.3.4:39420 - 10.0.0.7 1800000000\n" && DiscordWords.Official("os2|a|lobby.example:5|abc|K7Q2P", now) == "a lobby.example:5 abc K7Q2P 1800000000\n", "a Join of the game itself is kept as its next start reads it");
        check(new[] { null, "", secret, "os2|x|a:1||b", "os2|a|a b||c", "os2|a|a:1||c\nd", "os2|a|a:1|b", "os2|a||b|c" }.All(s => DiscordWords.Official(s, now) == ""), "nothing else is");
    }

    public static void Run(Action<bool, string> check)
    {
        const int intervalMs = 300;
        const string appId = "123456789012345678";
        const string joinSecret = "private-friend-ticket";
        const string requestId = "234567890123456789";
        string prefix = "open-smash-discord-test-" + Guid.NewGuid().ToString("N") + "-";
        using var deadline = new CancellationTokenSource(8700);
        var logs = new ConcurrentQueue<string>();
        var joined = new TaskCompletionSource<(string Secret, int Thread)>();
        var requested = new TaskCompletionSource<(string Id, string Name, int Thread)>();

        void Verify(bool ok, string name)
        {
            check(ok, name);
            if (!ok)
                throw new CheckFailed();
        }

        try
        {
            using var server = new FakeDiscord(prefix, deadline.Token);
            using var link = new DiscordLink(appId, () => 4242, logs.Enqueue, prefix)
            {
                ActivityIntervalMs = intervalMs
            };
            int testThread = Environment.CurrentManagedThreadId;
            link.Join += _ => throw new InvalidOperationException("Private handler data");
            link.Join += secret => joined.TrySetResult((secret, Environment.CurrentManagedThreadId));
            link.JoinRequest += (id, name, _, _) =>
                requested.TrySetResult((id, name, Environment.CurrentManagedThreadId));

            void Ready(FakeDiscord fake, string username, string globalName)
            {
                fake.Accept();
                var hello = fake.ReadJson(0);
                Verify(hello.GetProperty("v").GetInt32() == 1 &&
                    hello.GetProperty("client_id").GetString() == appId, "IPC handshake");
                fake.Json(new
                {
                    evt = "READY",
                    data = new
                    {
                        user = new { id = "345678901234567890", username, global_name = globalName }
                    }
                });
                var join = fake.Command("SUBSCRIBE");
                var request = fake.Command("SUBSCRIBE");
                Verify(join.GetProperty("evt").GetString() == "ACTIVITY_JOIN" &&
                    request.GetProperty("evt").GetString() == "ACTIVITY_JOIN_REQUEST",
                    "Both activity subscriptions");
            }

            DiscordCard JoinCard() => new()
            {
                Details = new string('x', 127) + "\U0001F680",
                State = "x",
                LargeImage = "stadium",
                LargeText = "Main stage",
                StartUnixSeconds = 1700000000,
                PartyId = "party-1",
                PartySize = 2,
                PartyMax = 4,
                JoinSecret = joinSecret,
                Buttons = [("Ignored", "https://example.com/ignored")]
            };

            link.Show(JoinCard());
            Ready(server, "local-user", "Local Player");
            var first = server.Command("SET_ACTIVITY");
            var args = first.GetProperty("args");
            var activity = args.GetProperty("activity");
            var party = activity.GetProperty("party");
            Verify(link.Connected && link.UserName == "Local Player", "READY user");
            Verify(args.GetProperty("pid").GetInt32() == 4242 &&
                activity.GetProperty("secrets").GetProperty("join").GetString() == joinSecret &&
                !activity.TryGetProperty("buttons", out _) &&
                activity.GetProperty("details").GetString() == new string('x', 127) &&
                !activity.TryGetProperty("state", out _) &&
                activity.GetProperty("assets").GetProperty("large_image").GetString() == "stadium" &&
                activity.GetProperty("assets").GetProperty("large_text").GetString() == "Main stage" &&
                activity.GetProperty("timestamps").GetProperty("start").GetInt64() == 1700000000 &&
                party.GetProperty("id").GetString() == "party-1" &&
                party.GetProperty("size")[0].GetInt32() == 2 &&
                party.GetProperty("size")[1].GetInt32() == 4, "Join card JSON");

            link.Show(JoinCard());
            Verify(server.Quiet(intervalMs + 60), "Equal card produces no SET_ACTIVITY");

            var error = new
            {
                cmd = "SET_ACTIVITY",
                evt = "ERROR",
                nonce = first.GetProperty("nonce").GetString(),
                data = new { message = "Activity was rejected" }
            };
            server.Json(error);
            server.Json(error);
            Verify(server.Quiet(80), "Rejected activity produces no retry");

            DiscordCard ButtonsCard(string details) => new()
            {
                Details = details,
                Buttons =
                [
                    ("Insecure", "http://example.com/insecure"),
                    ("Too long", "https://example.com/" + new string('x', 512)),
                    (new string('b', 32) + "extra", "https://example.com/play"),
                    ("Rules", "https://example.com/rules"),
                    ("Extras", "https://example.com/extras")
                ]
            };

            link.Show(ButtonsCard("With buttons"));
            activity = Activity(server.Command("SET_ACTIVITY"));
            var buttons = activity.GetProperty("buttons");
            Verify(!activity.TryGetProperty("secrets", out _) && buttons.GetArrayLength() == 2 &&
                buttons[0].GetProperty("label").GetString() == new string('b', 32) &&
                buttons[0].GetProperty("url").GetString() == "https://example.com/play" &&
                buttons[1].GetProperty("url").GetString() == "https://example.com/rules",
                "Buttons card JSON");

            var updateTimer = Stopwatch.StartNew();
            link.Show(ButtonsCard("Superseded"));
            link.Show(ButtonsCard("Newest card"));
            Verify(server.Quiet(120), "No activity update early in the rate window");
            activity = Activity(server.Command("SET_ACTIVITY"));
            Verify(activity.GetProperty("details").GetString() == "Newest card" &&
                updateTimer.ElapsedMilliseconds >= intervalMs - 35,
                "Only the newest card is sent at the rate limit");

            server.Json(new { evt = "ACTIVITY_JOIN", data = new { secret = joinSecret } });
            server.Json(new
            {
                evt = "ACTIVITY_JOIN_REQUEST",
                data = new
                {
                    user = new { id = requestId, username = "requester", global_name = "Guest Player" }
                }
            });
            var joinEvent = joined.Task.WaitAsync(deadline.Token).GetAwaiter().GetResult();
            var requestEvent = requested.Task.WaitAsync(deadline.Token).GetAwaiter().GetResult();
            Verify(joinEvent.Secret == joinSecret && joinEvent.Thread != testThread &&
                requestEvent == (requestId, "Guest Player", joinEvent.Thread),
                "Join events run on the worker even if a handler throws");

            string unsent = null;
            link.AnswerFailed += id => unsent = id;
            Verify(link.Answer(requestId, true) && server.Quiet(120) && unsent == requestId,
                "A yes with no way in on the card is said to have failed");
            var again = JoinCard();
            again.Details = "The lobby after it";
            unsent = null;
            link.Show(again);
            link.Answer(requestId, true);
            var shownFirst = server.Command("SET_ACTIVITY");
            Verify(server.Quiet(150), "A yes waits until Discord has the lobby it was said for");
            server.Json(new { cmd = "SET_ACTIVITY", evt = (string)null, nonce = shownFirst.GetProperty("nonce").GetString() });
            link.Answer(requestId, false);
            Verify(server.Command("SEND_ACTIVITY_JOIN_INVITE").GetProperty("args")
                .GetProperty("user_id").GetString() == requestId &&
                server.Command("CLOSE_ACTIVITY_REQUEST").GetProperty("args")
                .GetProperty("user_id").GetString() == requestId, "Both answer commands");

            // Another lobby: silence is no consent, and a yes that waits is lost with the connection.
            link.AnswerWaitMs = 200;
            var other = JoinCard(); other.Details = "Another lobby"; other.JoinSecret += "2";
            unsent = null; link.Show(other); link.Answer(requestId, true);
            var unheard = server.Command("SET_ACTIVITY");
            Verify(server.Quiet(400) && unsent == requestId, "Discord never says that it has the new lobby: nobody is let in, and that is said");
            link.AnswerWaitMs = 10000; unsent = null;
            link.Show(again); link.Answer(requestId, true);
            var back = server.Command("SET_ACTIVITY");
            server.Json(new { cmd = "SET_ACTIVITY", evt = (string)null, nonce = unheard.GetProperty("nonce").GetString() });
            Verify(server.Quiet(150) && unsent == null, "The answer to the card before does not count for this one");
            server.Json(new { cmd = "SET_ACTIVITY", evt = (string)null, nonce = back.GetProperty("nonce").GetString() });
            Verify(server.Command("SEND_ACTIVITY_JOIN_INVITE").GetProperty("args").GetProperty("user_id").GetString() == requestId, "Its own does");

            byte[] ping = Encoding.UTF8.GetBytes("{ \"test\" : \"pong\" }\n");
            server.Send(3, ping);
            var pong = server.Read();
            Verify(pong.Opcode == 4 && ping.AsSpan().SequenceEqual(pong.Body),
                "Pong echoes the exact ping payload");
            Verify(logs.Count(line => line.Contains("rejected SET_ACTIVITY",
                StringComparison.Ordinal)) == 1 && logs.All(line => !line.Contains("Activity was rejected")) &&
                logs.All(line => !line.Contains(joinSecret, StringComparison.Ordinal) &&
                    !line.Contains(requestId, StringComparison.Ordinal) &&
                    !line.Contains("Private handler data", StringComparison.Ordinal)),
                "Activity error logged once and private values omitted");

            server.Send(1, [], declaredLength: 65537);
            Verify(server.Closed() && !link.Connected, "Oversized frame closes the connection");
            Verify(SpinWait.SpinUntil(() => unsent == requestId, 1000), "A yes that Discord had not confirmed is said to be lost with the connection");
            server.Dispose();

            using var restarted = new FakeDiscord(prefix, deadline.Token);
            Ready(restarted, "after-restart", null);
            activity = Activity(restarted.Command("SET_ACTIVITY"));
            Verify(link.Connected && link.UserName == "after-restart" &&
                activity.GetProperty("details").GetString() == "The lobby after it",
                "Reconnect restores subscriptions and the latest card");

            // (Discord always reads: what it had not read would be gone with the pipe)
            var clear = Task.Run(() => restarted.Command("SET_ACTIVITY"));
            var disposeTimer = Stopwatch.StartNew();
            link.Dispose();
            Verify(disposeTimer.ElapsedMilliseconds < 1000 &&
                Activity(clear.GetAwaiter().GetResult()).ValueKind == JsonValueKind.Null &&
                restarted.Closed() && !link.Connected, "Dispose clears activity and closes the pipe");
        }
        catch (CheckFailed)
        {
        }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException or
            IOException or JsonException or InvalidOperationException or
            System.Collections.Generic.KeyNotFoundException)
        {
            check(false, "Fake Discord exchange failed: " + ex);
        }
    }

    internal static JsonElement Activity(JsonElement command) =>
        command.GetProperty("args").GetProperty("activity");

    private sealed class CheckFailed : Exception
    {
    }

    internal sealed class FakeDiscord(string prefix, CancellationToken deadline) : IDisposable
    {
        private readonly NamedPipeServerStream pipe = new(
            prefix + "0", PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous);
        private Task<(int Opcode, byte[] Body)> pending;

        internal void Accept() =>
            pipe.WaitForConnectionAsync(deadline).GetAwaiter().GetResult();

        internal void Json<T>(T value) => Send(1, JsonSerializer.SerializeToUtf8Bytes(value));

        internal void Send(int opcode, byte[] body, int? declaredLength = null)
        {
            var frame = new byte[8 + body.Length];
            BinaryPrimitives.WriteInt32LittleEndian(frame, opcode);
            BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), declaredLength ?? body.Length);
            body.CopyTo(frame, 8);
            pipe.WriteAsync(frame.AsMemory(), deadline).AsTask().GetAwaiter().GetResult();
        }

        internal (int Opcode, byte[] Body) Read(int timeoutMs = Timeout.Infinite)
        {
            // Keep the same read after a quiet-period timeout so partial frames stay intact.
            pending ??= ReadFrame();
            var result = pending.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs), deadline)
                .GetAwaiter().GetResult();
            pending = null;
            return result;
        }

        internal JsonElement ReadJson(int opcode)
        {
            var frame = Read();
            if (frame.Opcode != opcode)
                throw new IOException($"Expected opcode {opcode}, received {frame.Opcode}.");

            using var json = JsonDocument.Parse(frame.Body);
            return json.RootElement.Clone();
        }

        internal JsonElement Command(string name)
        {
            var root = ReadJson(1);
            if (root.GetProperty("cmd").GetString() != name ||
                string.IsNullOrEmpty(root.GetProperty("nonce").GetString()))
                throw new IOException($"Expected {name} with a nonce.");

            return root;
        }

        internal bool Quiet(int milliseconds)
        {
            try { Read(milliseconds); return false; }
            catch (TimeoutException) { return true; }
        }

        internal bool Closed()
        {
            try { Read(750); return false; }
            catch (IOException) { return true; }
            catch (TimeoutException) { return false; }
        }

        private async Task<(int Opcode, byte[] Body)> ReadFrame()
        {
            var header = new byte[8];
            await pipe.ReadExactlyAsync(header.AsMemory(), deadline).ConfigureAwait(false);
            int opcode = BinaryPrimitives.ReadInt32LittleEndian(header);
            int length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
            if (length < 0 || length > 65536)
                throw new InvalidOperationException("Client sent an invalid frame length.");

            var body = new byte[length];
            await pipe.ReadExactlyAsync(body.AsMemory(), deadline).ConfigureAwait(false);
            return (opcode, body);
        }

        public void Dispose() => pipe.Dispose();
    }
}
