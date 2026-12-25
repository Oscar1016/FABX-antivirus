using System;
using System.Collections.Generic;

namespace Fabx.Core.Analysis
{
    /// <summary>
    /// Finds many words at once in bytes that come in pieces (Aho-Corasick): each as plain text and as Windows' two-byte text, whatever the
    /// case. One pass, however many words there are.
    /// </summary>
    internal sealed class WordFinder
    {
        private readonly List<int[]> _next = new() { new int[256] };
        private readonly List<int> _fail = new() { 0 };
        private readonly List<List<int>?> _ends = new() { null };
        private readonly Dictionary<string, int> _numbers = new(StringComparer.OrdinalIgnoreCase);
        private readonly bool[] _found;
        private readonly int[][] _steps;       // the same as above, quicker to read
        private readonly int[]?[] _words;
        private int _state;

        /// <param name="words">ASCII; any other character never matches.</param>
        public WordFinder(IEnumerable<string> words)
        {
            foreach (var word in words)
            {
                if (word.Length == 0 || _numbers.ContainsKey(word)) continue;
                var number = _numbers.Count;
                _numbers[word] = number;
                var plain = new byte[word.Length];
                var wide = new byte[word.Length * 2 - 1];   // without the last zero: the next byte may be anything
                for (var i = 0; i < word.Length; i++) plain[i] = wide[i * 2] = Lower((byte)(word[i] < 128 ? word[i] : 0xFF));
                Add(plain, number);
                Add(wide, number);
            }
            Link();
            _found = new bool[_numbers.Count];
            _steps = _next.ToArray();
            _words = _ends.ConvertAll(ends => ends?.ToArray()).ToArray();
        }

        private static byte Lower(byte b) => b is >= (byte)'A' and <= (byte)'Z' ? (byte)(b + 32) : b;

        private void Add(byte[] word, int number)
        {
            var at = 0;
            foreach (var b in word)
            {
                if (_next[at][b] == 0)
                {
                    _next[at][b] = _next.Count;
                    _next.Add(new int[256]);
                    _fail.Add(0);
                    _ends.Add(null);
                }
                at = _next[at][b];
            }
            (_ends[at] ??= new List<int>(1)).Add(number);
        }

        // Every missing step becomes the one of the longest end that is also a start: from then on, one table look-up per byte.
        private void Link()
        {
            var queue = new Queue<int>();
            foreach (var first in _next[0]) if (first != 0) queue.Enqueue(first);
            while (queue.Count > 0)
            {
                var at = queue.Dequeue();
                if (_ends[_fail[at]] is { } more) (_ends[at] ??= new List<int>()).AddRange(more);
                for (var b = 0; b < 256; b++)
                {
                    var to = _next[at][b];
                    if (to == 0) { _next[at][b] = _next[_fail[at]][b]; continue; }
                    _fail[to] = _next[_fail[at]][b];
                    queue.Enqueue(to);
                }
            }
            for (var b = (int)'A'; b <= 'Z'; b++)
                foreach (var step in _next) step[b] = step[b + 32];
        }

        /// <summary>Starts another text: a word is not looked for across two of them.</summary>
        public void Restart() => _state = 0;

        public void Feed(byte[] bytes, int count)
        {
            var at = _state;
            for (var i = 0; i < count; i++)
            {
                at = _steps[at][bytes[i]];
                if (_words[at] is { } words)
                    foreach (var number in words) _found[number] = true;
            }
            _state = at;
        }

        public bool Has(string word) => _numbers.TryGetValue(word, out var number) && _found[number];
    }
}
