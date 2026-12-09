using System;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;

namespace Fabx.Core.Ipc
{
    /// <summary>The server on the pipe is not the program it should be (another program took the name).</summary>
    public sealed class UntrustedServerException : Exception
    {
        public UntrustedServerException(string message) : base(message) { }
    }

    /// <summary>The tray's and the helper's side: one request, one response, and a check of who the server is first.</summary>
    public sealed class FabxPipeClient
    {
        /// <summary>The server waits up to 25 s on a <c>status</c> with a version; the client waits longer.</summary>
        public static readonly TimeSpan LongPollTimeout = TimeSpan.FromSeconds(35);
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

        private readonly string _pipeName;
        private readonly string _expectedServerImage;

        public FabxPipeClient(string pipeName, string expectedServerImage)
        {
            _pipeName = pipeName;
            _expectedServerImage = expectedServerImage;
        }

        /// <summary>The usual wait for this request: 35 s for a long poll, 10 s for the rest.</summary>
        public PipeResponse Send(PipeRequest request) =>
            Send(request, request.Op == Ops.Status && request.AfterVersion >= 0 ? LongPollTimeout : DefaultTimeout);

        /// <exception cref="UntrustedServerException">The program serving the pipe is not the expected one; nothing was sent.</exception>
        /// <exception cref="TimeoutException">No server, or no answer in time.</exception>
        /// <exception cref="IOException">The connection failed.</exception>
        public PipeResponse Send(PipeRequest request, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            using var pipe = new NamedPipeClientStream(".", _pipeName, PipeAccessRights.ReadData | PipeAccessRights.WriteData,
                PipeOptions.Asynchronous, TokenImpersonationLevel.Identification, HandleInheritability.None);
            pipe.Connect((int)Math.Max(1, Math.Min(timeout.TotalMilliseconds, int.MaxValue)));

            var image = PipePeers.ServerImageOf(pipe);
            if (image == null || !string.Equals(image, _expectedServerImage, StringComparison.OrdinalIgnoreCase))
                throw new UntrustedServerException("el canal de FABX lo sirve otro programa: " + (image ?? "desconocido"));

            var left = deadline - DateTime.UtcNow;
            PipeFraming.Write(pipe, Messages.Serialize(request), left > TimeSpan.Zero ? left : TimeSpan.FromMilliseconds(1));
            left = deadline - DateTime.UtcNow;
            var bytes = PipeFraming.Read(pipe, left > TimeSpan.Zero ? left : TimeSpan.FromMilliseconds(1));
            return Messages.ParseResponse(bytes) ?? throw new IOException("respuesta no válida");
        }
    }
}
