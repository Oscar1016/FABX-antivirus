using System;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using Fabx.Core.Config;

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
                    if (Parse(bytes) is { } state) return state;
                    LastLoadError = "El estado estaba vacío; se empieza con uno nuevo.";
                }
                // On damaged bytes the serializer also throws XmlException, IndexOutOfRangeException and others.
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    LastLoadError = $"El estado estaba dañado ({e.Message}); se guardó una copia y se empieza con uno nuevo.";
                }
                KeepCorruptCopy();
                return Fresh();
            }
        }

        /// <summary>The state in these bytes; null when they hold none; throws when they are damaged.</summary>
        private static FabxState? Parse(byte[] bytes)
        {
            if (!JsonShape.IsClosed(bytes)) throw new SerializationException("el archivo está cortado");
            using var stream = new MemoryStream(bytes);
            return Serializer.ReadObject(stream) is FabxState state ? Normalize(state) : null;
        }

        // Valid JSON can still hold null items and null or missing texts; everything downstream assumes there are none.
        private static FabxState Normalize(FabxState state)
        {
            if (state.InstalledUtc == default) state.InstalledUtc = DateTime.UtcNow;
            state.Approvals.RemoveAll(a => a is null);
            state.Pending.RemoveAll(p => p is null);
            state.Inventory.RemoveAll(i => i is null || string.IsNullOrEmpty(i.Path));
            state.QuarantinedNetwork.RemoveAll(string.IsNullOrEmpty);
            state.QuarantinedFiles.RemoveAll(f => f is null);
            state.NetworkNotices.RemoveAll(n => n is null);
            state.PendingUnblocks.RemoveAll(u => u is null);
            foreach (var p in state.Pending)
            {
                p.ImagePath ??= "";
                p.Reason ??= "";
                p.Group ??= "";
                p.Sha256 ??= "";
                p.SignatureState ??= "";
                p.ParentImagePath ??= "";
                p.ParentSha256 ??= "";
                p.ParentSignatureState ??= "";
            }
            foreach (var i in state.Inventory) i.Sha256 ??= "";
            foreach (var f in state.QuarantinedFiles)
            {
                f.OriginalPath ??= "";
                f.Sha256 ??= "";
                f.StoredAs ??= "";
            }
            foreach (var n in state.NetworkNotices)
            {
                n.Id ??= "";
                n.ImagePath ??= "";
                n.Sha256 ??= "";
                n.SignatureState ??= "";
                n.Reason ??= "";
                n.Paths.RemoveAll(path => path is null);
            }
            foreach (var u in state.PendingUnblocks)
            {
                u.ApprovalId ??= "";
                u.Path ??= "";
            }
            return state;
        }

        /// <summary>
        /// Reads the state without changing anything on disk (for the installer's commands: a damaged file is never moved aside, and
        /// nothing is ever started anew). No state.json gives a fresh state; a file that cannot be read or parsed gives false and a
        /// Spanish reason. Never throws.
        /// </summary>
        public bool TryReadOnly(out FabxState? state, out string? error)
        {
            lock (_lock)
            {
                state = null;
                error = null;
                if (!File.Exists(StatePath)) { state = Fresh(); return true; }
                byte[]? bytes = null;
                Exception? failure = null;
                for (var attempt = 0; attempt < 3 && bytes is null; attempt++)
                {
                    try { bytes = File.ReadAllBytes(StatePath); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        failure = e;
                        System.Threading.Thread.Sleep(100);
                    }
                }
                if (bytes is null) { error = $"No se pudo leer el estado ({failure?.Message})"; return false; }
                try
                {
                    state = Parse(bytes);
                    if (state is not null) return true;
                    error = "El estado está vacío";
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    error = $"El estado está dañado ({e.Message})";
                }
                return false;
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
