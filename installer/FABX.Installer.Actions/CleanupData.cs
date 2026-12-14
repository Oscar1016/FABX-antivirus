using System;
using System.Collections.Generic;
using System.Globalization;

namespace Fabx.Installer.Actions
{
    /// <summary>What the immediate action hands to the deferred one (through CustomActionData, which escapes the separators).</summary>
    internal sealed class CleanupData
    {
        public string InstallFolder { get; set; } = "";
        /// <summary>The raw public property <c>FABX_PENDING</c>.</summary>
        public string PendingProperty { get; set; } = "";
        public int UiLevel { get; set; }
        public UninstallTexts Texts { get; set; } = new();

        public IDictionary<string, string> ToDictionary()
        {
            var d = new Dictionary<string, string>
            {
                ["InstallFolder"] = InstallFolder,
                ["Pending"] = PendingProperty,
                ["UiLevel"] = UiLevel.ToString(CultureInfo.InvariantCulture),
            };
            foreach (var pair in Texts.ToDictionary()) d["T." + pair.Key] = pair.Value;
            return d;
        }

        public static CleanupData From(Func<string, string?> get)
        {
            int.TryParse(get("UiLevel"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var level);
            return new CleanupData
            {
                InstallFolder = get("InstallFolder") ?? "",
                PendingProperty = get("Pending") ?? "",
                UiLevel = level,
                Texts = UninstallTexts.From(k => get("T." + k)),
            };
        }
    }
}
