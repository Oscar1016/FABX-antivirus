using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Fabx.Core.Config;

namespace Fabx.Core.Engine
{
    /// <summary>
    /// The guarded files of the configuration, resolved for the user profiles. A pattern whose '*' is only
    /// in the file name (Discord's leveldb\*.ldb) is kept as folder + name pattern and matched when an
    /// event arrives, because those files are renamed all the time; any other pattern is expanded once.
    /// </summary>
    internal sealed class GuardedFiles
    {
        private readonly Dictionary<string, GuardedFileSpec> _exact = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<(string Folder, Regex Name, GuardedFileSpec Spec)> _patterns = new();
        private readonly Dictionary<string, List<GuardedFileSpec>> _byOwner = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Files watched by exact path.</summary>
        public IReadOnlyCollection<string> Paths => _exact.Keys;

        /// <summary>The files watched by exact path and their spec (the ones that can be held with an oplock).</summary>
        public IReadOnlyDictionary<string, GuardedFileSpec> Exact => _exact;

        /// <summary>The specs of the files watched by exact path whose application has this exe name (asked at every program start).</summary>
        public IReadOnlyList<GuardedFileSpec> OwnedBy(string exe) => _byOwner.TryGetValue(exe, out var specs) ? specs : Array.Empty<GuardedFileSpec>();

        /// <summary>Folders whose files are all reported to the engine, which then applies the name pattern.</summary>
        public IReadOnlyList<string> Folders => _patterns.Select(p => p.Folder).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        /// <summary>The guarded file this path belongs to, or null.</summary>
        public GuardedFileSpec? Match(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (_exact.TryGetValue(path, out var spec)) return spec;
            string? folder, name;
            try
            {
                folder = Path.GetDirectoryName(path);
                name = Path.GetFileName(path);
            }
            catch (ArgumentException) { return null; }
            if (folder is null || string.IsNullOrEmpty(name)) return null;
            foreach (var p in _patterns)
                if (string.Equals(p.Folder, folder, StringComparison.OrdinalIgnoreCase) && p.Name.IsMatch(name)) return p.Spec;
            return null;
        }

        /// <param name="decoyPaths">Decoy paths: a decoy is never also a guarded file.</param>
        public static GuardedFiles Resolve(FabxConfig config, IReadOnlyList<UserProfile> profiles, IEnumerable<string> decoyPaths)
        {
            var result = new GuardedFiles();
            var decoys = new HashSet<string>(decoyPaths, StringComparer.OrdinalIgnoreCase);
            foreach (var spec in config.GuardedFiles)
            {
                var cut = spec.Path.LastIndexOfAny(new[] { '\\', '/' });
                var folderPattern = cut > 0 ? spec.Path.Substring(0, cut) : "";
                var namePattern = cut > 0 ? spec.Path.Substring(cut + 1) : spec.Path;
                if (namePattern.IndexOf('*') >= 0 && folderPattern.Length > 0 && folderPattern.IndexOf('*') < 0)
                {
                    var name = PathPattern.SegmentRegex(namePattern);
                    foreach (var folder in PathPattern.ExpandForAll(folderPattern, profiles))
                        result._patterns.Add((folder.TrimEnd('\\'), name, spec));
                    continue;
                }
                foreach (var path in PathPattern.ExpandForAll(spec.Path, profiles))
                    if (!decoys.Contains(path)) result._exact[path] = spec;
            }
            foreach (var spec in result._exact.Values.Distinct())
                foreach (var exe in spec.Owners.Select(o => o.ExeName).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (!result._byOwner.TryGetValue(exe, out var specs)) result._byOwner[exe] = specs = new List<GuardedFileSpec>();
                    specs.Add(spec);
                }
            return result;
        }
    }
}
