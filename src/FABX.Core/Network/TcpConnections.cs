using System;
using System.Runtime.InteropServices;
using static Fabx.Core.Native.NativeMethods;

namespace Fabx.Core.Network
{
    /// <summary>Cuts the TCP connections a process already has open (IPv4 only: Windows offers no IPv6 equivalent). Needs administrator rights.</summary>
    public static class TcpConnections
    {
        private const int AfInet = 2;
        private const int TcpTableOwnerPidAll = 5;
        private const uint StateListen = 2;
        private const uint StateDeleteTcb = 12;
        private const int ErrorInsufficientBuffer = 122;

        /// <summary>Returns how many connections of <paramref name="pid"/> were cut. Never throws.</summary>
        public static int CutIPv4(int pid)
        {
            var size = 0;
            var buffer = IntPtr.Zero;
            try
            {
                // The table can grow between asking its size and reading it: retry a few times.
                var result = ErrorInsufficientBuffer;
                for (var attempt = 0; attempt < 5 && result == ErrorInsufficientBuffer; attempt++)
                {
                    if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
                    buffer = size > 0 ? Marshal.AllocHGlobal(size) : IntPtr.Zero;
                    result = GetExtendedTcpTable(buffer, ref size, false, AfInet, TcpTableOwnerPidAll, 0);
                }
                if (result != 0 || buffer == IntPtr.Zero) return 0;

                var count = Marshal.ReadInt32(buffer);
                var rowSize = Marshal.SizeOf<MIB_TCPROW_OWNER_PID>();
                var cut = 0;
                for (var i = 0; i < count; i++)
                {
                    var row = Marshal.PtrToStructure<MIB_TCPROW_OWNER_PID>(buffer + 4 + i * rowSize);
                    if (row.OwningPid != (uint)pid || row.State == StateListen) continue;
                    var entry = new MIB_TCPROW
                    {
                        State = StateDeleteTcb,
                        LocalAddr = row.LocalAddr,
                        LocalPort = row.LocalPort,
                        RemoteAddr = row.RemoteAddr,
                        RemotePort = row.RemotePort,
                    };
                    if (SetTcpEntry(ref entry) == 0) cut++;
                }
                return cut;
            }
            catch (Exception e) when (e is not OutOfMemoryException) { return 0; }
            finally
            {
                if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
            }
        }
    }
}
