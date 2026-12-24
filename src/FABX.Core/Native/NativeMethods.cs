using System;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Fabx.Core.Native
{
    /// <summary>All Win32 / NT declarations FABX uses, in one place.</summary>
    internal static class NativeMethods
    {
        // ---- Processes -------------------------------------------------------------------

        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        public const uint PROCESS_SUSPEND_RESUME = 0x0800;
        public const uint STILL_ACTIVE = 259;

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern SafeProcessHandle OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

        public const int ProcessRedirectionTrustPolicy = 16;
        public const uint RedirectionTrustEnforce = 1;

        [StructLayout(LayoutKind.Sequential)]
        public struct PROCESS_MITIGATION_REDIRECTION_TRUST_POLICY
        {
            public uint Flags;   // bit 0: EnforceRedirectionTrust, bit 1: AuditRedirectionTrust
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool SetProcessMitigationPolicy(int policy, ref PROCESS_MITIGATION_REDIRECTION_TRUST_POLICY buffer, int length);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder exeName, ref int size);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetProcessTimes(SafeProcessHandle process, out long creation, out long exit, out long kernel, out long user);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool QueryProcessCycleTime(SafeProcessHandle process, out ulong cycles);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint exitCode);

        [StructLayout(LayoutKind.Sequential)]
        public struct PROCESS_BASIC_INFORMATION
        {
            public IntPtr ExitStatus;
            public IntPtr PebBaseAddress;
            public IntPtr AffinityMask;
            public IntPtr BasePriority;
            public IntPtr UniqueProcessId;
            public IntPtr InheritedFromUniqueProcessId;
        }

        [DllImport("ntdll.dll")]
        public static extern int NtQueryInformationProcess(SafeProcessHandle process, int processInformationClass,
            out PROCESS_BASIC_INFORMATION info, int length, out int returnLength);

        public const int ProcessCommandLineInformation = 60;
        public const int STATUS_INFO_LENGTH_MISMATCH = unchecked((int)0xC0000004);

        [DllImport("ntdll.dll")]
        public static extern int NtQueryInformationProcess(SafeProcessHandle process, int processInformationClass,
            IntPtr info, int length, out int returnLength);

        public const uint PROCESS_QUERY_INFORMATION = 0x0400;
        public const uint PROCESS_VM_READ = 0x0010;
        public const uint LIST_MODULES_ALL = 3;
        public const int ERROR_PARTIAL_COPY = 299;

        [DllImport("psapi.dll", SetLastError = true)]
        public static extern bool EnumProcessModulesEx(SafeProcessHandle process, [Out] IntPtr[] modules, int size, out int needed, uint filter);

        [DllImport("psapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern int GetModuleFileNameEx(SafeProcessHandle process, IntPtr module, StringBuilder fileName, int size);

        public const int TokenElevation = 20;

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool OpenProcessToken(SafeProcessHandle process, uint desiredAccess, out SafeAccessTokenHandle token);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass, out int information,
            int length, out int returnLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool IsProcessCritical(SafeProcessHandle process, out bool critical);

        [DllImport("ntdll.dll")]
        public static extern int NtSuspendProcess(SafeProcessHandle process);

        [DllImport("ntdll.dll")]
        public static extern int NtResumeProcess(SafeProcessHandle process);

        // A state change object keeps a process frozen while its handle is open: also the threads it gets later, and whoever resumes it.
        public const uint PROCESS_SET_INFORMATION = 0x0200;
        public const uint PROCESS_STATE_ALL_ACCESS = 0x001F0001;
        public const int ProcessStateChangeSuspend = 0;

        [DllImport("ntdll.dll")]
        public static extern int NtCreateProcessStateChange(out IntPtr change, uint desiredAccess, IntPtr objectAttributes, SafeProcessHandle process, ulong reserved);

        [DllImport("ntdll.dll")]
        public static extern int NtChangeProcessState(IntPtr change, SafeProcessHandle process, int stateChange, IntPtr extended, UIntPtr extendedLength, ulong reserved);

        public const uint THREAD_SUSPEND_RESUME = 0x0002;

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern uint SuspendThread(IntPtr thread);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

        public const uint PROCESS_TERMINATE = 0x0001;

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool TerminateProcess(SafeProcessHandle process, uint exitCode);

        /// <summary>Returns 0 (WAIT_OBJECT_0) when the process has ended.</summary>
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);

        // ---- Threads (suspend counts) ------------------------------------------------------

        public const uint TH32CS_SNAPTHREAD = 0x00000004;
        public const uint THREAD_QUERY_LIMITED_INFORMATION = 0x0800;
        public const int ThreadSuspendCount = 35;
        public static readonly IntPtr InvalidHandleValue = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential)]
        public struct THREADENTRY32
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ThreadID;
            public uint th32OwnerProcessID;
            public int tpBasePri;
            public int tpDeltaPri;
            public uint dwFlags;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool Thread32First(IntPtr snapshot, ref THREADENTRY32 entry);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool Thread32Next(IntPtr snapshot, ref THREADENTRY32 entry);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenThread(uint desiredAccess, bool inheritHandle, uint threadId);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr handle);

        [DllImport("ntdll.dll")]
        public static extern int NtQueryInformationThread(IntPtr thread, int informationClass, out uint value, int length, out int returnLength);

        // ---- Token privileges ------------------------------------------------------------

        public const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
        public const uint TOKEN_QUERY = 0x0008;
        public const uint SE_PRIVILEGE_ENABLED = 0x00000002;
        public const int ERROR_NOT_ALL_ASSIGNED = 1300;

        [StructLayout(LayoutKind.Sequential)]
        public struct LUID
        {
            public uint LowPart;
            public int HighPart;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct TOKEN_PRIVILEGES
        {
            public uint PrivilegeCount;
            public LUID Luid;
            public uint Attributes;
        }

        [DllImport("kernel32.dll")]
        public static extern IntPtr GetCurrentProcess();

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool OpenProcessToken(IntPtr process, uint desiredAccess, out SafeAccessTokenHandle token);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool LookupPrivilegeValue(string? systemName, string name, out LUID luid);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool AdjustTokenPrivileges(SafeAccessTokenHandle token, bool disableAll, ref TOKEN_PRIVILEGES newState,
            uint bufferLength, IntPtr previousState, IntPtr returnLength);

        // ---- Files and oplocks -----------------------------------------------------------

        public const uint GENERIC_READ = 0x80000000;
        public const uint FILE_SHARE_READ = 0x1;
        public const uint FILE_SHARE_ALL = 0x1 | 0x2 | 0x4; // read | write | delete
        public const uint OPEN_EXISTING = 3;
        public const uint FILE_FLAG_OVERLAPPED = 0x40000000;
        public const uint FILE_FLAG_OPEN_REQUIRING_OPLOCK = 0x00040000;
        public const int ERROR_FILE_NOT_FOUND = 2;
        public const int ERROR_PATH_NOT_FOUND = 3;
        public const int ERROR_ACCESS_DENIED = 5;
        public const int ERROR_SHARING_VIOLATION = 32;
        public const int ERROR_NOT_SUPPORTED = 50;
        public const int ERROR_INVALID_PARAMETER = 87;
        public const int ERROR_OPERATION_ABORTED = 995;
        public const uint FSCTL_REQUEST_OPLOCK = 0x00090240;
        public const int ERROR_IO_PENDING = 997;
        public const ushort REQUEST_OPLOCK_CURRENT_VERSION = 1;
        public const uint OPLOCK_LEVEL_CACHE_READ = 0x1;
        public const uint OPLOCK_LEVEL_CACHE_HANDLE = 0x2;
        public const uint OPLOCK_LEVEL_CACHE_WRITE = 0x4;
        public const uint REQUEST_OPLOCK_INPUT_FLAG_REQUEST = 0x1;

        [StructLayout(LayoutKind.Sequential)]
        public struct REQUEST_OPLOCK_INPUT_BUFFER
        {
            public ushort StructureVersion;
            public ushort StructureLength;
            public uint RequestedOplockLevel;
            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct REQUEST_OPLOCK_OUTPUT_BUFFER
        {
            public ushort StructureVersion;
            public ushort StructureLength;
            public uint OriginalOplockLevel;
            public uint NewOplockLevel;
            public uint Flags;
            public uint AccessMode;
            public ushort ShareMode;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes,
            uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

        // ---- Creating decoys without following links -----------------------------------

        public const uint GENERIC_WRITE = 0x40000000;
        public const uint DELETE = 0x00010000;
        public const uint FILE_READ_ATTRIBUTES = 0x0080;
        public const uint FILE_ATTRIBUTE_HIDDEN = 0x2;
        public const uint FILE_ATTRIBUTE_DIRECTORY = 0x10;
        public const uint FILE_ATTRIBUTE_NORMAL = 0x80;
        public const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x400;
        public const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
        public const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
        public const int FileDispositionInfo = 4;

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        public struct BY_HANDLE_FILE_INFORMATION
        {
            public uint FileAttributes;
            public long CreationTime, LastAccessTime, LastWriteTime;
            public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetFileInformationByHandle(SafeFileHandle file, out BY_HANDLE_FILE_INFORMATION information);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint size, uint flags);

        /// <summary>FileDispositionInfo: <paramref name="deleteFile"/> is a BOOLEAN (one byte).</summary>
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, ref byte deleteFile, int size);

        /// <summary>FileDispositionInfoEx (information class 21): <paramref name="flags"/> are FILE_DISPOSITION_FLAG_* values.</summary>
        public const int FileDispositionInfoEx = 21;
        public const uint FILE_DISPOSITION_FLAG_DELETE = 0x1;
        public const uint FILE_DISPOSITION_FLAG_POSIX_SEMANTICS = 0x2;
        public const uint FILE_DISPOSITION_FLAG_IGNORE_READONLY_ATTRIBUTE = 0x10;

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, ref uint flags, int size);

        // ---- Hiding a decoy from Explorer (hidden + system) --------------------------------

        public const uint FILE_WRITE_ATTRIBUTES = 0x0100;
        public const uint FILE_ATTRIBUTE_SYSTEM = 0x4;
        public const int FileBasicInfo = 0;

        /// <summary>FILE_BASIC_INFO: a time of 0 leaves that time as it is.</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct FILE_BASIC_INFO
        {
            public long CreationTime, LastAccessTime, LastWriteTime, ChangeTime;
            public uint FileAttributes;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, ref FILE_BASIC_INFO info, int size);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool WriteFile(SafeFileHandle file, byte[] buffer, int bytesToWrite, out int bytesWritten, IntPtr overlapped);

        // NtCreateFile relative to an open folder: the new item is created inside that very folder,
        // whatever happens to its path meanwhile (no junction swapped in between can redirect it).
        public const uint SYNCHRONIZE = 0x00100000;
        public const uint FILE_LIST_DIRECTORY = 0x0001;
        public const uint FILE_ADD_FILE = 0x0002;
        public const uint FILE_ADD_SUBDIRECTORY = 0x0004;
        public const uint NT_FILE_OPEN = 1;
        public const uint NT_FILE_CREATE = 2;
        public const uint FILE_DIRECTORY_FILE = 0x00000001;
        public const uint FILE_SYNCHRONOUS_IO_NONALERT = 0x00000020;
        public const uint FILE_NON_DIRECTORY_FILE = 0x00000040;
        public const uint NT_FILE_OPEN_REPARSE_POINT = 0x00200000;
        public const uint OBJ_CASE_INSENSITIVE = 0x00000040;
        public const int STATUS_ACCESS_DENIED = unchecked((int)0xC0000022);
        public const int STATUS_OBJECT_NAME_COLLISION = unchecked((int)0xC0000035);

        [StructLayout(LayoutKind.Sequential)]
        public struct UNICODE_STRING
        {
            public ushort Length;
            public ushort MaximumLength;
            public IntPtr Buffer;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct OBJECT_ATTRIBUTES
        {
            public int Length;
            public IntPtr RootDirectory;
            public IntPtr ObjectName;
            public uint Attributes;
            public IntPtr SecurityDescriptor;
            public IntPtr SecurityQualityOfService;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct IO_STATUS_BLOCK
        {
            public IntPtr Status;
            public IntPtr Information;
        }

        [DllImport("ntdll.dll")]
        public static extern int NtCreateFile(out SafeFileHandle fileHandle, uint desiredAccess, ref OBJECT_ATTRIBUTES objectAttributes,
            out IO_STATUS_BLOCK ioStatusBlock, IntPtr allocationSize, uint fileAttributes, uint shareAccess, uint createDisposition,
            uint createOptions, IntPtr eaBuffer, uint eaLength);

        [DllImport("ntdll.dll")]
        public static extern int RtlNtStatusToDosError(int status);

        // ---- Command lines -----------------------------------------------------------------

        /// <summary>Splits a command line the way Windows programs (and the browsers) do. Free the result with <see cref="LocalFree"/>.</summary>
        [DllImport("shell32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr CommandLineToArgvW(string commandLine, out int count);

        [DllImport("kernel32.dll")]
        public static extern IntPtr LocalFree(IntPtr memory);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern unsafe bool DeviceIoControl(SafeFileHandle device, uint ioControlCode, void* inBuffer, int inBufferSize,
            void* outBuffer, int outBufferSize, IntPtr bytesReturned, System.Threading.NativeOverlapped* overlapped);

        // ---- TCP connections -------------------------------------------------------------

        [StructLayout(LayoutKind.Sequential)]
        public struct MIB_TCPROW_OWNER_PID
        {
            public uint State;
            public uint LocalAddr;
            public uint LocalPort;
            public uint RemoteAddr;
            public uint RemotePort;
            public uint OwningPid;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MIB_TCPROW
        {
            public uint State;
            public uint LocalAddr;
            public uint LocalPort;
            public uint RemoteAddr;
            public uint RemotePort;
        }

        [DllImport("iphlpapi.dll")]
        public static extern int GetExtendedTcpTable(IntPtr tcpTable, ref int size, bool order, int ipVersion, int tableClass, uint reserved);

        [DllImport("iphlpapi.dll")]
        public static extern int SetTcpEntry(ref MIB_TCPROW row);

        // ---- Audit policy ----------------------------------------------------------------

        public const uint POLICY_AUDIT_EVENT_SUCCESS = 0x1;
        public const uint POLICY_AUDIT_EVENT_FAILURE = 0x2;
        public const uint POLICY_AUDIT_EVENT_NONE = 0x4;

        [StructLayout(LayoutKind.Sequential)]
        public struct AUDIT_POLICY_INFORMATION
        {
            public Guid AuditSubCategoryGuid;
            public uint AuditingInformation;
            public Guid AuditCategoryGuid;
        }

        // These return BOOLEAN (1 byte), not BOOL.
        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        public static extern bool AuditQuerySystemPolicy(Guid[] subCategoryGuids, uint policyCount, out IntPtr auditPolicy);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        public static extern bool AuditSetSystemPolicy(AUDIT_POLICY_INFORMATION[] auditPolicy, uint policyCount);

        [DllImport("advapi32.dll")]
        public static extern void AuditFree(IntPtr buffer);

        // ---- Authenticode (wintrust) -----------------------------------------------------

        public static readonly Guid WINTRUST_ACTION_GENERIC_VERIFY_V2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

        public const uint WTD_UI_NONE = 2;
        public const uint WTD_REVOKE_NONE = 0;
        public const uint WTD_CHOICE_FILE = 1;
        public const uint WTD_CHOICE_CATALOG = 2;
        public const uint WTD_STATEACTION_VERIFY = 1;
        public const uint WTD_STATEACTION_CLOSE = 2;
        public const uint WTD_CACHE_ONLY_URL_RETRIEVAL = 0x00001000;

        public const int TRUST_E_NOSIGNATURE = unchecked((int)0x800B0100);
        public const int TRUST_E_SUBJECT_FORM_UNKNOWN = unchecked((int)0x800B0003);
        public const int TRUST_E_PROVIDER_UNKNOWN = unchecked((int)0x800B0001);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct WINTRUST_FILE_INFO
        {
            public uint cbStruct;
            public string pcwszFilePath;
            public IntPtr hFile;
            public IntPtr pgKnownSubject;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct WINTRUST_CATALOG_INFO
        {
            public uint cbStruct;
            public uint dwCatalogVersion;
            public string pcwszCatalogFilePath;
            public string pcwszMemberTag;
            public string pcwszMemberFilePath;
            public IntPtr hMemberFile;
            public IntPtr pbCalculatedFileHash;
            public uint cbCalculatedFileHash;
            public IntPtr pcCatalogContext;
            public IntPtr hCatAdmin;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct WINTRUST_DATA
        {
            public uint cbStruct;
            public IntPtr pPolicyCallbackData;
            public IntPtr pSIPClientData;
            public uint dwUIChoice;
            public uint fdwRevocationChecks;
            public uint dwUnionChoice;
            public IntPtr pInfo; // WINTRUST_FILE_INFO* or WINTRUST_CATALOG_INFO*
            public uint dwStateAction;
            public IntPtr hWVTStateData;
            public IntPtr pwszURLReference;
            public uint dwProvFlags;
            public uint dwUIContext;
            public IntPtr pSignatureSettings;
        }

        [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
        public static extern int WinVerifyTrust(IntPtr hwnd, ref Guid actionId, ref WINTRUST_DATA data);

        [DllImport("wintrust.dll")]
        public static extern IntPtr WTHelperProvDataFromStateData(IntPtr stateData);

        [DllImport("wintrust.dll")]
        public static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr provData, uint signerIndex, bool counterSigner, uint counterSignerIndex);

        [DllImport("wintrust.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool CryptCATAdminAcquireContext2(out IntPtr catAdmin, IntPtr subsystem, string hashAlgorithm, IntPtr strongHashPolicy, uint flags);

        [DllImport("wintrust.dll", SetLastError = true)]
        public static extern bool CryptCATAdminReleaseContext(IntPtr catAdmin, uint flags);

        [DllImport("wintrust.dll", SetLastError = true)]
        public static extern bool CryptCATAdminCalcHashFromFileHandle2(IntPtr catAdmin, SafeFileHandle file, ref uint hashSize, byte[]? hash, uint flags);

        [DllImport("wintrust.dll", SetLastError = true)]
        public static extern IntPtr CryptCATAdminEnumCatalogFromHash(IntPtr catAdmin, byte[] hash, uint hashSize, uint flags, IntPtr previousCatInfo);

        [DllImport("wintrust.dll", SetLastError = true)]
        public static extern bool CryptCATAdminReleaseCatalogContext(IntPtr catAdmin, IntPtr catInfo, uint flags);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct CATALOG_INFO
        {
            public uint cbStruct;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string wszCatalogFile;
        }

        [DllImport("wintrust.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool CryptCATCatalogInfoFromContext(IntPtr catInfo, ref CATALOG_INFO info, uint flags);

        // ---- Paths --------------------------------------------------------------------------

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetLongPathName(string shortPath, StringBuilder longPath, uint length);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetShortPathName(string longPath, StringBuilder shortPath, uint length);

        /// <summary>The path with 8.3 names expanded; null when it does not exist or cannot be converted.</summary>
        public static string? LongPath(string path) => Convert(GetLongPathName, path);

        /// <summary>The 8.3 form of an existing path; null when it cannot be converted.</summary>
        public static string? ShortPath(string path) => Convert(GetShortPathName, path);

        private delegate uint PathConversion(string from, StringBuilder to, uint length);

        private static string? Convert(PathConversion conversion, string path)
        {
            var buffer = new StringBuilder(512);
            var length = conversion(path, buffer, (uint)buffer.Capacity);
            if (length == 0) return null;
            if (length > buffer.Capacity)
            {
                buffer = new StringBuilder((int)length + 1);
                length = conversion(path, buffer, (uint)buffer.Capacity);
                if (length == 0 || length > buffer.Capacity) return null;
            }
            return buffer.ToString();
        }

        // ---- Named pipe (the channel between the service and the tray) --------------------

        public const int ERROR_BROKEN_PIPE = 109;
        public const int ERROR_BAD_PIPE = 230;
        public const int ERROR_PIPE_BUSY = 231;
        public const int ERROR_NO_DATA = 232;
        public const int ERROR_PIPE_NOT_CONNECTED = 233;
        public const uint PIPE_ACCESS_DUPLEX = 0x00000003;
        public const uint FILE_FLAG_FIRST_PIPE_INSTANCE = 0x00080000;
        public const uint PIPE_TYPE_BYTE = 0x0;
        public const uint PIPE_READMODE_BYTE = 0x0;
        public const uint PIPE_WAIT = 0x0;
        public const uint PIPE_REJECT_REMOTE_CLIENTS = 0x8;

        [StructLayout(LayoutKind.Sequential)]
        public struct SECURITY_ATTRIBUTES
        {
            public int nLength;
            public IntPtr lpSecurityDescriptor;
            public int bInheritHandle;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr CreateNamedPipe(string name, uint openMode, uint pipeMode, uint maxInstances,
            uint outBufferSize, uint inBufferSize, uint defaultTimeOut, ref SECURITY_ATTRIBUTES securityAttributes);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string sddl, uint revision,
            out IntPtr securityDescriptor, out uint securityDescriptorSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetNamedPipeClientProcessId(SafeHandle pipe, out uint clientProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetNamedPipeServerProcessId(SafeHandle pipe, out uint serverProcessId);

        /// <summary>Bytes waiting to be read; fails (broken pipe) once the other end is closed and nothing is left to read.</summary>
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool PeekNamedPipe(SafeHandle pipe, IntPtr buffer, uint bufferSize, IntPtr bytesRead,
            out uint totalBytesAvailable, IntPtr bytesLeftThisMessage);

        [StructLayout(LayoutKind.Sequential)]
        public struct SID_AND_ATTRIBUTES
        {
            public IntPtr Sid;
            public uint Attributes;
        }

        public const uint FILE_ATTRIBUTE_TAG_INFO_CLASS = 9;
        public const uint IO_REPARSE_TAG_NAME_SURROGATE = 0x20000000;

        [StructLayout(LayoutKind.Sequential)]
        public struct FILE_ATTRIBUTE_TAG_INFO
        {
            public uint FileAttributes;
            public uint ReparseTag;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int informationClass, out FILE_ATTRIBUTE_TAG_INFO info, int size);

        public const int TokenGroups = 2;
        public const int TokenSessionId = 12;
        public const int SE_KERNEL_OBJECT = 6;
        public const uint OWNER_SECURITY_INFORMATION = 0x1;
        public const uint SE_GROUP_ENABLED = 0x4;
        public const uint SE_GROUP_USE_FOR_DENY_ONLY = 0x10;

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass, IntPtr information,
            int length, out int returnLength);

        /// <summary>Returns a Win32 error code (0 = success). Free <paramref name="securityDescriptor"/> with <see cref="LocalFree"/>; the owner points inside it.</summary>
        [DllImport("advapi32.dll")]
        public static extern uint GetSecurityInfo(SafeHandle handle, int objectType, uint securityInfo, out IntPtr owner,
            out IntPtr group, out IntPtr dacl, out IntPtr sacl, out IntPtr securityDescriptor);

        [DllImport("kernel32.dll")]
        public static extern IntPtr GetCurrentThread();

        /// <summary>Opens the token of the calling thread (the impersonated client inside RunAsClient); it never falls back to the process token.</summary>
        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool OpenThreadToken(IntPtr thread, uint desiredAccess, bool openAsSelf, out SafeAccessTokenHandle token);

        // ---- Certificates (crypt32) ------------------------------------------------------

        public const uint CERT_NAME_SIMPLE_DISPLAY_TYPE = 4;

        [DllImport("crypt32.dll", CharSet = CharSet.Unicode)]
        public static extern uint CertGetNameString(IntPtr certContext, uint type, uint flags, IntPtr typePara, StringBuilder? name, uint nameSize);
    }
}
