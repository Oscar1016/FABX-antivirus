using System;
using System.IO;
using System.Threading.Tasks;

namespace Fabx.Core.Ipc
{
    /// <summary>A message is 4 bytes of length (little-endian) and then that many bytes of UTF-8 JSON, at most 1 MiB.</summary>
    public static class PipeFraming
    {
        public const int MaxMessageBytes = 1024 * 1024;

        public static void Write(Stream stream, byte[] payload, TimeSpan? timeout = null)
        {
            if (payload.Length == 0 || payload.Length > MaxMessageBytes) throw new InvalidDataException("message size");
            var buffer = new byte[4 + payload.Length];
            BitConverter.GetBytes(payload.Length).CopyTo(buffer, 0);   // x64 Windows: little-endian
            Buffer.BlockCopy(payload, 0, buffer, 4, payload.Length);
            var task = stream.WriteAsync(buffer, 0, buffer.Length);
            Wait(task, timeout ?? TimeSpan.FromSeconds(10));
            stream.Flush();
        }

        /// <summary>
        /// Reads one message. <see cref="InvalidDataException"/>: the length is not valid (the body is not read);
        /// <see cref="TimeoutException"/>: not all of it arrived in time (the caller closes the stream);
        /// <see cref="EndOfStreamException"/>: the other side left.
        /// </summary>
        public static byte[] Read(Stream stream, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            var header = new byte[4];
            ReadExactly(stream, header, deadline);
            var length = BitConverter.ToInt32(header, 0);
            if (length <= 0 || length > MaxMessageBytes) throw new InvalidDataException("message size");
            var body = new byte[length];
            ReadExactly(stream, body, deadline);
            return body;
        }

        private static void ReadExactly(Stream stream, byte[] buffer, DateTime deadline)
        {
            var done = 0;
            while (done < buffer.Length)
            {
                var task = stream.ReadAsync(buffer, done, buffer.Length - done);
                var left = deadline - DateTime.UtcNow;
                Wait(task, left);
                var n = task.Result;
                if (n <= 0) throw new EndOfStreamException();
                done += n;
            }
        }

        private static void Wait(Task task, TimeSpan time)
        {
            if (time < TimeSpan.Zero) time = TimeSpan.Zero;
            try
            {
                if (!task.Wait(time)) throw new TimeoutException();
            }
            catch (AggregateException e) when (e.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
            }
        }
    }
}
