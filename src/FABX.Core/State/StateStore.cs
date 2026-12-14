using System;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace Fabx.Core.State
{
    /// <summary>
    /// Keeps <see cref="FabxState"/> in &lt;directory&gt;\state.json. Saves are atomic (write a temporary
    /// file, then replace), so a power cut leaves either the old or the new state, never half of one.
    /// </summary>
    public sealed class StateStore
    {
        private const string FileName = "state.json";
        private readonly string _directory;
        private readonly object _lock = new object();
        private bool _unreadable;   // the file exists but could not be read: never overwrite it

        private static readonly DataContractJsonSerializer Serializer = new DataContractJsonSerializer(typeof(FabxState),
            new DataContractJsonSerializerSettings { DateTimeFormat = new DateTimeFormat("o") { DateTimeStyles = DateTimeStyles.RoundtripKind } });

        public StateStore(string directory) => _directory = directory;

        /// <summary>Why the last <see cref="Load"/> had to start from a fresh state (Spanish); null if it did not.</summary>
        public string? LastLoadError { get; private set; }

        private string StatePath => Path.Combine(_directory, FileName);

        /// <summary>
        /// Never throws. A missing file gives a fresh state; a damaged one is kept aside as
        /// state.corrupt-&lt;time&gt;.json and also gives a fresh state, with <see cref="LastLoadError"/> set.
        /// </summary>
        public FabxState Load()
        {
            lock (_lock)
            {
                LastLoadError = null;
                _unreadable = false;
                if (!File.Exists(StatePath)) return Fresh();
                byte[]? bytes = null;
                Exception? failure = null;
                // A backup tool or a scan can hold the file for a moment: try a few times before giving up.
                for (var attempt = 0; attempt < 3 && bytes is null; attempt++)
                {
                    try { bytes = File.ReadAllBytes(StatePath); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        failure = e;
                        System.Threading.Thread.Sleep(100);
                    }
                }
                if (bytes is null)
                {
                    // Keep the good file: work from a fresh state in memory, and refuse to save over it.
                    _unreadable = true;
                    LastLoadError = $"No se pudo leer el estado ({failure?.Message}); se trabaja con uno nuevo sin guardarlo encima.";
                    return Fresh();
                }

                try
                {
                    using var stream = new MemoryStream(bytes);
                    if (Serializer.ReadObject(stream) is FabxState state)
                    {
                        if (state.InstalledUtc == default) state.InstalledUtc = DateTime.UtcNow;
                        // Valid JSON can still hold null items; everything downstream assumes there are none.
                        state.Approvals.RemoveAll(a => a is null);
                        state.Pending.RemoveAll(p => p is null);
                        state.Inventory.RemoveAll(i => i is null || string.IsNullOrEmpty(i.Path));
                        state.QuarantinedNetwork.RemoveAll(string.IsNullOrEmpty);
                        state.QuarantinedFiles.RemoveAll(f => f is null);
                        state.NetworkNotices.RemoveAll(n => n is null);
                        state.PendingUnblocks.RemoveAll(u => u is null);
                        return state;
                    }
                    LastLoadError = "El estado estaba vacío; se empieza con uno nuevo.";
                }
                catch (Exception e) when (e is SerializationException or ArgumentException or InvalidCastException or FormatException or OverflowException)
                {
                    LastLoadError = $"El estado estaba dañado ({e.Message}); se guardó una copia y se empieza con uno nuevo.";
                }
                KeepCorruptCopy();
                return Fresh();
            }
        }

        /// <summary>
        /// Throws only if the disk fails, or (IOException) when the last load could not read an existing file:
        /// a state that was only locked for a moment is never replaced by an empty one.
        /// </summary>
        public void Save(FabxState state)
        {
            lock (_lock)
            {
                if (_unreadable) throw new IOException("El estado guardado no se pudo leer al arrancar; no se sobrescribe.");
                Directory.CreateDirectory(_directory);
                var tmp = StatePath + ".tmp";
                using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                {
                    Serializer.WriteObject(stream, state);
                    stream.Flush(flushToDisk: true);
                }
                if (File.Exists(StatePath)) File.Replace(tmp, StatePath, destinationBackupFileName: null);
                else File.Move(tmp, StatePath);
            }
        }

        private void KeepCorruptCopy()
        {
            try
            {
                var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
                var target = Path.Combine(_directory, $"state.corrupt-{stamp}.json");
                for (var i = 1; File.Exists(target); i++) target = Path.Combine(_directory, $"state.corrupt-{stamp}-{i}.json");
                File.Move(StatePath, target);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        private static FabxState Fresh() => new FabxState { InstalledUtc = DateTime.UtcNow };
    }
}
