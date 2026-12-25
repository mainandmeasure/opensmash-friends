// SPDX-License-Identifier: GPL-3.0-or-later
// The launcher's tab and the companion talk over a named pipe only this Windows user can open. Nothing listens on the
// network for it. One JSON text a line: commands one way, views the other.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore
{
    public static class FriendsPlace
    {
        /// <summary>the friends' own folder, out of every update's way (OPENSMASH_FRIENDS_DIR moves it: tests)</summary>
        public static string Folder => Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_DIR") is { Length: > 0 } dir ? dir
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenSmashFriends");

        /// <summary>the same OpenSmash folder, however it is written</summary>
        public static bool SameRoot(string a, string b)
        {
            static string Real(string p)
            {
                try { p = Path.GetFullPath(p); return Path.TrimEndingDirectorySeparator(Directory.ResolveLinkTarget(p, true)?.FullName ?? p); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return p; }
            }
            return a.Length > 0 && b.Length > 0 && string.Equals(Real(a), Real(b), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>one name for each Windows user and folder: the pipe's and the single instance's</summary>
        public static string Name
        {
            get
            {
                string who = Environment.UserDomainName + "\\" + Environment.UserName + "|" + Path.GetFullPath(Folder).ToUpperInvariant();
                return "OpenSmashFriends-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(who)), 0, 8);
            }
        }
    }

    /// <summary>Lines from a pipe: none longer than max, and one that began must end within 10 seconds.</summary>
    sealed class PipeLines
    {
        readonly Stream _from;
        readonly int _max;
        readonly byte[] _buffer = new byte[4096];
        int _at, _length;

        public PipeLines(Stream from, int max) { _from = from; _max = max; }

        /// <summary>null at the end; IOException for a line that is too long or too slow</summary>
        public async Task<string?> Next(CancellationToken stop, bool hurry = false)
        {
            using var line = new MemoryStream();
            using var slow = CancellationTokenSource.CreateLinkedTokenSource(stop);
            if (hurry) slow.CancelAfter(Link.Patience);
            while (true)
            {
                if (_at == _length)
                {
                    if (line.Length > 0 && !hurry) { hurry = true; slow.CancelAfter(Link.Patience); }
                    try { _length = await _from.ReadAsync(_buffer, slow.Token); }
                    catch (OperationCanceledException) when (!stop.IsCancellationRequested) { throw new IOException("the other side is too slow"); }
                    _at = 0;
                    if (_length == 0) return null;
                }
                int end = Array.IndexOf(_buffer, (byte)'\n', _at, _length - _at), take = (end < 0 ? _length : end) - _at;
                if (line.Length + take > _max) throw new IOException("a line is too long");
                line.Write(_buffer, _at, take);
                _at += take + (end < 0 ? 0 : 1);
                if (end >= 0) return Encoding.UTF8.GetString(line.GetBuffer(), 0, (int)line.Length);
            }
        }
    }

    static class Link
    {
        public static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);
        public const int CommandMax = 20000, ViewMax = 4_000_000;

        public static async Task Write(Stream to, string text, CancellationToken stop)
        {
            using var slow = CancellationTokenSource.CreateLinkedTokenSource(stop);
            slow.CancelAfter(Patience);
            await to.WriteAsync(Encoding.UTF8.GetBytes(text + "\n"), slow.Token);
        }
    }

    public enum ClientRole { New, Handoff, Launcher, Refused }

    public sealed class FriendsServer : IDisposable
    {
        readonly CancellationTokenSource _stop = new();
        readonly List<Client> _clients = new();
        readonly SynchronizationContext _home;
        readonly Action<Client, FriendsCommand> _got;
        readonly Action<Client> _gone;

        public sealed class Client : IFriendsFront
        {
            internal NamedPipeServerStream Pipe = null!;
            internal string Pending = "";
            internal bool Sending;
            internal readonly Dictionary<int, TaskCompletionSource<(bool, bool)>> Asks = new();
            public FriendsAsk? Asking { get; internal set; }
            public Action Push = () => { };
            static int _asks = RandomNumberGenerator.GetInt32(int.MaxValue / 2);   // (an answer to a companion before this one fits none of its questions)
            internal bool Gone;
            /// <summary>what it said it is. New: nothing yet. Handoff: a second start or the setup, told only which folder
            /// this is for and whether it is free. Launcher: this folder's own, the only one that sees and steers Friends.
            /// Refused: another folder's launcher, told why; what it sends after that ends the line.</summary>
            public ClientRole Role;
            public bool IsLauncher => Role == ClientRole.Launcher;
            public bool Busy;
            public bool CanPublic { get; set; }
            internal bool Ended;   // (its line is over, also for what it had already sent)
            TaskCompletionSource<int>? _public;
            public int Show, ShowFriends, PublicStart, ArenaStart;
            public bool ArenaHost;
            public bool StartArena(bool host) { if (!CanPublic || Gone) return false; ArenaHost = host; ArenaStart++; Push(); return true; }

            public async Task<(bool Yes, bool Silence)> Ask(FriendsAsk ask)
            {
                if (Gone) return (false, false);
                ask.Id = Interlocked.Increment(ref _asks);
                var answer = new TaskCompletionSource<(bool, bool)>(TaskCreationOptions.RunContinuationsAsynchronously);
                Asks[ask.Id] = answer;
                Asking = ask;
                Push();
                var first = await Task.WhenAny(answer.Task, Task.Delay(TimeSpan.FromMinutes(3)));
                Asks.Remove(ask.Id);
                if (Asking == ask) Asking = null;
                Push();
                return first == answer.Task ? await answer.Task : (false, false);
            }

            public void Answer(string id, bool yes, bool silence)
            {
                if (int.TryParse(id, out int n) && Asks.TryGetValue(n, out var answer)) answer.TrySetResult((yes, silence));
            }

            public async Task<int> StartPublic()
            {
                if (!CanPublic || Gone) return 0;
                PublicStart++;
                _public?.TrySetResult(0);
                var asked = _public = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                Push();
                await Task.WhenAny(asked.Task, Task.Delay(TimeSpan.FromMinutes(10)));   // (it may ask something first, or build mods)
                return asked.Task.IsCompleted ? await asked.Task : 0;
            }

            /// <summary>the launcher's answer to its last public start: the game's process id, 0 when there is none</summary>
            public void PublicStarted(string request, int process)
            {
                if (request == PublicStart.ToString()) _public?.TrySetResult(process);
            }
        }

        /// <summary>ends the line; Listen then takes the client off the list</summary>
        public void Close(Client client) { client.Ended = true; client.Pipe.Dispose(); }

        /// <summary>got and gone are called on the thread this is made on</summary>
        public FriendsServer(Action<Client, FriendsCommand> got, Action<Client> gone)
        {
            _home = SynchronizationContext.Current ?? throw new InvalidOperationException("no home thread");
            _got = got;
            _gone = gone;
            _ = Accept();
        }

        public IReadOnlyList<Client> Clients => _clients;

        async Task Accept()
        {
            while (!_stop.IsCancellationRequested)
            {
                NamedPipeServerStream? pipe = null;
                try
                {
                    pipe = new NamedPipeServerStream(FriendsPlace.Name, PipeDirection.InOut, 8, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await pipe.WaitForConnectionAsync(_stop.Token);
                    var client = new Client { Pipe = pipe };
                    _clients.Add(client);
                    _ = Listen(client);
                }
                catch (OperationCanceledException) { pipe?.Dispose(); return; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { pipe?.Dispose(); await Task.Delay(1000); }
            }
        }

        async Task Listen(Client client)
        {
            try
            {
                var lines = new PipeLines(client.Pipe, Link.CommandMax);
                bool first = true;   // (who connects says who it is at once)
                while (await lines.Next(_stop.Token, first) is { } line)
                {
                    first = false;
                    if (JsonSerializer.Deserialize<FriendsCommand>(line) is not { } command || !command.Whole()) break;
                    _got(client, command);
                    if (client.Ended) break;   // (what came in the same reading is not looked at)
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException or JsonException) { }   // (a line that is no command ends the connection)
            client.Gone = true;
            _clients.Remove(client);
            foreach (var a in client.Asks.Values.ToList()) a.TrySetResult((false, false));
            client.PublicStarted(client.PublicStart.ToString(), 0);
            client.Pipe.Dispose();
            if (!_stop.IsCancellationRequested) _gone(client);
        }

        /// <summary>the newest view only: one still being sent is followed by the last, not by every one between</summary>
        public async void Send(Client client, FriendsView view)
        {
            client.Pending = JsonSerializer.Serialize(view);
            if (client.Sending) return;
            client.Sending = true;
            try
            {
                while (client.Pending.Length > 0)
                {
                    string text = client.Pending;
                    client.Pending = "";
                    await Link.Write(client.Pipe, text, _stop.Token);
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException) { client.Pipe.Dispose(); }   // (Listen then ends it)
            client.Sending = false;
        }

        public void Dispose()
        {
            _stop.Cancel();
            foreach (var c in _clients.ToList()) c.Pipe.Dispose();
        }
    }

    /// <summary>the launcher's side: keeps the line up and says when a new view came (off the window's thread)</summary>
    public sealed class FriendsClient : IFriendsLink, IDisposable
    {
        readonly CancellationTokenSource _stop = new();
        readonly SemaphoreSlim _write = new(1, 1);
        readonly Action _changed;
        readonly Func<FriendsCommand> _hello;
        NamedPipeClientStream? _pipe;

        public FriendsView View { get; private set; } = new();
        public bool Connected { get; private set; }
        /// <summary>called when no companion answers (at most every 15 s)</summary>
        public Action? Missing;

        public FriendsClient(Func<FriendsCommand> hello, Action changed)
        {
            _hello = hello;
            _changed = changed;
            _ = Task.Run(Run);
        }

        async Task Run()
        {
            var asked = DateTime.MinValue;
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    using var pipe = new NamedPipeClientStream(".", FriendsPlace.Name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await pipe.ConnectAsync(2000, _stop.Token);
                    _pipe = pipe;
                    await SendAsync(_hello());
                    var lines = new PipeLines(pipe, Link.ViewMax);
                    while (await lines.Next(_stop.Token) is { } line)
                    {
                        var view = JsonSerializer.Deserialize<FriendsView>(line);
                        if (view == null) continue;
                        View = view;
                        Connected = true;
                        _changed();
                    }
                }
                catch (OperationCanceledException) { break; }
                catch (TimeoutException) { if (DateTime.UtcNow - asked > TimeSpan.FromSeconds(15)) { asked = DateTime.UtcNow; Missing?.Invoke(); } }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ObjectDisposedException) { }
                _pipe = null;
                if (Connected) { Connected = false; _changed(); }
                try { await Task.Delay(1000, _stop.Token); } catch (OperationCanceledException) { break; }
            }
        }

        public void Send(FriendsCommand command) => _ = SendAsync(command);

        public async Task<bool> SendAsync(FriendsCommand command)
        {
            var pipe = _pipe;
            if (pipe == null) return false;
            await _write.WaitAsync();
            try { await Link.Write(pipe, JsonSerializer.Serialize(command), _stop.Token); return true; }
            catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException) { return false; }
            finally { _write.Release(); }
        }

        public void Dispose() => _stop.Cancel();
    }
}
