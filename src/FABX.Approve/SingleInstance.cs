using System;
using System.Runtime.InteropServices;
using Fabx.Ui;

namespace Fabx.Approve
{
    /// <summary>
    /// One helper at a time. The mutex lives in a private namespace whose boundary is the Administrators group, so only an elevated
    /// process can create or open it: a program running without elevation can neither take the name first nor squat on it.
    /// Needs an elevated process (the helper always is); it cannot be unit tested without elevation.
    /// </summary>
    internal sealed class SingleInstance : IDisposable
    {
        private const string BoundaryName = "FABX.Approve.Boundary";
        private const string Alias = "FABXApprove";
        private const string MutexName = Alias + "\\Confirm";
        private const string AdministratorsSid = "S-1-5-32-544";
        private const int ErrorAlreadyExists = 183;

        private readonly Texts _t;

        private SingleInstance(Texts texts) { _t = texts; }

        private IntPtr _boundary;
        private IntPtr _sid;
        private IntPtr _namespace;
        private IntPtr _mutex;

        /// <summary>True when this process is the only helper; false when another one already holds the mutex.</summary>
        public bool Acquired { get; private set; }

        /// <exception cref="InvalidOperationException">The namespace or the mutex could not be made (fails closed: the caller does nothing).</exception>
        public static SingleInstance Acquire(Texts texts)
        {
            var instance = new SingleInstance(texts);
            try { instance.Open(); }
            catch { instance.Dispose(); throw; }
            return instance;
        }

        private void Open()
        {
            _boundary = CreateBoundaryDescriptorW(BoundaryName, 0);
            if (_boundary == IntPtr.Zero) throw Fail("CreateBoundaryDescriptor");
            if (!ConvertStringSidToSidW(AdministratorsSid, out _sid)) throw Fail("ConvertStringSidToSid");
            if (!AddSIDToBoundaryDescriptor(ref _boundary, _sid)) throw Fail("AddSIDToBoundaryDescriptor");

            _namespace = CreatePrivateNamespaceW(IntPtr.Zero, _boundary, Alias);
            if (_namespace == IntPtr.Zero)
            {
                if (Marshal.GetLastWin32Error() != ErrorAlreadyExists) throw Fail("CreatePrivateNamespace");
                _namespace = OpenPrivateNamespaceW(_boundary, Alias);
                if (_namespace == IntPtr.Zero) throw Fail("OpenPrivateNamespace");
            }

            _mutex = CreateMutexW(IntPtr.Zero, false, MutexName);
            if (_mutex == IntPtr.Zero) throw Fail("CreateMutex");
            var existed = Marshal.GetLastWin32Error() == ErrorAlreadyExists;
            Acquired = !existed;
            if (existed) { CloseHandle(_mutex); _mutex = IntPtr.Zero; }
        }

        private InvalidOperationException Fail(string api) => new(_t.ApiFailed(api, Marshal.GetLastWin32Error()));

        public void Dispose()
        {
            if (_mutex != IntPtr.Zero) { CloseHandle(_mutex); _mutex = IntPtr.Zero; }
            if (_namespace != IntPtr.Zero) { ClosePrivateNamespace(_namespace, 0); _namespace = IntPtr.Zero; }
            if (_boundary != IntPtr.Zero) { DeleteBoundaryDescriptor(_boundary); _boundary = IntPtr.Zero; }
            if (_sid != IntPtr.Zero) { LocalFree(_sid); _sid = IntPtr.Zero; }
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr CreateBoundaryDescriptorW(string name, uint flags);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AddSIDToBoundaryDescriptor(ref IntPtr boundaryDescriptor, IntPtr requiredSid);
        [DllImport("kernel32.dll")] private static extern void DeleteBoundaryDescriptor(IntPtr boundaryDescriptor);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr CreatePrivateNamespaceW(IntPtr attributes, IntPtr boundaryDescriptor, string aliasPrefix);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr OpenPrivateNamespaceW(IntPtr boundaryDescriptor, string aliasPrefix);
        [DllImport("kernel32.dll")] private static extern byte ClosePrivateNamespace(IntPtr handle, uint flags);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr CreateMutexW(IntPtr attributes, bool initialOwner, string name);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool ConvertStringSidToSidW(string stringSid, out IntPtr sid);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
    }
}
