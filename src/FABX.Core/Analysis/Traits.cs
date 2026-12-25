using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using Fabx.Core.Config;

namespace Fabx.Core.Analysis
{
    /// <summary>One thing a program may be able to do, and the words in its file that give it away.</summary>
    [DataContract]
    public sealed class Trait
    {
        [DataMember(Name = "id")] public string Id { get; set; } = "";
        /// <summary>What to tell the user, in each language.</summary>
        [DataMember(Name = "es")] public string Es { get; set; } = "";
        [DataMember(Name = "en")] public string En { get; set; } = "";
        /// <summary>Every one of these is in the file...</summary>
        [DataMember(Name = "all", EmitDefaultValue = false)] public List<string>? All { get; set; }
        /// <summary>...and at least one of these, if there are any.</summary>
        [DataMember(Name = "any", EmitDefaultValue = false)] public List<string>? Any { get; set; }

        internal IEnumerable<string> Words => (All ?? new List<string>()).Concat(Any ?? new List<string>());
        internal bool IsUsable => Es?.Length > 0 && En?.Length > 0 && Words.Any() && Words.All(word => word?.Length >= 3);
        internal bool IsIn(Func<string, bool> has) => (All ?? new List<string>()).All(has) && (Any is not { Count: > 0 } any || any.Any(has));
    }

    /// <summary>
    /// The things FABX can recognise in a program (config\rasgos.json, next to the tray), the most telling first. Plain text on purpose: anybody
    /// can read what is looked for, and none of those words is inside FABX's own programs.
    /// </summary>
    [DataContract]
    public sealed class TraitList
    {
        [DataMember(Name = "traits")] public List<Trait> Traits { get; set; } = new();

        /// <summary>Never throws: without a list that can be read there is nothing to recognise.</summary>
        public static TraitList Load(string path)
        {
            try
            {
                var bytes = File.ReadAllBytes(path);
                if (!JsonShape.IsClosed(bytes)) return new TraitList();
                using var stream = new MemoryStream(bytes);
                if (new DataContractJsonSerializer(typeof(TraitList)).ReadObject(stream) is not TraitList { Traits: not null } list) return new TraitList();
                list.Traits.RemoveAll(trait => trait is not { IsUsable: true });
                return list;
            }
            catch (Exception e) when (e is not OutOfMemoryException) { return new TraitList(); }
        }
    }
}
