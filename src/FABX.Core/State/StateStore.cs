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
                byte[] bytes;
                try
                {
                    if (!File.Exists(StatePath)) return Fresh();
                    bytes = File.ReadAllBytes(StatePath);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    LastLoadError = $"No se pudo leer el estado ({e.Message}); se empieza con uno nuevo.";
                    return Fresh();
                }

                try
                {
                    using var stream = new MemoryStream(bytes);
                    if (Serializer.ReadObject(stream) is FabxState state)
                    {
                        if (state.InstalledUtc == default) state.InstalledUtc = DateTime.UtcNow;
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

        /// <summary>Throws only if the disk fails (the caller logs it; the state in memory stays valid).</summary>
        public void Save(FabxState state)
        {
            lock (_lock)
            {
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
