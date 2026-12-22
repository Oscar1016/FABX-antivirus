using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Fabx.Core.Native;
using Microsoft.Win32.SafeHandles;

using Fabx.Core.Localization;

namespace Fabx.Core.Ipc
{
    /// <summary>
    /// The service's side of the pipe: up to 16 instances, one owned by the acceptor and up to 15 others, each holding a slot until its
    /// handle is closed: a connection being served (in its own thread), or one whose client has its answer and has not closed its end
    /// yet. When a client connects, the acceptor keeps that instance while it waits for a slot, then creates the replacement listener
    /// (with that slot taken, our own instances cannot make this fail with PIPE_BUSY), and only then hands the connected instance to a
    /// serving thread. When a client leaves before its connection is made, the acceptor keeps the failed instance until its replacement
    /// exists (with every slot held, that waits for one of them to close). So while the server runs the acceptor always owns an
    /// instance, except when the replacement of a connected instance cannot be created for another reason, or after an unexpected error
    /// (both reported, and retried): then the name is held only by the other instances. Whenever none of ours is open, the next one is
    /// created with FILE_FLAG_FIRST_PIPE_INSTANCE, so a name taken by another program is noticed and reported. While one of ours is open
    /// a busy name is read as "all 16 instances are in use" and retried quietly: a foreign program that holds the name then is only
    /// noticed (and reported) once none of ours is open.
    /// A client we refuse is answered before anything is read from it, and closed at once. A client we accept may hold
    /// <see cref="MaxConnectionsPerClient"/> connections, counted until it closes its end; one more gets a short refusal at once.
    /// Its request is read within 5 s. The handler's answer goes into the outbound buffer (large enough for any answer), so it never
    /// waits for the client; the instance then stays open, with no thread, until the client closes its end or writes anything more
    /// (that ends the instance, and the unread answer is thrown away), so the answers a client can leave unread in the kernel are bounded. The server's own
    /// refusals are short, and written and closed at once.
    /// Long polls are capped per client and in total, so they never take every slot.
    /// It refuses clients and operations the level does not allow before calling <c>handle</c>, and one bad client never stops it.
    /// </summary>
    public sealed class FabxPipeServer : IDisposable
    {
        public const int MaxInstances = 16;
        private const int MaxServing = MaxInstances - 1;
        /// <summary>Long polls one client may have open at once; the next is answered at once. Tests change it.</summary>
        internal int MaxPollsPerClient = 2;
        /// <summary>Long polls open at once across all clients, so they never take every serving slot. Tests change it.</summary>
        internal int MaxPollsTotal = 10;
        /// <summary>Connections one client may hold at once, until it closes its end; the next gets a short refusal. Tests change it.</summary>
        internal int MaxConnectionsPerClient = 4;
        /// <summary>For tests: runs in the acceptor just before it waits for a client on a new listening instance (given to the constructor, so the first wait counts too).</summary>
        private readonly Action? _beforeWaitForConnection;
        private static readonly TimeSpan ReadDeadline = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan WriteDeadline = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan BusyRetry = TimeSpan.FromMilliseconds(100);

        private readonly string _name;
        private readonly Func<PipeRequest, PeerInfo, PeerLevel, PipeResponse> _handle;
        private readonly Func<PeerInfo, PeerLevel> _level;
        private readonly Action<ReasonText> _report;
        /// <summary>For an Elevated client about to do something only Elevated may: null to go on, or the text of the refusal. Checked on every such request, never cached.</summary>
        private readonly Func<PeerInfo, DateTime, string?>? _elevatedCheck;
        private readonly TimeSpan _retry;
        private readonly string _sddl;
        private readonly ManualResetEventSlim _stop = new(false);
        private readonly ManualResetEventSlim _listening = new(false);   // never disposed: a late wait must not throw
        private readonly CancellationTokenSource _cancel = new();
        private readonly SemaphoreSlim _serving = new(MaxServing, MaxServing);
        private readonly ConcurrentDictionary<NamedPipeServerStream, byte> _open = new();
        private readonly System.Collections.Generic.HashSet<Thread> _threads = new();
        private readonly object _threadsLock = new();
        private readonly object _pollsLock = new();
        private readonly System.Collections.Generic.Dictionary<int, int> _polls = new();
        private int _pollsTotal;
        private readonly object _connectionsLock = new();
        private readonly System.Collections.Generic.Dictionary<int, System.Collections.Generic.List<Connection>> _connections = new();
        private readonly Thread _acceptor;
        private ReasonText? _lastReport;
        private DateTime _lastReportUtc = DateTime.MinValue;
        private int _disposed;

        public FabxPipeServer(string pipeName, Func<PipeRequest, PeerInfo, PeerLevel, PipeResponse> handle,
            Func<PeerInfo, PeerLevel> level, Action<ReasonText> report)
            : this(pipeName, handle, level, report, null, null) { }

        /// <summary>As above, with a check run when an Elevated client asks for something only Elevated may do (the service checks the helper's modules).</summary>
        public FabxPipeServer(string pipeName, Func<PipeRequest, PeerInfo, PeerLevel, PipeResponse> handle,
            Func<PeerInfo, PeerLevel> level, Action<ReasonText> report, Func<PeerInfo, DateTime, string?> elevatedCheck)
            : this(pipeName, handle, level, report, null, null, null, elevatedCheck) { }

        /// <summary>
        /// For tests: a shorter retry interval, and another SDDL. The service runs as SYSTEM, which the real SDDL lets create further
        /// instances; a test process (an ordinary user) needs that right added to open more than the first one.
        /// <paramref name="beforeWaitForConnection"/> is set before the acceptor starts, so it sees every wait from the first.
        /// </summary>
        internal FabxPipeServer(string pipeName, Func<PipeRequest, PeerInfo, PeerLevel, PipeResponse> handle,
            Func<PeerInfo, PeerLevel> level, Action<ReasonText> report, TimeSpan? retryInterval, string? sddl, Action? beforeWaitForConnection = null,
            Func<PeerInfo, DateTime, string?>? elevatedCheck = null)
        {
            _elevatedCheck = elevatedCheck;
            _beforeWaitForConnection = beforeWaitForConnection;
            _name = pipeName;
            _handle = handle;
            _level = level;
            _report = report;
            _retry = retryInterval ?? TimeSpan.FromMinutes(1);
            _sddl = sddl ?? PipeNames.Sddl;
            _acceptor = new Thread(AcceptLoop) { IsBackground = true, Name = "FABX pipe " + pipeName };
            _acceptor.Start();
        }

        /// <summary>Waits until the server has its first instance (clients can connect); false when the time runs out.</summary>
        public bool WaitUntilListening(TimeSpan timeout) => _listening.Wait(timeout);

        private void AcceptLoop()
        {
            NamedPipeServerStream? listener = null;
            try
            {
                while (!_stop.IsSet)
                {
                    try
                    {
                        if (listener == null)
                        {
                            listener = Create(out var wait);
                            if (listener == null) { _stop.Wait(wait); continue; }
                        }

                        _listening.Set();
                        _beforeWaitForConnection?.Invoke();
                        var connected = true;
                        try { listener.WaitForConnection(); }
                        catch (Exception e) when (e is IOException || e is ObjectDisposedException || e is InvalidOperationException || e is OperationCanceledException)
                        {
                            connected = false;
                        }
                        if (_stop.IsSet) break;
                        var accepted = DateTime.UtcNow;

                        var current = listener;
                        TimeSpan wait2;
                        if (!connected)
                        {
                            // The client left before the connection was made. The failed instance stays open, and keeps the name, until
                            // its replacement exists (with every slot held, that waits for one of them to close); only then is it closed.
                            var replacement = Create(out wait2);
                            while (replacement == null && !_stop.IsSet)
                            {
                                _stop.Wait(wait2);
                                if (!_stop.IsSet) replacement = Create(out wait2);
                            }
                            listener = replacement;
                            Close(current);
                            continue;
                        }

                        // A serving slot first (the connected instance stays ours meanwhile), then the replacement listener,
                        // and only then the connected instance goes to its serving thread.
                        try { _serving.Wait(_cancel.Token); }
                        catch (OperationCanceledException) { break; }   // the finally closes it
                        var slotOwned = true;
                        try
                        {
                            listener = Create(out wait2);
                            slotOwned = false;
                            StartServing(current, accepted);   // from here on the serving thread owns the slot
                        }
                        finally { if (slotOwned) { try { _serving.Release(); } catch (ObjectDisposedException) { } } }
                        if (listener == null) _stop.Wait(wait2);
                    }
                    catch (Exception e)
                    {
                        Report(Reasons.PipeError.With(e.GetType().Name, e.Message));
                        if (listener != null) { Close(listener); listener = null; }
                        _stop.Wait(TimeSpan.FromSeconds(1));
                    }
                }
            }
            finally
            {
                if (listener != null) Close(listener);
            }
        }

        /// <summary>A new instance, registered as open; null (and how long to wait) when it cannot be created now.</summary>
        private NamedPipeServerStream? Create(out TimeSpan wait)
        {
            wait = TimeSpan.Zero;
            var first = _open.IsEmpty;   // no instance of ours is open: the name must be ours alone
            try
            {
                var pipe = CreateInstance(first);
                _open[pipe] = 0;
                return pipe;
            }
            catch (Exception e) when (e is Win32Exception || e is IOException || e is ArgumentException || e is InvalidOperationException || e is NotSupportedException)
            {
                var native = (e as Win32Exception)?.NativeErrorCode ?? 0;
                if (!first && native == NativeMethods.ERROR_PIPE_BUSY)
                {
                    wait = BusyRetry;   // all 16 instances are in use: try again in a moment
                }
                else if (first && (native == NativeMethods.ERROR_ACCESS_DENIED || native == NativeMethods.ERROR_PIPE_BUSY))
                {
                    Report(Reasons.PipeNameTaken.With(_name));
                    wait = _retry;
                }
                else
                {
                    Report(Reasons.PipeCannotCreate.With(e.GetType().Name, e.Message));
                    wait = _retry < TimeSpan.FromSeconds(5) ? _retry : TimeSpan.FromSeconds(5);
                }
                return null;
            }
        }

        private NamedPipeServerStream CreateInstance(bool first)
        {
            if (!NativeMethods.ConvertStringSecurityDescriptorToSecurityDescriptor(_sddl, 1, out var descriptor, out _))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var attributes = new NativeMethods.SECURITY_ATTRIBUTES
                {
                    nLength = Marshal.SizeOf<NativeMethods.SECURITY_ATTRIBUTES>(),
                    lpSecurityDescriptor = descriptor,
                    bInheritHandle = 0,
                };
                var openMode = NativeMethods.PIPE_ACCESS_DUPLEX | NativeMethods.FILE_FLAG_OVERLAPPED;
                if (first) openMode |= NativeMethods.FILE_FLAG_FIRST_PIPE_INSTANCE;
                var raw = NativeMethods.CreateNamedPipe(@"\\.\pipe\" + _name, openMode,
                    NativeMethods.PIPE_TYPE_BYTE | NativeMethods.PIPE_READMODE_BYTE | NativeMethods.PIPE_WAIT | NativeMethods.PIPE_REJECT_REMOTE_CLIENTS,
                    MaxInstances, PipeFraming.MaxMessageBytes + 4, 64 * 1024, 0, ref attributes);
                if (raw == NativeMethods.InvalidHandleValue) throw new Win32Exception(Marshal.GetLastWin32Error());
                var handle = new SafePipeHandle(raw, ownsHandle: true);
                try { return new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, handle); }
                catch { handle.Dispose(); throw; }
            }
            finally { NativeMethods.LocalFree(descriptor); }
        }

        private void StartServing(NamedPipeServerStream pipe, DateTime acceptedUtc)
        {
            // The slot is already taken; it is given back when the instance is closed (by the thread, or when a parked client closes).
            var thread = new Thread(() => Serve(pipe, acceptedUtc)) { IsBackground = true, Name = "FABX pipe client" };
            try
            {
                // Registered and started under one lock, and the thread removes itself under the same lock: it can neither be left
                // behind in the set nor be joined by Dispose before it has started. Nothing can fail once it has started, so the
                // catch below never gives back a slot the thread will give back too.
                lock (_threadsLock)
                {
                    _threads.Add(thread);
                    try { thread.Start(); }
                    catch { _threads.Remove(thread); throw; }
                }
            }
            catch (Exception e)
            {
                Report(Reasons.PipeCannotServe.With(e.GetType().Name, e.Message));
                Close(pipe);
                ReleaseSlot();
            }
        }

        private void Serve(NamedPipeServerStream pipe, DateTime acceptedUtc)
        {
            Connection? counted = null;
            var parked = false;
            try
            {
                // Who is it, before reading anything: a client we do not trust is answered and dropped at once.
                var client = PipePeers.Identify(pipe, acceptedUtc);
                if (client == null || _level(new PeerInfo(client.Pid, client.Image, client.ProcessSession, false)) == PeerLevel.Refused)
                {
                    Send(pipe, PipeResponse.Fail(Ops.NotRecognizedError));
                    return;
                }

                // A client holds a few connections at most, until it closes them; one more gets a short refusal at once.
                counted = OpenConnection(client.Pid, pipe);
                if (counted == null)
                {
                    Send(pipe, PipeResponse.Fail(Reasons.TooManyConnectionsEs));
                    return;
                }

                var response = Answer(pipe, client, acceptedUtc, out var fromHandler);
                if (response == null) return;
                Send(pipe, response);
                if (fromHandler)
                {
                    Park(counted);
                    parked = true;
                }
            }
            catch (Exception e) when (e is IOException || e is TimeoutException || e is ObjectDisposedException || e is InvalidOperationException
                || e is UnauthorizedAccessException || e is InvalidDataException || e is AggregateException || e is OperationCanceledException)
            {
                // The client left or was too slow: nothing to answer.
            }
            catch (Exception e)
            {
                Report(Reasons.PipeError.With(e.GetType().Name, e.Message));
            }
            finally
            {
                // The handle first, then the slot is free again. A counted connection has the slot: it is given back when the connection
                // ends, here or, for a parked one, when its client closes.
                if (counted == null) { Close(pipe); ReleaseSlot(); }
                else if (!parked) End(counted);
                lock (_threadsLock) _threads.Remove(Thread.CurrentThread);
            }
        }

        private void ReleaseSlot()
        {
            try { _serving.Release(); } catch (ObjectDisposedException) { }
        }

        /// <summary>
        /// A connection counted against its client's limit, from when the client is identified until it closes its end. It holds the
        /// serving slot of its instance until then.
        /// </summary>
        private sealed class Connection
        {
            public Connection(NamedPipeServerStream pipe, int pid) { Pipe = pipe; Pid = pid; }
            public NamedPipeServerStream Pipe { get; }
            public int Pid { get; }
            public int Ended;
        }

        /// <summary>
        /// Counts one more connection of <paramref name="pid"/>; null when the client already holds <see cref="MaxConnectionsPerClient"/>.
        /// Before saying no, the connections whose client has closed its end are let go: that close may not have been noticed yet.
        /// </summary>
        private Connection? OpenConnection(int pid, NamedPipeServerStream pipe)
        {
            lock (_connectionsLock)
            {
                if (_connections.TryGetValue(pid, out var held) && held.Count >= MaxConnectionsPerClient)
                    foreach (var c in held.ToArray())
                        if (ClientLeft(c.Pipe)) End(c);
                if (!_connections.TryGetValue(pid, out held)) held = null;
                // One that is being closed by its own thread right now is still in the list, but no longer counts.
                if (held != null && held.Count(c => Volatile.Read(ref c.Ended) == 0) >= MaxConnectionsPerClient) return null;
                if (held == null) _connections[pid] = held = new System.Collections.Generic.List<Connection>();
                var connection = new Connection(pipe, pid);
                held.Add(connection);
                return connection;
            }
        }

        /// <summary>
        /// The answer is written: the instance stays open (with its slot, and no thread) until the client closes its end or writes anything
        /// more (the pending read ends then, the instance is disconnected and closed), so the connections a client keeps, and the answers it
        /// leaves unread, count against its limit.
        /// </summary>
        private void Park(Connection connection)
        {
            System.Threading.Tasks.Task<int> read;
            try { read = connection.Pipe.ReadAsync(new byte[1], 0, 1); }
            catch (Exception) { End(connection); return; }
            // Whatever ended the read (the client closed, or wrote more than its one request), the unread answer is thrown away first:
            // a client that keeps its end open must not keep an answer in the kernel once it no longer counts.
            read.ContinueWith(t =>
            {
                _ = t.Exception;
                try { connection.Pipe.Disconnect(); } catch (Exception) { }
                End(connection);
            }, CancellationToken.None,
                System.Threading.Tasks.TaskContinuationOptions.ExecuteSynchronously, System.Threading.Tasks.TaskScheduler.Default);
        }

        /// <summary>Closes a counted connection, stops counting it and gives its slot back; only the first call does anything.</summary>
        private void End(Connection connection)
        {
            if (Interlocked.Exchange(ref connection.Ended, 1) != 0) return;
            Close(connection.Pipe);
            lock (_connectionsLock)
            {
                if (_connections.TryGetValue(connection.Pid, out var held) && held.Remove(connection) && held.Count == 0)
                    _connections.Remove(connection.Pid);
            }
            ReleaseSlot();
        }

        /// <summary>Whether the client has closed its end: Windows then says the pipe is broken (or this end is already disconnected or closed).</summary>
        private static bool ClientLeft(NamedPipeServerStream pipe)
        {
            try
            {
                if (NativeMethods.PeekNamedPipe(pipe.SafePipeHandle, IntPtr.Zero, 0, IntPtr.Zero, out _, IntPtr.Zero)) return false;
                var error = Marshal.GetLastWin32Error();
                return error == NativeMethods.ERROR_BROKEN_PIPE || error == NativeMethods.ERROR_NO_DATA || error == NativeMethods.ERROR_PIPE_NOT_CONNECTED
                    || error == NativeMethods.ERROR_BAD_PIPE;
            }
            catch (InvalidOperationException) { return true; }   // disposed
        }

        /// <summary>
        /// The answer to the connection; null when there is nothing to say (the client sent nothing). <paramref name="fromHandler"/>:
        /// the answer is the handler's, which can be large; the server's own refusals are short.
        /// </summary>
        private PipeResponse? Answer(NamedPipeServerStream pipe, IdentifiedClient client, DateTime acceptedUtc, out bool fromHandler)
        {
            fromHandler = false;
            byte[] data;
            try { data = PipeFraming.Read(pipe, ReadDeadline); }
            catch (InvalidDataException) { return PipeResponse.Fail(Reasons.BadMessageEs); }
            catch (EndOfStreamException) { return null; }
            // A TimeoutException (or an I/O error) is handled by the caller: it only closes.

            var request = Messages.ParseRequest(data);
            if (request == null || !Valid(request)) return PipeResponse.Fail(Reasons.BadMessageEs);

            PeerInfo? peer;
            try { peer = PipePeers.ClientOf(pipe, client); }
            catch (Exception e) when (e is Win32Exception || e is ArgumentException) { peer = null; }
            if (peer == null) return PipeResponse.Fail(Ops.NotRecognizedError);

            var level = _level(peer);
            if (level == PeerLevel.Refused) return PipeResponse.Fail(Ops.NotRecognizedError);
            if (!Authorization.Allows(level, request.Op)) return PipeResponse.Fail(Reasons.NeedsConfirmationEs);
            if (level == PeerLevel.Elevated && Ops.MinLevel(request.Op) == PeerLevel.Elevated && _elevatedCheck?.Invoke(peer, acceptedUtc) is { } refusal)
                return PipeResponse.Fail(refusal);

            var polling = false;
            if (request.Op == Ops.Status && request.AfterVersion >= 0)
            {
                // A client may have two long polls open; one more is answered at once with the current status.
                if (EnterPoll(peer.Pid)) polling = true;
                else request.AfterVersion = -1;
            }
            try
            {
                var answer = _handle(request, peer, level);
                if (answer == null) return PipeResponse.Fail(Reasons.InternalErrorEs);
                fromHandler = true;
                return answer;
            }
            catch (Exception e)
            {
                Report(Reasons.PipeRequestFailed.With(request.Op, e.GetType().Name, e.Message));
                return PipeResponse.Fail(Reasons.InternalErrorEs);
            }
            finally { if (polling) LeavePoll(peer.Pid); }
        }

        private bool EnterPoll(int pid)
        {
            lock (_pollsLock)
            {
                _polls.TryGetValue(pid, out var n);
                if (n >= MaxPollsPerClient || _pollsTotal >= MaxPollsTotal) return false;
                _polls[pid] = n + 1;
                _pollsTotal++;
                return true;
            }
        }

        private void LeavePoll(int pid)
        {
            lock (_pollsLock)
            {
                if (!_polls.TryGetValue(pid, out var n)) return;
                _pollsTotal--;
                if (n <= 1) _polls.Remove(pid); else _polls[pid] = n - 1;
            }
        }

        private static bool Valid(PipeRequest r)
        {
            if (Ops.MinLevel(r.Op) == null) return false;
            if (Ops.NeedsId(r.Op) && string.IsNullOrEmpty(r.Id)) return false;
            if (r.Op == Ops.History && (r.Count < 1 || r.Count > 500)) return false;
            return true;
        }

        private void Send(NamedPipeServerStream pipe, PipeResponse response)
        {
            byte[] bytes;
            try { bytes = Messages.Serialize(response); }
            catch (System.Runtime.Serialization.SerializationException e)
            {
                Report(Reasons.PipeCannotAnswer.With(e.Message));
                bytes = Messages.Serialize(PipeResponse.Fail(Reasons.InternalErrorEs));
            }
            if (bytes.Length > PipeFraming.MaxMessageBytes) bytes = Messages.Serialize(PipeResponse.Fail(Reasons.AnswerTooBigEs));
            // The reply (at most 1 MiB) fits in the outbound buffer, so this never waits for the client; the caller then closes the handle
            // and the client can still read what was written.
            PipeFraming.Write(pipe, bytes, WriteDeadline);
        }

        /// <summary>
        /// Closes the handle, and only then forgets the instance (so "none open" really means none). No Disconnect: it would throw away
        /// a reply the client has not read yet; closing the handle leaves it readable.
        /// </summary>
        private void Close(NamedPipeServerStream pipe)
        {
            try { pipe.Dispose(); } catch (Exception) { }
            _open.TryRemove(pipe, out _);
        }

        /// <summary>The same message is reported at most once a minute.</summary>
        private void Report(ReasonText message)
        {
            lock (_pollsLock)
            {
                var now = DateTime.UtcNow;
                if (message.Equals(_lastReport) && now - _lastReportUtc < TimeSpan.FromMinutes(1)) return;
                _lastReport = message;
                _lastReportUtc = now;
            }
            try { _report(message); } catch (Exception) { }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _stop.Set();
            _cancel.Cancel();
            // Wake the listening instance so its wait ends (read and write rights only: the pipe's SDDL allows no more to a user).
            try
            {
                using var knock = new NamedPipeClientStream(".", _name, PipeAccessRights.ReadData | PipeAccessRights.WriteData,
                    PipeOptions.None, System.Security.Principal.TokenImpersonationLevel.Identification, HandleInheritability.None);
                knock.Connect(300);
            }
            catch (Exception) { }
            var deadline = DateTime.UtcNow.AddSeconds(3);
            _acceptor.Join(Math.Max(1, (int)(deadline - DateTime.UtcNow).TotalMilliseconds));
            foreach (var pipe in _open.Keys) { try { pipe.Dispose(); } catch (Exception) { } }
            Thread[] serving;
            lock (_threadsLock) serving = new System.Collections.Generic.List<Thread>(_threads).ToArray();
            foreach (var thread in serving) thread.Join(Math.Max(1, (int)(deadline - DateTime.UtcNow).TotalMilliseconds));
            if (_acceptor.IsAlive) return;   // it still uses them: leave them to the finalizer
            _stop.Dispose();
            _cancel.Dispose();
            _serving.Dispose();
        }
    }
}
