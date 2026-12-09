using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Threading;
using Fabx.Core.Native;
using Microsoft.Win32.SafeHandles;

namespace Fabx.Core.Ipc
{
    /// <summary>
    /// The service's side of the pipe: up to 16 instances, one owned by the acceptor (listening) and up to 15 serving a connection each,
    /// every one in its own thread. When a client connects, the acceptor keeps that instance while it waits for a serving slot, then
    /// creates the replacement listener, and only then hands the connected instance to a serving thread. So while the server runs
    /// the acceptor always owns an instance, and our own instances never make the creation of the next one fail with PIPE_BUSY.
    /// What can still happen: Windows refuses to create an instance (it is reported, and retried), and then the name is held only by
    /// the instances that are serving. Whenever none of ours is open, the next one is created with FILE_FLAG_FIRST_PIPE_INSTANCE, so
    /// a name taken by another program is noticed and reported.
    /// A connection holds its instance only while the request is read (at most 5 s) and the handler runs; the reply goes into the
    /// outbound buffer (large enough for any reply) and the handle is closed at once, whether or not the client ever reads it, which
    /// it still can. Long polls are capped per client and in total, so they never take every serving slot.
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
        private static readonly TimeSpan ReadDeadline = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan WriteDeadline = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan BusyRetry = TimeSpan.FromMilliseconds(100);

        private readonly string _name;
        private readonly Func<PipeRequest, PeerInfo, PeerLevel, PipeResponse> _handle;
        private readonly Func<PeerInfo, PeerLevel> _level;
        private readonly Action<string> _report;
        private readonly TimeSpan _retry;
        private readonly string _sddl;
        private readonly ManualResetEventSlim _stop = new(false);
        private readonly CancellationTokenSource _cancel = new();
        private readonly SemaphoreSlim _serving = new(MaxServing, MaxServing);
        private readonly ConcurrentDictionary<NamedPipeServerStream, byte> _open = new();
        private readonly System.Collections.Generic.HashSet<Thread> _threads = new();
        private readonly object _threadsLock = new();
        private readonly object _pollsLock = new();
        private readonly System.Collections.Generic.Dictionary<int, int> _polls = new();
        private int _pollsTotal;
        private readonly Thread _acceptor;
        private string _lastReport = "";
        private DateTime _lastReportUtc = DateTime.MinValue;
        private int _disposed;

        public FabxPipeServer(string pipeName, Func<PipeRequest, PeerInfo, PeerLevel, PipeResponse> handle,
            Func<PeerInfo, PeerLevel> level, Action<string> report)
            : this(pipeName, handle, level, report, null, null) { }

        /// <summary>
        /// For tests: a shorter retry interval, and another SDDL. The service runs as SYSTEM, which the real SDDL lets create further
        /// instances; a test process (an ordinary user) needs that right added to open more than the first one.
        /// </summary>
        internal FabxPipeServer(string pipeName, Func<PipeRequest, PeerInfo, PeerLevel, PipeResponse> handle,
            Func<PeerInfo, PeerLevel> level, Action<string> report, TimeSpan? retryInterval, string? sddl)
        {
            _name = pipeName;
            _handle = handle;
            _level = level;
            _report = report;
            _retry = retryInterval ?? TimeSpan.FromMinutes(1);
            _sddl = sddl ?? PipeNames.Sddl;
            _acceptor = new Thread(AcceptLoop) { IsBackground = true, Name = "FABX pipe " + pipeName };
            _acceptor.Start();
        }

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
                            // The client left before the connection was made: the replacement first, then the failed instance is closed.
                            listener = Create(out wait2);
                            Close(current);
                            if (listener == null) _stop.Wait(wait2);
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
                        Report("error en el canal de FABX: " + e.GetType().Name + ": " + e.Message);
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
                    Report("otro programa ocupa el canal de FABX (\\\\.\\pipe\\" + _name + "): FABX no puede hablar con la bandeja; se reintenta cada minuto");
                    wait = _retry;
                }
                else
                {
                    Report("no se puede crear el canal de FABX: " + e.GetType().Name + ": " + e.Message);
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
            // The serving slot is already taken; the thread gives it back when it ends.
            var thread = new Thread(() => Serve(pipe, acceptedUtc)) { IsBackground = true, Name = "FABX pipe client" };
            try
            {
                // Started and registered under one lock, and the thread removes itself under the same lock: it can neither be left
                // behind in the set nor be joined by Dispose before it has started.
                lock (_threadsLock)
                {
                    thread.Start();
                    _threads.Add(thread);
                }
            }
            catch (Exception e)
            {
                Report("no se puede atender una conexión del canal de FABX: " + e.GetType().Name + ": " + e.Message);
                Close(pipe);
                try { _serving.Release(); } catch (ObjectDisposedException) { }
            }
        }

        private void Serve(NamedPipeServerStream pipe, DateTime acceptedUtc)
        {
            try
            {
                // Who is it, before reading anything: a client we do not trust is answered and dropped at once.
                var client = PipePeers.Identify(pipe, acceptedUtc);
                if (client == null || _level(new PeerInfo(client.Pid, client.Image, client.ProcessSession, false)) == PeerLevel.Refused)
                {
                    Send(pipe, PipeResponse.Fail("cliente no reconocido"));
                    return;
                }

                var response = Answer(pipe, client);
                if (response != null) Send(pipe, response);
            }
            catch (Exception e) when (e is IOException || e is TimeoutException || e is ObjectDisposedException || e is InvalidOperationException
                || e is UnauthorizedAccessException || e is InvalidDataException || e is AggregateException || e is OperationCanceledException)
            {
                // The client left or was too slow: nothing to answer.
            }
            catch (Exception e)
            {
                Report("error en el canal de FABX: " + e.GetType().Name + ": " + e.Message);
            }
            finally
            {
                Close(pipe);   // the handle first, then the slot is free again
                try { _serving.Release(); } catch (ObjectDisposedException) { }
                lock (_threadsLock) _threads.Remove(Thread.CurrentThread);
            }
        }

        /// <summary>The answer to the connection; null when there is nothing to say (the client sent nothing).</summary>
        private PipeResponse? Answer(NamedPipeServerStream pipe, IdentifiedClient client)
        {
            byte[] data;
            try { data = PipeFraming.Read(pipe, ReadDeadline); }
            catch (InvalidDataException) { return PipeResponse.Fail("mensaje no válido"); }
            catch (EndOfStreamException) { return null; }
            // A TimeoutException (or an I/O error) is handled by the caller: it only closes.

            var request = Messages.ParseRequest(data);
            if (request == null || !Valid(request)) return PipeResponse.Fail("mensaje no válido");

            PeerInfo? peer;
            try { peer = PipePeers.ClientOf(pipe, client); }
            catch (Exception e) when (e is Win32Exception || e is ArgumentException) { peer = null; }
            if (peer == null) return PipeResponse.Fail("cliente no reconocido");

            var level = _level(peer);
            if (level == PeerLevel.Refused) return PipeResponse.Fail("cliente no reconocido");
            if (!Authorization.Allows(level, request.Op)) return PipeResponse.Fail("necesita confirmación de Windows");

            var polling = false;
            if (request.Op == Ops.Status && request.AfterVersion >= 0)
            {
                // A client may have two long polls open; one more is answered at once with the current status.
                if (EnterPoll(peer.Pid)) polling = true;
                else request.AfterVersion = -1;
            }
            try { return _handle(request, peer, level) ?? PipeResponse.Fail("error interno"); }
            catch (Exception e)
            {
                Report("error al atender «" + request.Op + "»: " + e.GetType().Name + ": " + e.Message);
                return PipeResponse.Fail("error interno");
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
                Report("no se puede escribir la respuesta: " + e.Message);
                bytes = Messages.Serialize(PipeResponse.Fail("error interno"));
            }
            if (bytes.Length > PipeFraming.MaxMessageBytes) bytes = Messages.Serialize(PipeResponse.Fail("respuesta demasiado grande"));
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
        private void Report(string message)
        {
            lock (_pollsLock)
            {
                var now = DateTime.UtcNow;
                if (message == _lastReport && now - _lastReportUtc < TimeSpan.FromMinutes(1)) return;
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
