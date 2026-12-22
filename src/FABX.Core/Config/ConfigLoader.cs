using System;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using Fabx.Core.Decoys;

namespace Fabx.Core.Config
{
    /// <param name="Error">Why the file could not be used (Spanish, for the history); null when it loaded.</param>
    public sealed record ConfigLoadResult(FabxConfig Config, string? Error);

    public static class ConfigLoader
    {
        /// <summary>Never throws: a missing or broken file gives <see cref="FabxConfig.SafeDefault"/> and an error.</summary>
        public static ConfigLoadResult Load(string path)
        {
            FabxConfig? config;
            try
            {
                if (!File.Exists(path)) return new ConfigLoadResult(FabxConfig.SafeDefault(), $"No existe el archivo de configuración: {path}");
                var bytes = File.ReadAllBytes(path);
                // Notepad and many editors save UTF-8 with a BOM, which the JSON reader rejects.
                var start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
                if (!JsonShape.IsClosed(bytes)) return new ConfigLoadResult(FabxConfig.SafeDefault(), $"Configuración no válida (el archivo está cortado): {path}");
                using var stream = new MemoryStream(bytes, start, bytes.Length - start);
                config = (FabxConfig?)new DataContractJsonSerializer(typeof(FabxConfig)).ReadObject(stream);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                return new ConfigLoadResult(FabxConfig.SafeDefault(), $"Configuración no válida ({e.GetType().Name}: {e.Message}): {path}");
            }
            if (config is null) return new ConfigLoadResult(FabxConfig.SafeDefault(), $"Configuración vacía: {path}");
            return new ConfigLoadResult(Normalize(config), null);
        }

        private static FabxConfig Normalize(FabxConfig c)
        {
            c.Decoys.RemoveAll(d => d is null || string.IsNullOrWhiteSpace(d.Path));
            foreach (var d in c.Decoys)
            {
                d.Label ??= "";
                d.Root ??= "";
                d.Text ??= "";
                d.Texts.RemoveAll(string.IsNullOrEmpty);
                d.RealAppMarkers.RemoveAll(string.IsNullOrWhiteSpace);
                d.Owners.RemoveAll(o => o is null || string.IsNullOrWhiteSpace(o.ExeName) || string.IsNullOrWhiteSpace(o.Signer));
                if (d.Content is not (DecoyContent.Sqlite or DecoyContent.Text or DecoyContent.Binary)) d.Content = DecoySpec.DefaultContent;
                if (d.Size < DecoyContent.MinSize || d.Size > DecoyContent.MaxSize) d.Size = DecoySpec.DefaultSize;
            }
            c.GuardedFiles.RemoveAll(g => g is null || string.IsNullOrWhiteSpace(g.Path));
            foreach (var g in c.GuardedFiles)
            {
                g.Label ??= "";
                g.Owners.RemoveAll(o => o is null || string.IsNullOrWhiteSpace(o.ExeName) || string.IsNullOrWhiteSpace(o.Signer));
            }
            c.NeverFreeze.RemoveAll(m => m is null || string.IsNullOrWhiteSpace(m.ExeName));
            c.LogOnly.RemoveAll(m => m is null || string.IsNullOrWhiteSpace(m.ExeName));
            c.ScriptHosts.RemoveAll(string.IsNullOrWhiteSpace);
            foreach (var m in c.NeverFreeze.Concat(c.LogOnly)) m.Signer ??= "";

            // The safety lists only grow: a file that lists a few entries must not drop the defaults.
            foreach (var m in FabxConfig.DefaultNeverFreeze())
                if (!c.NeverFreeze.Any(x => string.Equals(x.ExeName, m.ExeName, StringComparison.OrdinalIgnoreCase) && string.Equals(x.Signer, m.Signer, StringComparison.OrdinalIgnoreCase)))
                    c.NeverFreeze.Add(m);
            foreach (var host in FabxConfig.DefaultScriptHosts())
                if (!c.ScriptHosts.Contains(host, StringComparer.OrdinalIgnoreCase)) c.ScriptHosts.Add(host);
            if (c.LearningDays < 0) c.LearningDays = FabxConfig.DefaultLearningDays;
            if (c.HoldTimeoutMs < 100 || c.HoldTimeoutMs > 30000) c.HoldTimeoutMs = FabxConfig.DefaultHoldTimeoutMs;
            if (c.SelfCheckMinutes < 1 || c.SelfCheckMinutes > 60) c.SelfCheckMinutes = FabxConfig.DefaultSelfCheckMinutes;
            c.Browsers.RemoveAll(string.IsNullOrWhiteSpace);
            c.BrowserDebugFlags.RemoveAll(string.IsNullOrWhiteSpace);
            if (c.Browsers.Count == 0) c.Browsers.AddRange(FabxConfig.DefaultBrowsers());
            if (c.BrowserDebugFlags.Count == 0) c.BrowserDebugFlags.AddRange(FabxConfig.DefaultBrowserDebugFlags());
            return c;
        }
    }
}
