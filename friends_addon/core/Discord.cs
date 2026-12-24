// SPDX-License-Identifier: GPL-3.0-or-later
// Discord's Rich Presence through the Discord app on this PC (its named pipe): shows a card, hears "Join" and "Ask to Join".
// No login, no token. What it is used for: DiscordPlay.cs.
#nullable disable
using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore;

public sealed class DiscordCard
{
    public string Details, State, LargeImage, LargeText;
    public long StartUnixSeconds;
    public string PartyId;
    public int PartySize, PartyMax;
    public string JoinSecret;
    public (string Label, string Url)[] Buttons;

    public bool Same(DiscordCard other)
    {
        if (other == null || Details != other.Details || State != other.State ||
            LargeImage != other.LargeImage || LargeText != other.LargeText ||
            StartUnixSeconds != other.StartUnixSeconds || PartyId != other.PartyId ||
            PartySize != other.PartySize || PartyMax != other.PartyMax ||
            JoinSecret != other.JoinSecret)
            return false;

        var left = Buttons;
        var right = other.Buttons;
        int count = left?.Length ?? 0;
        if (count != (right?.Length ?? 0))
            return false;

        for (int i = 0; i < count; i++)
            if (left[i] != right[i])
                return false;

        return true;
    }

    internal DiscordCard Snapshot()
    {
        var copy = (DiscordCard)MemberwiseClone();
        if (copy.Buttons != null)
            copy.Buttons = ((string Label, string Url)[])copy.Buttons.Clone();
        return copy;
    }
}

public sealed class DiscordLink : IDisposable
{
    private const int MaxFrame = 64 * 1024;
    private readonly string applicationId;
    private readonly Func<int> gamePid;
    private readonly Action<string> log;
    private readonly string pipePrefix;
    private readonly AutoResetEvent wake = new(false);
    private readonly Thread worker;

    private Update desired;
    private Update rejected;
    private Peer peer;
    private NamedPipeClientStream openPipe;
    private int stopping;
    private long sequence;
    private long lastActivityAt = long.MinValue;

    public int ActivityIntervalMs = 4000;

    public event Action<string> Join;
    /// <summary>who (number and name), on which connection, and the way in that Discord had on the card then</summary>
    public event Action<string, string, int, string> JoinRequest;
    /// <summary>a yes that did not reach Discord, or that it did not take: whose</summary>
    public event Action<string> AnswerFailed;
    /// <summary>how long a yes waits for Discord to say that it has this lobby's card</summary>
    public int AnswerWaitMs = 10000;
    /// <summary>which connection this is: a request dies with its own</summary>
    public int Connection => Volatile.Read(ref connection);
    private int connection;

    public DiscordLink(
        string applicationId, Func<int> gamePid, Action<string> log,
        string pipePrefix = "discord-ipc-")
    {
        this.applicationId = applicationId ?? "";
        this.gamePid = gamePid;
        this.log = log;
        this.pipePrefix = pipePrefix ?? "discord-ipc-";

        worker = new Thread(Work) { IsBackground = true, Name = "Discord IPC" };
        try
        {
            worker.Start();
        }
        catch (Exception)
        {
            Volatile.Write(ref stopping, 1);
            wake.Dispose();
            Log("Discord IPC worker could not start.");
        }
    }

    public bool Connected => !Stopping && Volatile.Read(ref peer) != null;
    public string UserName => Stopping ? "" : Volatile.Read(ref peer)?.Name ?? "";

    public void Show(DiscordCard card)
    {
        if (Stopping)
            return;

        try
        {
            Volatile.Write(ref desired, new Update(card?.Snapshot()));
            Signal();
        }
        catch (Exception)
        {
            // Keep the previous card if its replacement could not be copied.
        }
    }

    /// <summary>false: Discord is not there to hear it</summary>
    public bool Answer(string userId, bool yes)
    {
        if (Stopping || string.IsNullOrEmpty(userId))
            return false;

        try
        {
            var current = Volatile.Read(ref peer);
            if (current == null)
                return false;

            // A request belongs to the connection that received it, and a yes to the lobby that is shown now.
            current.Answers.Enqueue((userId, yes, Volatile.Read(ref desired)?.Card?.JoinSecret, Environment.TickCount64 + AnswerWaitMs));
            Signal();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref stopping, 1);
        Signal();
        if (Thread.CurrentThread == worker)
            return;

        try
        {
            if (!worker.Join(850))
                Volatile.Read(ref openPipe)?.Dispose();
        }
        catch (Exception)
        {
        }
    }

    private bool Stopping => Volatile.Read(ref stopping) != 0;

    private void Work()
    {
        try
        {
            int retryMs = 5000;
            while (!Stopping)
            {
                bool wasReady = false;
                try
                {
                    using var pipe = Connect();
                    if (pipe != null)
                    {
                        Volatile.Write(ref openPipe, pipe);
                        RunConnection(pipe, ref wasReady);
                    }
                }
                catch (Exception)
                {
                    if (!Stopping)
                        Log("Discord IPC connection ended.");
                }
                finally
                {
                    Volatile.Write(ref peer, null);
                    Volatile.Write(ref openPipe, null);
                }

                if (wasReady)
                    retryMs = 5000;

                long retryAt = Environment.TickCount64 + retryMs;
                while (!Stopping && Environment.TickCount64 < retryAt)
                    wake.WaitOne((int)Math.Max(0, retryAt - Environment.TickCount64));

                retryMs = Math.Min(60000, retryMs * 2);
            }
        }
        finally
        {
            wake.Dispose();
        }
    }

    private NamedPipeClientStream Connect()
    {
        for (int i = 0; i < 10 && !Stopping; i++)
        {
            NamedPipeClientStream pipe = null;
            try
            {
                pipe = new NamedPipeClientStream(
                    ".", pipePrefix + i.ToString(CultureInfo.InvariantCulture),
                    PipeDirection.InOut, PipeOptions.Asynchronous);
                pipe.Connect(35);
                return pipe;
            }
            catch (Exception ex) when (ex is IOException or TimeoutException
                or UnauthorizedAccessException or ArgumentException)
            {
                pipe?.Dispose();
            }
        }

        return null;
    }

    private void RunConnection(NamedPipeClientStream pipe, ref bool wasReady)
    {
        var invites = new Dictionary<string, string>(StringComparer.Ordinal);
        try { Talk(pipe, invites, ref wasReady); }
        finally
        {
            // A yes dies with its connection: none is said again on another, and the host hears of it.
            var last = Volatile.Read(ref peer);
            Volatile.Write(ref peer, null);
            if (!Stopping)
            {
                foreach (string whose in invites.Values)
                    RaiseAnswerFailed(whose);
                while (last != null && last.Answers.TryDequeue(out var left))
                    if (left.Yes)
                        RaiseAnswerFailed(left.UserId);
            }
        }
    }

    private void Talk(NamedPipeClientStream pipe, Dictionary<string, string> invites, ref bool wasReady)
    {
        if (Stopping)
            return;

        WriteJson(pipe, 0, new JsonObject { ["v"] = 1, ["client_id"] = applicationId });
        var read = BeginRead(pipe);
        long readyBy = Environment.TickCount64 + 5000;
        Peer current = null;
        Update sent = null;
        int activityPid = Environment.ProcessId;
        string lastNonce = null;
        rejected = null;
        string has = null;                                       // the way in on the card that Discord last said it has
        var pending = new List<(string Nonce, string Secret)>(); // cards it has not answered yet, in their order

        while (!Stopping)
        {
            if (read.IsCompleted)
            {
                var frame = read.GetAwaiter().GetResult();
                if (frame.Opcode == 2)
                    return;

                read = BeginRead(pipe);
                if (frame.Opcode == 3)
                    WriteFrame(pipe, 4, frame.Body);
                else if (frame.Opcode == 1)
                {
                    using var json = JsonDocument.Parse(frame.Body);
                    var root = json.RootElement;
                    var data = Property(root, "data");
                    var user = Property(data, "user");
                    string evt = String(root, "evt");
                    string nonce = String(root, "nonce");
                    string userId = String(user, "id");

                    if (current == null && evt == "READY" && !string.IsNullOrEmpty(userId))
                    {
                        Send(pipe, "SUBSCRIBE", evt: "ACTIVITY_JOIN");
                        Send(pipe, "SUBSCRIBE", evt: "ACTIVITY_JOIN_REQUEST");
                        current = new Peer(ShownName(user));
                        Interlocked.Increment(ref connection);
                        Volatile.Write(ref peer, current);
                        wasReady = true;
                    }
                    else if (nonce != null && invites.Remove(nonce, out string whose))
                    {
                        if (evt == "ERROR")
                            RaiseAnswerFailed(whose);
                    }
                    else if (nonce != null && pending.FindIndex(p => p.Nonce == nonce) is >= 0 and var which)
                    {
                        string secret = pending[which].Secret;
                        pending.RemoveRange(0, which + 1);
                        if (evt != "ERROR")
                            has = secret;
                        else
                        {
                            if (nonce == lastNonce)
                                rejected = sent;

                            LogActivityError(data);
                        }
                    }
                    else if (current != null && evt == "ACTIVITY_JOIN")
                    {
                        string secret = String(data, "secret");
                        if (!string.IsNullOrEmpty(secret))
                        {
                            RaiseJoin(secret);
                        }
                    }
                    else if (current != null && evt == "ACTIVITY_JOIN_REQUEST" &&
                        !string.IsNullOrEmpty(userId))
                    {
                        RaiseJoinRequest(userId, ShownName(user), Volatile.Read(ref connection), has);
                    }
                }
            }

            if (Stopping)
                break;

            long now = Environment.TickCount64;
            if (current == null)
            {
                if (now >= readyBy)
                    throw new TimeoutException();

                wake.WaitOne((int)(readyBy - now));
                continue;
            }

            int waitMs = Timeout.Infinite;
            var wanted = Volatile.Read(ref desired);
            // Discord hands out the way in on the card it has. A yes goes only when it said that it has the card of the lobby the
            // yes was said for, and no other is on its way. Silence is never taken for that.
            bool answered = current.Answers.TryPeek(out var answer), lost = false;
            if (answered && answer.Yes)
            {
                lost = answer.Secret == null || answer.Secret != wanted?.Card?.JoinSecret || Equal(wanted, rejected);
                if (!lost && (has != answer.Secret || pending.Exists(p => p.Secret != answer.Secret)))
                {
                    lost = now >= answer.Until;
                    answered = lost;
                    if (!lost)
                        waitMs = (int)(answer.Until - now);
                }
            }
            if (answered)
            {
                current.Answers.TryDequeue(out _);
                if (lost)
                    RaiseAnswerFailed(answer.UserId);
                else
                {
                    string nonce = Send(pipe, answer.Yes ? "SEND_ACTIVITY_JOIN_INVITE" : "CLOSE_ACTIVITY_REQUEST",
                        new JsonObject { ["user_id"] = answer.UserId });
                    if (answer.Yes)
                        invites[nonce] = answer.UserId;
                }
            }

            if (wanted != null && !Equal(wanted, sent) && !Equal(wanted, rejected))
            {
                int interval = Math.Max(0, Volatile.Read(ref ActivityIntervalMs));
                long due = lastActivityAt + interval;
                now = Environment.TickCount64;
                if (now >= due)
                {
                    activityPid = GetPid();
                    // The PID callback can run while another thread replaces the card.
                    wanted = Volatile.Read(ref desired);
                    if (Stopping)
                        break;
                    if (Equal(wanted, sent) || Equal(wanted, rejected))
                        continue;

                    string secret = Cut(wanted.Card?.JoinSecret, 128, 1);
                    var activity = MakeActivity(wanted.Card, secret);
                    lastActivityAt = Environment.TickCount64;
                    lastNonce = SendActivity(pipe, activityPid, activity);
                    pending.Add((lastNonce, wanted.Card?.JoinSecret));
                    sent = wanted;
                    rejected = null;
                    continue;
                }

                waitMs = waitMs < 0 ? (int)(due - now) : (int)Math.Min(waitMs, due - now);
            }

            if (!answered)
                wake.WaitOne(waitMs);
        }

        // Shutdown has a bounded clear even if the last update just went out.
        if (current != null)
        {
            if (sent == null)
                activityPid = GetPid();

            SendActivity(pipe, activityPid, null);
            // (what Discord has not read yet is lost when the pipe closes)
            try { Task.Run(pipe.WaitForPipeDrain).Wait(400); }
            catch (AggregateException) { }
        }
    }

    private int GetPid()
    {
        try
        {
            int pid = gamePid?.Invoke() ?? 0;
            if (pid > 0)
                return pid;
        }
        catch (Exception)
        {
            Log("Discord game PID callback failed.");
        }

        return Environment.ProcessId;
    }

    private static bool Equal(Update left, Update right) =>
        right != null && (left.Card == null ? right.Card == null : left.Card.Same(right.Card));

    private string SendActivity(NamedPipeClientStream pipe, int pid, JsonObject activity) =>
        Send(pipe, "SET_ACTIVITY", new JsonObject { ["pid"] = pid, ["activity"] = activity });

    private string Send(NamedPipeClientStream pipe, string command, JsonObject args = null,
        string evt = null)
    {
        string nonce = (++sequence).ToString(CultureInfo.InvariantCulture);
        var body = new JsonObject { ["cmd"] = command, ["nonce"] = nonce };
        if (args != null)
            body["args"] = args;
        if (evt != null)
            body["evt"] = evt;
        WriteJson(pipe, 1, body);
        return nonce;
    }

    private static JsonObject MakeActivity(DiscordCard card, string secret)
    {
        if (card == null)
            return null;

        var activity = new JsonObject();
        AddText(activity, "details", card.Details);
        AddText(activity, "state", card.State);

        var assets = new JsonObject();
        AddText(assets, "large_image", card.LargeImage);
        AddText(assets, "large_text", card.LargeText);
        if (assets.Count != 0)
            activity["assets"] = assets;

        if (card.StartUnixSeconds > 0)
            activity["timestamps"] = new JsonObject { ["start"] = card.StartUnixSeconds };

        string partyId = Cut(card.PartyId, 128, 2);
        if (partyId != null && partyId != secret)
        {
            var party = new JsonObject { ["id"] = partyId };
            if (card.PartySize > 0 && card.PartySize <= card.PartyMax)
            {
                party["size"] = new JsonArray(
                    JsonValue.Create(card.PartySize), JsonValue.Create(card.PartyMax));
            }
            activity["party"] = party;
        }

        if (secret != null)
            activity["secrets"] = new JsonObject { ["join"] = secret };
        else if (card.Buttons != null)
        {
            var buttons = new JsonArray();
            foreach (var button in card.Buttons)
            {
                string label = Cut(button.Label, 32, 2);
                string url = button.Url;
                if (label == null || url == null || url.Length > 512 ||
                    !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                    uri.Scheme != Uri.UriSchemeHttps || uri.Host.Length == 0 ||
                    !uri.IsWellFormedOriginalString())
                    continue;

                buttons.Add(new JsonObject { ["label"] = label, ["url"] = url });
                if (buttons.Count == 2)
                    break;
            }

            if (buttons.Count > 0)
                activity["buttons"] = buttons;
        }

        return activity;
    }

    private static void AddText(JsonObject obj, string name, string value)
    {
        string text = Cut(value, 128, 2);
        if (text != null)
            obj[name] = text;
    }

    private static string Cut(string value, int max, int min)
    {
        if (value == null || value.Length < min)
            return null;

        int length = Math.Min(value.Length, max);
        if (length < value.Length && char.IsHighSurrogate(value[length - 1]) &&
            char.IsLowSurrogate(value[length]))
            length--;

        return length < min ? null : value[..length];
    }

    private Task<(int Opcode, byte[] Body)> BeginRead(NamedPipeClientStream pipe)
    {
        var read = ReadFrame(pipe);
        _ = read.ContinueWith(static (task, state) =>
        {
            // The final read can finish after the worker has closed the pipe.
            _ = task.Exception;
            ((DiscordLink)state).Signal();
        }, this, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return read;
    }

    private static async Task<(int Opcode, byte[] Body)> ReadFrame(Stream pipe)
    {
        var header = new byte[8];
        await pipe.ReadExactlyAsync(header.AsMemory()).ConfigureAwait(false);
        int opcode = BinaryPrimitives.ReadInt32LittleEndian(header);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
        if (length < 0 || length > MaxFrame)
            throw new InvalidDataException();

        var body = new byte[length];
        await pipe.ReadExactlyAsync(body.AsMemory()).ConfigureAwait(false);
        return (opcode, body);
    }

    private static void WriteJson(Stream pipe, int opcode, JsonObject body) =>
        WriteFrame(pipe, opcode, JsonSerializer.SerializeToUtf8Bytes(body));

    private static void WriteFrame(Stream pipe, int opcode, byte[] body)
    {
        if (body.Length > MaxFrame)
            throw new InvalidDataException();

        var frame = new byte[8 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, opcode);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), body.Length);
        body.CopyTo(frame, 8);

        using var timeout = new CancellationTokenSource(300);
        pipe.WriteAsync(frame.AsMemory(), timeout.Token).AsTask().GetAwaiter().GetResult();
    }

    private static JsonElement Property(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value)
            ? value : default;

    private static string String(JsonElement obj, string name)
    {
        var value = Property(obj, name);
        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static string ShownName(JsonElement user)
    {
        string globalName = String(user, "global_name");
        return string.IsNullOrWhiteSpace(globalName) ? String(user, "username") ?? "" : globalName;
    }

    // Discord's own words can hold what it was sent (the way in, somebody's number): only its number for the error is said.
    private void LogActivityError(JsonElement data)
    {
        var code = Property(data, "code");
        Log("Discord rejected SET_ACTIVITY" + (code.ValueKind == JsonValueKind.Number && code.TryGetInt32(out int n) ? " (" + n.ToString(CultureInfo.InvariantCulture) + ")." : "."));
    }

    private void RaiseAnswerFailed(string userId)
    {
        try { AnswerFailed?.Invoke(userId); }
        catch (Exception) { Log("Discord AnswerFailed handler failed."); }
    }

    private void RaiseJoin(string secret)
    {
        var handlers = Join;
        if (handlers == null)
            return;

        foreach (Action<string> handler in handlers.GetInvocationList())
        {
            try { handler(secret); }
            catch (Exception) { Log("Discord Join handler failed."); }
        }
    }

    private void RaiseJoinRequest(string userId, string name, int on, string shown)
    {
        var handlers = JoinRequest;
        if (handlers == null)
            return;

        foreach (Action<string, string, int, string> handler in handlers.GetInvocationList())
        {
            try { handler(userId, name, on, shown); }
            catch (Exception) { Log("Discord JoinRequest handler failed."); }
        }
    }

    private void Signal()
    {
        try { wake.Set(); }
        catch (ObjectDisposedException) { }
    }

    private void Log(string message)
    {
        try { log?.Invoke(message); }
        catch (Exception) { }
    }

    private sealed record Update(DiscordCard Card);

    private sealed class Peer(string name)
    {
        internal readonly string Name = name;
        internal readonly ConcurrentQueue<(string UserId, bool Yes, string Secret, long Until)> Answers = new();
    }
}
