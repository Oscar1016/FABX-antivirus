using System;
using System.IO;
using Fabx.Core.Engine;

namespace Fabx.Ui
{
    /// <summary>Small formatting rules shared by the views: unknown values are a dash, never blank or a crash.</summary>
    internal static class Fmt
    {
        public static string OrDash(string? s) => string.IsNullOrWhiteSpace(s) ? Texts.Dash : s!;

        public static string FileName(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return Texts.Dash;
            try { var name = Path.GetFileName(path); return string.IsNullOrEmpty(name) ? path! : name; }
            catch (ArgumentException) { return path!; }
        }

        public static string Folder(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return Texts.Dash;
            try { return Path.GetDirectoryName(path) is { Length: > 0 } dir ? dir : path!; }
            catch (ArgumentException) { return path!; }
        }

        /// <summary>The signer, "sin firmar" when the program is known but has none, a dash when nothing is known.</summary>
        public static string Signer(string? signer, string? imagePath, Texts t) =>
            !string.IsNullOrWhiteSpace(signer) ? signer! : string.IsNullOrWhiteSpace(imagePath) ? Texts.Dash : t.NotSigned;

        public static string Signer(MemberView m, Texts t) => Signer(m.Signer, m.ImagePath, t);

        public static string LocalTime(DateTime utc) => utc.ToLocalTime().ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

        public static string LocalDateTime(DateTime utc) => utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

        public static bool IsSet(DateTime utc) => utc.Year > 2000;
    }
}
