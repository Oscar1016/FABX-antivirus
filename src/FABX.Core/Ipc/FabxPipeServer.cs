using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Fabx.Core.Native;
using Microsoft.Win32.SafeHandles;

namespace Fabx.Core.Ipc
{
    /// <summary>
    /// The service's side of the pipe. One instance always listens while up to 15 others serve a connection each, every one in its own
    /// thread. It refuses clients and operations the level does not allow before calling <c>handle</c>, and one bad client never
    /// stops it.
    /// </summary>
    public sealed class FabxPipeServer : IDisposable
    {
        public const int MaxInstances = 16;
        private static readonly TimeSpan ReadDeadline = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan WriteDeadline = TimeSpan.FromSeconds(10);

        private readonly string _name;
        private readonly Func<PipeRequest, PeerInfo, PeerLevel, PipeResponse> _handle;
        private readonly Func<PeerInfo, PeerLevel> _level;
        private readonly Action<string> _report;
        private readonly TimeSpan _retry;
        private readonly ManualResetEventSlim _stop = new(false);
        private readonly CancellationTokenSource _cancel = new();
        private readonly SemaphoreSlim _slots = new(MaxInstances, MaxInstances);
        private readonly ConcurrentDictionary<NamedPipeServerStream, byte> _open = new();
        private readonly Thread _acceptor;
        private bool _disposed;

        private readonly string _sddl;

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
            var first = true;
            while (!_stop.IsSet)
            {
                try
                {
                    _slots.Wait(_cancel.Token);
                }
                catch (OperationCanceledException) { }
                if (_stop.IsSet) break;

                NamedPipeServerStream pipe;
                try
                {
                    pipe = CreateInstance(first);
                }
                catch (Exception e) when (e is Win32Exception || e is IOException || e is ArgumentException || e is InvalidOperationException || e is NotSupportedException)
                {
                    _slots.Release();
                    var native = (e as Win32Exception)?.NativeErrorCode ?? 0;
                    if (first && (native == NativeMethods.ERROR_ACCESS_DENIED || native == NativeMethods.ERROR_PIPE_BUSY))
                        Report("otro programa ocupa el canal de FABX (\\\\.\\pipe\\" + _name + "): FABX no puede hablar con la bandeja; se reintenta cada minuto");
                    else
                        Report("no se puede crear el canal de FABX: " + e.GetType().Name + ": " + e.Message);
                    _stop.Wait(_retry);
                    continue;
                }
                first = false;

                _open[pipe] = 0;
                try
                {
                    pipe.WaitForConnection();
                }
                catch (Exception e) when (e is IOException || e is ObjectDisposedException || e is InvalidOperationException || e is OperationCanceledException)
                {
                    Close(pipe);
                    continue;
                }
                if (_stop.IsSet) { Close(pipe); break; }

                var served = pipe;
                new Thread(() => Serve(served)) { IsBackground = true, Name = "FABX pipe client" }.Start();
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
                    MaxInstances, 64 * 1024, 64 * 1024, 0, ref attributes);
                if (raw == NativeMethods.InvalidHandleValue) throw new Win32Exception(Marshal.GetLastWin32Error());
                var handle = new SafePipeHandle(raw, ownsHandle: true);
                try { return new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, handle); }
                catch { handle.Dispose(); throw; }
            }
            finally { NativeMethods.LocalFree(descriptor); }
        }

        private void Serve(NamedPipeServerStream pipe)
        {
            try
            {
                var response = Answer(pipe);
                if (response != null) Send(pipe, response);
            }
            catch (Exception e) when (e is IOException || e is TimeoutException || e is ObjectDisposedException || e is InvalidOperationException
                || e is UnauthorizedAccessException || e is InvalidDataException || e is AggregateException)
            {
                // The client left or was too slow: nothing to answer.
            }
            catch (Exception e)
            {
                Report("error en el canal de FABX: " + e.GetType().Name + ": " + e.Message);
            }
            finally
            {
                Close(pipe);
            }
        }

        /// <summary>The answer to the connection; null when there is nothing to say (the client sent nothing).</summary>
        private PipeResponse? Answer(NamedPipeServerStream pipe)
        {
            byte[] data;
            try { data = PipeFraming.Read(pipe, ReadDeadline); }
            catch (InvalidDataException) { return PipeResponse.Fail("mensaje no válido"); }
            catch (EndOfStreamException) { return null; }
            // A TimeoutException (or an I/O error) is handled by the caller: it only closes.

            var request = Messages.ParseRequest(data);
            if (request == null || !Valid(request)) return PipeResponse.Fail("mensaje no válido");

            PeerInfo? peer;
            try { peer = PipePeers.ClientOf(pipe); }
            catch (Exception e) when (e is Win32Exception || e is ArgumentException) { peer = null; }
            if (peer == null) return PipeResponse.Fail("cliente no reconocido");

            var level = _level(peer);
            if (level == PeerLevel.Refused) return PipeResponse.Fail("cliente no reconocido");
            if (!Authorization.Allows(level, request.Op)) return PipeResponse.Fail("necesita confirmación de Windows");

            try { return _handle(request, peer, level) ?? PipeResponse.Fail("error interno"); }
            catch (Exception e)
            {
                Report("error al atender «" + request.Op + "»: " + e.GetType().Name + ": " + e.Message);
                return PipeResponse.Fail("error interno");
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
            PipeFraming.Write(pipe, bytes, WriteDeadline);
            // Let the client read it before the pipe closes.
            var drain = Task.Run(() => { try { pipe.WaitForPipeDrain(); } catch (Exception) { } });
            drain.Wait(WriteDeadline);
        }

        private void Close(NamedPipeServerStream pipe)
        {
            if (_open.TryRemove(pipe, out _)) _slots.Release();
            try { if (pipe.IsConnected) pipe.Disconnect(); } catch (Exception) { }
            try { pipe.Dispose(); } catch (Exception) { }
        }

        private void Report(string message)
        {
            try { _report(message); } catch (Exception) { }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _stop.Set();
            _cancel.Cancel();
            // Wake the listening instance so its wait ends.
            try
            {
                using var knock = new NamedPipeClientStream(".", _name, PipeDirection.InOut, PipeOptions.None, System.Security.Principal.TokenImpersonationLevel.Identification);
                knock.Connect(300);
            }
            catch (Exception) { }
            if (!_acceptor.Join(3000))
                foreach (var p in _open.Keys) { try { p.Dispose(); } catch (Exception) { } }
            foreach (var p in _open.Keys) { try { p.Dispose(); } catch (Exception) { } }
        }
    }
}
