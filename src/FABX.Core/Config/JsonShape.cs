namespace Fabx.Core.Config
{
    internal static class JsonShape
    {
        /// <summary>
        /// Whether every object, array and string that opens in these UTF-8 bytes also closes. DataContractJsonSerializer
        /// accepts a file cut after any complete value and silently drops the rest, so a cut file has to be told apart here.
        /// </summary>
        public static bool IsClosed(byte[] bytes)
        {
            var depth = 0;
            var inText = false;
            for (var i = 0; i < bytes.Length; i++)
            {
                var c = (char)bytes[i];
                if (inText)
                {
                    if (c == '\\') i++;
                    else if (c == '"') inText = false;
                }
                else if (c == '"') inText = true;
                else if (c == '{' || c == '[') depth++;
                else if ((c == '}' || c == ']') && --depth < 0) return false;
            }
            return depth == 0 && !inText;
        }
    }
}
