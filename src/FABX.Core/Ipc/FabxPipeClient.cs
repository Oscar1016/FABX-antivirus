using System;
using System.Globalization;
using Fabx.Core.Localization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.ExceptionServices;
using System.Security.Principal;
using System.Text;

namespace Fabx.Core.Ipc
{
    /// <summary>The server on the pipe is not the program it should be (another program took the name).</summary>
    public sealed class UntrustedServerException : Exception
    {
        public UntrustedServerException(string message) : base(message) { }
    }

    /// <summary>
    /// The request was written completely but the answer never came (timeout, the server closed, a bad answer): the server may have
    /// acted on it. Failures before the write completes are never this.
    /// </summary>
    public sealed class AnswerLostException : IOException
    {
        public AnswerLostException(string message, Exception inner) : base(message, inner) { }
    }

    /// <summary>The tray's and the helper's side: one request, one response, and a check of who the server is first.</summary>
    public sealed class FabxPipeClient
    {
        /// <summary>The server waits up to 25 s on a <c>status</c> with a version; the client waits longer.</summary>
        public static readonly TimeSpan LongPollTimeout = TimeSpan.FromSeconds(35);
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

        private readonly string _pipeName;
        private readonly string _expectedServerImage;
        private readonly string? _extraTrustedOwner;

        public FabxPipeClient(string pipeName, string expectedServerImage) : this(pipeName, expectedServerImage, null) { }

        /// <summary>For tests: one more owner SID accepted for the pipe (a test server is owned by the test user, not by SYSTEM or Administrators).</summary>
        internal FabxPipeClient(string pipeName, string expectedServerImage, string? extraTrustedOwner)
        {
            _pipeName = pipeName;
            _expectedServerImage = expectedServerImage;
            _extraTrustedOwner = extraTrustedOwner;
        }

        /// <summary>For tests: runs after the checks of the server and before the request is written (a slow client, a server that closes first).</summary>
        internal Action<NamedPipeClientStream>? BeforeWrite { get; set; }

        /// <summary>The usual wait for this request: 35 s for a long poll, 10 s for the rest.</summary>
        public PipeResponse Send(PipeRequest request) =>
            Send(request, request.Op == Ops.Status && request.AfterVersion >= 0 ? LongPollTimeout : DefaultTimeout);

        /// <exception cref="UntrustedServerException">The program serving the pipe is not the expected one; nothing was sent.</exception>
        /// <exception cref="TimeoutException">No server accepted the connection in time, or the request could not be written in time: the answer is not waited for.</exception>
        /// <exception cref="IOException">The connection failed before the request was written completely: nothing was done.</exception>
        /// <exception cref="AnswerLostException">The request was written completely but the answer never came (timeout, the server closed, a bad answer): the server may have acted. It is an <see cref="IOException"/> too.</exception>
        public PipeResponse Send(PipeRequest request, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            using var pipe = new NamedPipeClientStream(".", _pipeName, PipeAccessRights.ReadData | PipeAccessRights.WriteData | PipeAccessRights.ReadPermissions,
                PipeOptions.Asynchronous, TokenImpersonationLevel.Identification, HandleInheritability.None);
            pipe.Connect((int)Math.Max(1, Math.Min(timeout.TotalMilliseconds, int.MaxValue)));

            var image = PipePeers.ServerImageOf(pipe);
            if (image == null || !string.Equals(image, _expectedServerImage, StringComparison.OrdinalIgnoreCase))
                throw new UntrustedServerException(Local(Reasons.ServedByOther.With((object?)image ?? Reasons.UnknownName.With())));

            // The server's owner: the service (SYSTEM) or an elevated console run (Administrators) creates the pipe, nobody else.
            var owner = PipePeers.ServerOwnerOf(pipe);
            if (owner == null || !(owner == "S-1-5-18" || owner == "S-1-5-32-544" || (_extraTrustedOwner != null && owner == _extraTrustedOwner)))
                throw new UntrustedServerException(Local(Reasons.ChannelOfOtherUser.With((object?)owner ?? Reasons.UnknownName.With())));

            BeforeWrite?.Invoke(pipe);
            // The server may answer and close before reading anything (a client it refuses, or one over its connection limit): then the
            // write fails, but the answer is already in the pipe. It is read anyway; the write's error counts only if there is none.
            IOException? writeError = null;
            try { PipeFraming.Write(pipe, Messages.Serialize(request), Left(deadline)); }
            catch (IOException e) { writeError = e; }
            byte[] bytes;
            try { bytes = PipeFraming.Read(pipe, Left(deadline)); }
            catch (Exception) when (writeError != null)
            {
                ExceptionDispatchInfo.Capture(writeError).Throw();
                throw;
            }
            catch (Exception e) when (e is TimeoutException || e is IOException || e is ObjectDisposedException || e is InvalidOperationException || e is InvalidDataException)
            {
                throw new AnswerLostException(e.Message, e);   // the write finished: the server had the request
            }
            return Messages.ParseResponse(bytes) ?? throw new AnswerLostException(Local(Reasons.BadAnswer.With()), new IOException(Local(Reasons.BadAnswer.With())));
        }

        // These are read by the tray and the helper on their own side: in the user's language from the start.
        private static string Local(ReasonText reason) => reason.In(CultureInfo.CurrentUICulture);

        private static TimeSpan Left(DateTime deadline)
        {
            var left = deadline - DateTime.UtcNow;
            return left > TimeSpan.Zero ? left : TimeSpan.FromMilliseconds(1);
        }
    }
}
