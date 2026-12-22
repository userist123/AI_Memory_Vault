using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;

namespace LogAnalyzer.Infrastructure.Services
{
    /// <summary>
    /// The condition "value LIKE '%text%'" as SQLite decides it, for texts that lie packed in blocks: A-Z and a-z are the same letter (Ș and ș are not), the % and _ a person
    /// types are wildcards, _ is one character however many bytes it takes, a value and a text end at their first NUL, and a value that is missing never matches.
    /// The tests compare the answers with those of SQLite itself.
    /// </summary>
    internal sealed class LikePattern
    {
        private const int AnyCharacter = -1, Unreadable = 0xFFFD;
        private readonly Piece[] _pieces;     // what stands between the %: the first place of each, one after the other
        private readonly byte[] _run;         // the longest run of plain characters: a text without it cannot match
        private readonly bool _onlyRun;       // the condition is just "contains the run"
        private readonly bool _atEnd;         // the last piece has to stand at the end of the text

        public LikePattern(string typed)
        {
            var end = typed.IndexOf('\0');
            var parts = (end < 0 ? typed : typed[..end]).Split('%');
            _pieces = [.. parts.Where(p => p.Length > 0).Select(p => new Piece(p))];
            _run = _pieces.Select(p => p.Run).MaxBy(r => r.Length) ?? [];
            _atEnd = end > 0 && parts[^1].Length > 0;   // nothing follows a NUL, not even the closing %
            _onlyRun = !_atEnd && _pieces.Length == 1 && _pieces[0].IsRun;
        }

        public bool Matches(string? value)
        {
            if (value is null) return false;
            var utf8 = Encoding.UTF8.GetBytes(value);
            Fold(utf8);
            return Matches((ReadOnlySpan<byte>)utf8);
        }

        /// <summary>Marks the rows whose text matches. The texts lie folded one after the other, each closed by a NUL; a length below 0 is a missing text.</summary>
        public void Mark(ReadOnlySpan<byte> folded, ReadOnlySpan<int> starts, ReadOnlySpan<int> lengths, Span<bool> hits)
        {
            if (_run.Length == 0)
            {
                for (var r = 0; r < starts.Length; r++) hits[r] |= lengths[r] >= 0 && Matches(folded.Slice(starts[r], lengths[r]));
                return;
            }
            for (int row = 0, from = starts[0]; ;)
            {
                var found = folded[from..].IndexOf(_run);
                if (found < 0) return;
                found += from;
                while (row + 1 < starts.Length && starts[row + 1] <= found) row++;
                var text = folded.Slice(starts[row], lengths[row]);
                hits[row] |= _onlyRun ? text[..(found - starts[row])].IndexOf((byte)0) < 0 : Matches(text);
                if (++row == starts.Length) return;
                from = starts[row];
            }
        }

        private bool Matches(ReadOnlySpan<byte> folded)
        {
            var end = folded.IndexOf((byte)0);
            if (end >= 0) folded = folded[..end];
            var at = 0;
            for (var i = 0; i < _pieces.Length; i++)
            {
                at = _atEnd && i == _pieces.Length - 1 ? _pieces[i].AtEnd(folded, at) : _pieces[i].Find(folded, at);
                if (at < 0) return false;
            }
            return true;
        }

        /// <summary>Characters and _ : always the same number of characters, so its first place in a text is also the one that ends first.</summary>
        private sealed class Piece
        {
            private readonly int[] _items;
            private readonly int _before;     // items before the run

            public Piece(string text)
            {
                var items = new List<int>();
                List<byte> run = [], longest = [];
                int start = 0;
                Span<byte> utf8 = stackalloc byte[4];
                foreach (var rune in text.EnumerateRunes())      // half a surrogate pair is U+FFFD, as in the UTF-8 of the statement
                {
                    var c = rune.Value == '_' ? AnyCharacter : Folded(rune);
                    items.Add(c);
                    if (c is AnyCharacter or Unreadable) { (run, start) = ([], items.Count); continue; }
                    run.AddRange(utf8[..new Rune(c).EncodeToUtf8(utf8)]);
                    if (run.Count > longest.Count || ReferenceEquals(run, longest)) (longest, _before) = (run, start);
                }
                (_items, Run) = ([.. items], [.. longest]);
                IsRun = items.TrueForAll(c => c is not (AnyCharacter or Unreadable));
            }

            public byte[] Run { get; }
            public bool IsRun { get; }

            /// <summary>The place after the first occurrence at or after <paramref name="from"/>; below 0 when there is none.</summary>
            public int Find(ReadOnlySpan<byte> text, int from)
            {
                for (var at = from; at < text.Length; at++)
                {
                    var start = at;
                    if (Run.Length > 0)
                    {
                        var found = text[at..].IndexOf(Run);
                        if (found < 0) return -1;
                        at += found;
                        start = Back(text, at, _before, from);
                    }
                    else if ((text[at] & 0xC0) == 0x80) continue;      // inside a character
                    if (start >= 0 && Match(text, start) is var end and >= 0) return end;
                }
                return -1;
            }

            public int AtEnd(ReadOnlySpan<byte> text, int from) => Back(text, text.Length, _items.Length, from) is var start and >= 0 && Match(text, start) == text.Length ? text.Length : -1;

            /// <summary>So many characters back, not further than <paramref name="limit"/> (then below 0).</summary>
            private static int Back(ReadOnlySpan<byte> text, int at, int characters, int limit)
            {
                for (; characters > 0; characters--)
                {
                    do { if (--at < limit) return -1; } while ((text[at] & 0xC0) == 0x80);
                }
                return at;
            }

            private int Match(ReadOnlySpan<byte> text, int at)
            {
                foreach (var item in _items)
                {
                    if (at >= text.Length) return -1;
                    int c = text[at], length = 1;
                    if (c >= 0x80) { Rune.DecodeFromUtf8(text[at..], out var rune, out length); c = Folded(rune); }
                    if (item != AnyCharacter && item != c) return -1;
                    at += length;
                }
                return at;
            }
        }

        /// <summary>SQLite reads U+FFFE and U+FFFF as the replacement character.</summary>
        private static int Folded(Rune rune) => rune.Value switch
        {
            >= 'A' and <= 'Z' => rune.Value | 0x20,
            0xFFFE or 0xFFFF => Unreadable,
            _ => rune.Value,
        };

        /// <summary>A-Z as a-z, in place; every other byte stays (no byte of a longer UTF-8 character is in that range).</summary>
        public static void Fold(Span<byte> text)
        {
            var i = 0;
            Vector<byte> first = new((byte)'A'), letters = new(26), lower = new(0x20);
            for (; i <= text.Length - Vector<byte>.Count; i += Vector<byte>.Count)
            {
                var part = new Vector<byte>(text[i..]);
                (part | (Vector.LessThan(part - first, letters) & lower)).CopyTo(text[i..]);
            }
            for (; i < text.Length; i++)
                if ((uint)(text[i] - 'A') < 26) text[i] |= 0x20;
        }
    }
}
