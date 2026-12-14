using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace Fabx.Installer.Actions
{
    /// <summary>
    /// Reads what <c>FABX.Service.exe --pending</c> prints: a JSON array of objects with, among others, a <c>name</c>
    /// (plain ASCII; non-ASCII characters come escaped as <c>\uXXXX</c>). Anything else means "cannot know".
    /// </summary>
    internal static class PendingList
    {
        [DataContract]
        private sealed class Entry
        {
            [DataMember(Name = "name")] public string? Name { get; set; }
        }

        /// <summary>The names of the frozen programs that wait; false (and an empty list) when the text is not that array.</summary>
        public static bool TryParse(string? json, out IReadOnlyList<string> names)
        {
            names = Array.Empty<string>();
            if (string.IsNullOrWhiteSpace(json) || !json!.TrimStart().StartsWith("[", StringComparison.Ordinal)) return false;   // the serializer would take {} for an empty list
            try
            {
                var serializer = new DataContractJsonSerializer(typeof(List<Entry>));
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json!.Trim()));
                if (serializer.ReadObject(stream) is not List<Entry> entries || entries.Any(e => e is null)) return false;
                names = entries.Select(e => string.IsNullOrWhiteSpace(e.Name) ? "?" : e.Name!).ToList();
                return true;
            }
            catch (Exception e) when (e is SerializationException || e is InvalidCastException || e is FormatException || e is ArgumentException || e is System.Xml.XmlException)
            {
                return false;
            }
        }
    }
}
