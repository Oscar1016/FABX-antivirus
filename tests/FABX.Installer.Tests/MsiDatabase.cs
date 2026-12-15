using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace Fabx.Installer.Tests
{
    /// <summary>
    /// Reads an .msi through msi.dll, read-only (MSIDBOPEN_READONLY): the database and its summary information. Nothing is
    /// installed, opened as a package or evaluated; the file is never changed.
    /// </summary>
    internal sealed class MsiDatabase : IDisposable
    {
        private const uint ErrorSuccess = 0;
        private const uint ErrorNoMoreItems = 259;
        private const uint ErrorMoreData = 234;

        [DllImport("msi.dll", CharSet = CharSet.Unicode)] private static extern uint MsiOpenDatabaseW(string path, IntPtr persist, out IntPtr database);
        [DllImport("msi.dll", CharSet = CharSet.Unicode)] private static extern uint MsiDatabaseOpenViewW(IntPtr database, string query, out IntPtr view);
        [DllImport("msi.dll")] private static extern uint MsiViewExecute(IntPtr view, IntPtr record);
        [DllImport("msi.dll")] private static extern uint MsiViewFetch(IntPtr view, out IntPtr record);
        [DllImport("msi.dll")] private static extern uint MsiViewClose(IntPtr view);
        [DllImport("msi.dll")] private static extern uint MsiRecordGetFieldCount(IntPtr record);
        [DllImport("msi.dll")] private static extern bool MsiRecordIsNull(IntPtr record, uint field);
        [DllImport("msi.dll", CharSet = CharSet.Unicode)] private static extern uint MsiRecordGetStringW(IntPtr record, uint field, StringBuilder? value, ref uint size);
        [DllImport("msi.dll")] private static extern int MsiRecordGetInteger(IntPtr record, uint field);
        [DllImport("msi.dll", CharSet = CharSet.Unicode)] private static extern uint MsiDatabaseIsTablePersistentW(IntPtr database, string table);
        [DllImport("msi.dll", CharSet = CharSet.Unicode)] private static extern uint MsiGetSummaryInformationW(IntPtr database, string? path, uint updateCount, out IntPtr summary);
        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        private static extern uint MsiSummaryInfoGetPropertyW(IntPtr summary, uint property, out uint dataType, out int intValue, IntPtr fileTime, StringBuilder? value, ref uint size);
        [DllImport("msi.dll")] private static extern uint MsiCloseHandle(IntPtr handle);

        private IntPtr _database;

        public MsiDatabase(string path)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("The .msi is not built: " + path + ". Run 'dotnet build -c <configuration>' (the test project builds it).", path);
            var code = MsiOpenDatabaseW(path, IntPtr.Zero, out _database);   // IntPtr.Zero = MSIDBOPEN_READONLY
            if (code != ErrorSuccess) throw new InvalidOperationException("MsiOpenDatabase failed (" + code + ") for " + path);
        }

        public void Dispose()
        {
            if (_database != IntPtr.Zero) { MsiCloseHandle(_database); _database = IntPtr.Zero; }
        }

        public bool HasTable(string table) => MsiDatabaseIsTablePersistentW(_database, table) == 1;   // MSICONDITION_TRUE

        /// <summary>All rows of a query as text (null fields are null). An absent table gives no rows.</summary>
        public List<string?[]> Query(string sql)
        {
            var rows = new List<string?[]>();
            var table = sql.Split(new[] { " FROM " }, StringSplitOptions.None).Last().Split(' ')[0].Trim('`');
            if (!table.StartsWith("_", StringComparison.Ordinal) && !HasTable(table)) return rows;
            var code = MsiDatabaseOpenViewW(_database, sql, out var view);
            if (code != ErrorSuccess) throw new InvalidOperationException("Bad query (" + code + "): " + sql);
            try
            {
                Check(MsiViewExecute(view, IntPtr.Zero), "MsiViewExecute");
                while (true)
                {
                    code = MsiViewFetch(view, out var record);
                    if (code == ErrorNoMoreItems) break;
                    Check(code, "MsiViewFetch");
                    try
                    {
                        var count = MsiRecordGetFieldCount(record);
                        var row = new string?[count];
                        for (uint i = 1; i <= count; i++) row[i - 1] = MsiRecordIsNull(record, i) ? null : Text(record, i);
                        rows.Add(row);
                    }
                    finally { MsiCloseHandle(record); }
                }
            }
            finally { MsiViewClose(view); MsiCloseHandle(view); }
            return rows;
        }

        private static string Text(IntPtr record, uint field)
        {
            uint size = 0;
            var code = MsiRecordGetStringW(record, field, null, ref size);
            if (code != ErrorSuccess && code != ErrorMoreData) throw new InvalidOperationException("MsiRecordGetString " + code);
            var builder = new StringBuilder((int)size + 1);
            size = (uint)builder.Capacity;
            Check(MsiRecordGetStringW(record, field, builder, ref size), "MsiRecordGetString");
            return builder.ToString();
        }

        private static void Check(uint code, string what)
        {
            if (code != ErrorSuccess) throw new InvalidOperationException(what + " failed (" + code + ")");
        }

        public Dictionary<string, string> Properties() =>
            Query("SELECT `Property`, `Value` FROM `Property`").ToDictionary(r => r[0]!, r => r[1] ?? "", StringComparer.Ordinal);

        // ---- summary information ----

        public const uint PidTitle = 2, PidSubject = 3, PidAuthor = 4, PidKeywords = 5, PidComments = 6, PidTemplate = 7, PidRevisionNumber = 9, PidWordCount = 15;

        public string SummaryText(uint property)
        {
            Check(MsiGetSummaryInformationW(_database, null, 0, out var summary), "MsiGetSummaryInformation");
            try
            {
                uint size = 0;
                var code = MsiSummaryInfoGetPropertyW(summary, property, out _, out _, IntPtr.Zero, new StringBuilder(0), ref size);
                if (code != ErrorSuccess && code != ErrorMoreData) throw new InvalidOperationException("MsiSummaryInfoGetProperty " + code);
                var builder = new StringBuilder((int)size + 1);
                size = (uint)builder.Capacity;
                Check(MsiSummaryInfoGetPropertyW(summary, property, out _, out _, IntPtr.Zero, builder, ref size), "MsiSummaryInfoGetProperty");
                return builder.ToString();
            }
            finally { MsiCloseHandle(summary); }
        }

        public int SummaryInt(uint property)
        {
            Check(MsiGetSummaryInformationW(_database, null, 0, out var summary), "MsiGetSummaryInformation");
            try
            {
                uint size = 0;
                Check(MsiSummaryInfoGetPropertyW(summary, property, out _, out var value, IntPtr.Zero, null, ref size), "MsiSummaryInfoGetProperty");
                return value;
            }
            finally { MsiCloseHandle(summary); }
        }
    }

    /// <summary>Where the build put things, as the test project was built.</summary>
    internal static class Built
    {
        private static string Meta(string key) =>
            typeof(Built).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == key).Value ?? "";

        public static string Version => Meta("ExpectedVersion");
        public static string Company => Meta("ExpectedCompany");
        public static string Configuration => Meta("BuildConfiguration");
        private static string RepoRoot => Path.GetFullPath(Meta("RepoRoot"));
        private static string FabxOut => Meta("FabxOut");

        public static string DistFolder
        {
            get
            {
                var dist = FabxOut.Length > 0 ? Path.Combine(FabxOut, "dist") : Path.Combine(RepoRoot, "installer", "bin", "dist");
                return Configuration == "Release" ? dist : Path.Combine(dist, Configuration);
            }
        }

        public static string Msi(string language) => Path.Combine(DistFolder, $"FABX-{Version}-x64-{language}.msi");

        /// <summary>FabxActions.CA.dll, the managed custom actions packaged for Windows Installer.</summary>
        public static string ActionsPackage()
        {
            var root = FabxOut.Length > 0 ? Path.Combine(FabxOut, "FABX.Installer.Actions", "bin", Configuration, "net481") : Path.Combine(RepoRoot, "installer", "FABX.Installer.Actions", "bin", Configuration, "net481");
            return new[] { root, Path.Combine(root, "win-x64") }.Select(d => Path.Combine(d, "FabxActions.CA.dll")).Where(File.Exists)
                .OrderByDescending(File.GetLastWriteTimeUtc).First();
        }

        /// <summary>The build output folder of one of the three programs (it holds the .exe; with the architecture switch of dotnet test it can be one folder deeper).</summary>
        public static string ProgramOutput(string project)
        {
            var root = FabxOut.Length > 0 ? Path.Combine(FabxOut, project, "bin", Configuration, "net481") : Path.Combine(RepoRoot, "src", project, "bin", Configuration, "net481");
            var candidates = new[] { root, Path.Combine(root, "win-x64") }
                .Where(d => File.Exists(Path.Combine(d, project + ".exe")))
                .OrderByDescending(d => File.GetLastWriteTimeUtc(Path.Combine(d, project + ".exe")))
                .ToList();
            if (candidates.Count == 0) throw new DirectoryNotFoundException("No build output of " + project + " under " + root);
            return candidates[0];
        }
    }
}
