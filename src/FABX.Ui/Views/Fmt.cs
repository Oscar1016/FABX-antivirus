using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Fabx.Core.Engine;
using Fabx.Core.Identity;

namespace Fabx.Ui
{
    /// <summary>Small formatting rules shared by the views: unknown values are a dash, never blank or a crash.</summary>
    internal static class Fmt
    {
        /// <summary>
        /// Text from the service made safe to show: every character that hides or reorders text (Unicode categories Cc, Cf, Zl, Zp:
        /// bidi overrides, zero-width marks, newlines...) becomes a visible <c>[U+XXXX]</c>, so a name cannot pose as another.
        /// </summary>
        public static string Visible(string? s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder? sb = null;
            for (var i = 0; i < s!.Length; i++)
            {
                var category = char.GetUnicodeCategory(s, i);
                var length = char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]) ? 2 : 1;
                if (category == UnicodeCategory.Control || category == UnicodeCategory.Format
                    || category == UnicodeCategory.LineSeparator || category == UnicodeCategory.ParagraphSeparator)
                {
                    sb ??= new StringBuilder(s.Length + 8).Append(s, 0, i);
                    sb.Append("[U+").Append(char.ConvertToUtf32(s, i).ToString("X4", CultureInfo.InvariantCulture)).Append(']');
                }
                else sb?.Append(s, i, length);
                i += length - 1;
            }
            return sb?.ToString() ?? s;
        }

        /// <summary>The catalog's messages start in lower case: here one is a sentence. A name or a path at the start is left as it is.</summary>
        public static string Sentence(string text)
        {
            var first = text.TakeWhile(c => c != ' ').ToList();
            return first.Count > 0 && first.All(char.IsLetter) ? char.ToUpper(text[0], CultureInfo.InvariantCulture) + text.Substring(1) : text;
        }

        public static string OrDash(string? s) => string.IsNullOrWhiteSpace(s) ? Texts.Dash : Visible(s);

        public static string FileName(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return Texts.Dash;
            try { var name = Path.GetFileName(path); return Visible(string.IsNullOrEmpty(name) ? path : name); }
            catch (ArgumentException) { return Visible(path); }
        }

        public static string Folder(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return Texts.Dash;
            try { return Visible(Path.GetDirectoryName(path) is { Length: > 0 } dir ? dir : path); }
            catch (ArgumentException) { return Visible(path); }
        }

        /// <summary>
        /// The signer, only when the signature is valid. A signature that does not check ("Invalid") keeps the name it claims, which
        /// anyone can forge, so it is never shown as the signer. A dash when nothing is known about the program.
        /// </summary>
        public static string Signer(string? signer, SignatureState? signatureState, string? imagePath, Texts t)
        {
            if (signatureState == null && string.IsNullOrWhiteSpace(signer) && string.IsNullOrWhiteSpace(imagePath)) return Texts.Dash;
            if (signatureState == SignatureState.Valid) return string.IsNullOrWhiteSpace(signer) ? t.ValidSignatureNoName : Visible(signer);
            if (signatureState == SignatureState.Invalid) return t.InvalidSignature;
            return string.IsNullOrWhiteSpace(imagePath) ? Texts.Dash : t.NotSigned;
        }

        public static string Signer(MemberView m, Texts t) => Signer(m.Signer, m.SignatureState, m.ImagePath, t);

        public static string LocalTime(DateTime utc) => utc.ToLocalTime().ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

        public static string LocalDateTime(DateTime utc) => utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

        public static bool IsSet(DateTime utc) => utc.Year > 2000;
    }
}
