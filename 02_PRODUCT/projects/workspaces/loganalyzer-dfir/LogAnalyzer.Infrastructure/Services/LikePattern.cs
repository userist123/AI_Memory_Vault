using System;
using System.Buffers;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace LogAnalyzer.Infrastructure.Services
{
    /// <summary>
    /// The condition "the value holds the typed text", for texts that lie packed in blocks. Capitals and diacritics do not matter, whichever side has them („stefan”, „ȘTEFAN” and „ştefan”
    /// find each other), and every character a person types is that character: _ % [ \ are no wildcards, because the pages say „conțin”. Both sides are folded in the same way, character
    /// by character, and compared as bytes. A value that is missing never matches.
    /// </summary>
    internal sealed class LikePattern
    {
        private readonly byte[] _run;      // the typed text, folded; empty (only marks were typed) = found nowhere
        private readonly byte[] _plain;    // its longest part that XML has only one way to write

        public LikePattern(string typed)
        {
            var end = typed.IndexOf('\0');   // a NUL closes every packed text, so none may be searched
            var utf8 = Encoding.UTF8.GetBytes(end < 0 ? typed : typed[..end]);
            var room = ArrayPool<byte>.Shared.Rent(utf8.Length + 1);
            var length = Fold(utf8, 0, ref room, 0);
            Fold(room.AsSpan(0, length));
            _run = room.AsSpan(0, length).ToArray();
            ArrayPool<byte>.Shared.Return(room);
            _plain = LongestPlain(_run);
        }

        public bool Matches(string? value)
        {
            if (value is null || _run.Length == 0) return false;
            var utf8 = ArrayPool<byte>.Shared.Rent(Encoding.UTF8.GetMaxByteCount(value.Length));
            var length = Encoding.UTF8.GetBytes(value, utf8);
            Span<int> starts = [0], lengths = [length];
            using var folded = new FoldedTexts(utf8.AsSpan(0, length), starts, lengths);
            var found = folded.Content.IndexOf(_run) >= 0;
            ArrayPool<byte>.Shared.Return(utf8);
            return found;
        }

        /// <summary>Marks the texts that hold the typed one. Each is closed by a NUL, so what is found never runs from one into the next.</summary>
        public void Mark(in FoldedTexts texts, Span<bool> hits)
        {
            if (_run.Length == 0) return;
            for (int row = 0, from = texts.Starts[0]; ;)
            {
                var found = texts.Content[from..].IndexOf(_run);
                if (found < 0) return;
                found += from;
                while (row + 1 < texts.Starts.Length && texts.Starts[row + 1] <= found) row++;
                hits[row] = true;
                if (++row == texts.Starts.Length) return;
                from = texts.Starts[row];
            }
        }

        /// <summary>Marks, among the wanted events that are not marked yet, those with a field (its name or its value) that holds the typed text; the texts are their XML.</summary>
        public void MarkFields(in FoldedTexts xml, ReadOnlySpan<bool> wanted, Span<bool> hits)
        {
            if (_run.Length == 0) return;
            var codes = xml.Content.IndexOf("&#"u8) >= 0;      // a character may be written as its number
            byte[]? room = null;
            for (var row = 0; row < xml.Starts.Length; row++)
            {
                if (!wanted[row] || hits[row] || xml.Lengths[row] <= 0) continue;
                var text = xml.Content.Slice(xml.Starts[row], xml.Lengths[row]);
                if (text.IndexOf(_plain) < 0 && !(codes && text.IndexOf("&#"u8) >= 0)) continue;       // most events end here
                if (room is null || room.Length < text.Length + EventXml.Room)
                {
                    if (room is not null) ArrayPool<byte>.Shared.Return(room);
                    room = ArrayPool<byte>.Shared.Rent(text.Length + EventXml.Room);
                }
                ReadOnlySpan<byte> fields;
                try { fields = room.AsSpan(0, EventXml.Fields(text, room)); }
                catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException) { fields = text; }      // one event that cannot be read by its fields is searched as it is written, never the end of the search
                hits[row] = fields.IndexOf(_run) >= 0;
            }
            if (room is not null) ArrayPool<byte>.Shared.Return(room);
        }

        private static byte[] LongestPlain(byte[] run)
        {
            int best = 0, length = 0;
            for (int i = 0, from = 0; i <= run.Length; i++)
            {
                if (i < run.Length && run[i] is not ((byte)'&' or (byte)'<' or (byte)'>' or (byte)'"' or (byte)'\'' or < 0x20)) continue;
                if (i - from > length) (best, length) = (from, i - from);
                from = i + 1;
            }
            return run[best..(best + length)];
        }

        // ---- folding: the letter without its marks (canonical decomposition, the marks left out), small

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

        /// <summary>
        /// Writes the text into <paramref name="room"/> from <paramref name="at"/> on, its characters outside ASCII folded (A-Z are left for the pass over the whole). The room must have the
        /// length of the text and <paramref name="after"/> bytes for what follows; it is replaced by a larger one where a character gets longer.
        /// </summary>
        internal static int Fold(ReadOnlySpan<byte> text, int at, ref byte[] room, int after)
        {
            Span<byte> one = stackalloc byte[LongestFolded];
            while (true)
            {
                var plain = text.IndexOfAnyExceptInRange((byte)0, (byte)0x7F);
                if (plain < 0)
                {
                    text.CopyTo(room.AsSpan(at));
                    return at + text.Length;
                }
                text[..plain].CopyTo(room.AsSpan(at));
                at += plain;
                Rune.DecodeFromUtf8(text[plain..], out var rune, out var read);
                text = text[(plain + read)..];
                var length = Fold(rune, one);
                if (length > read && at + length + text.Length + after > room.Length)
                {
                    var larger = ArrayPool<byte>.Shared.Rent(checked(at + length + text.Length + after + text.Length / 4 + 64));
                    room.AsSpan(0, at).CopyTo(larger);
                    ArrayPool<byte>.Shared.Return(room);
                    room = larger;
                }
                one[..length].CopyTo(room.AsSpan(at));
                at += length;
            }
        }

        internal const int LongestFolded = 12;
        private const uint TooLong = 0xFF;
        private static readonly uint[] Known = new uint[0x10000];      // by character: 1 + the length of what it becomes, then its bytes; 0 = not asked yet

        /// <summary>What one character becomes. The same wherever it stands, so a text that is part of another one stays part of it.</summary>
        internal static int Fold(Rune rune, Span<byte> to)
        {
            if (!rune.IsBmp)
            {
                if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.NonSpacingMark) return 0;
                return Rune.ToLowerInvariant(Rune.ToUpperInvariant(rune)).EncodeToUtf8(to);
            }
            var known = Known[rune.Value];
            if (known == 0)
            {
                var length = Letters((char)rune.Value, to);
                known = length > 3 ? TooLong : (uint)(length + 1);
                for (var i = 0; i < length && length <= 3; i++) known |= (uint)to[i] << (8 * (i + 1));
                Known[rune.Value] = known;
                return length;
            }
            if (known == TooLong) return Letters((char)rune.Value, to);
            for (var i = 0; i < 3; i++) to[i] = (byte)(known >> (8 * (i + 1)));
            return (int)(known & 0xFF) - 1;
        }

        private static int Letters(char c, Span<byte> to)
        {
            // a Korean syllable is a letter of its own, not one with marks; what is no character has no decomposition, and asking for it throws
            var whole = c.ToString();
            if (c is not (>= '\uAC00' and <= '\uD7A3' or >= '\uFDD0' and <= '\uFDEF' or >= '\uFFFD'))
                try { whole = whole.Normalize(NormalizationForm.FormD); }
                catch (ArgumentException) { }
            var length = 0;
            foreach (var part in whole.EnumerateRunes())
                if (Rune.GetUnicodeCategory(part) != UnicodeCategory.NonSpacingMark)
                    length += Rune.ToLowerInvariant(Rune.ToUpperInvariant(part)).EncodeToUtf8(to[length..]);      // through the capital: ς and σ have the same one
            return length;
        }
    }

    /// <summary>
    /// The texts of a column, folded for a search: in place where all are ASCII, as nearly always; else in a buffer of their own, because a letter without its mark is shorter. Each is closed by a NUL.
    /// </summary>
    internal readonly ref struct FoldedTexts
    {
        private readonly byte[]? _room;

        /// <param name="lengths">Below 0: no text.</param>
        public FoldedTexts(Span<byte> content, ReadOnlySpan<int> starts, ReadOnlySpan<int> lengths)
        {
            int first = starts[0], end = starts[^1] + Math.Max(lengths[^1], 0);
            var texts = content[first..end];
            if (!texts.ContainsAnyExceptInRange((byte)0, (byte)0x7F))
            {
                LikePattern.Fold(texts);
                Content = content[..end];
                Starts = starts;
                Lengths = lengths;
                return;
            }
            var room = ArrayPool<byte>.Shared.Rent(texts.Length + starts.Length);
            int[] from = new int[starts.Length], size = new int[starts.Length];
            var at = 0;
            for (var r = 0; r < starts.Length; r++)
            {
                from[r] = at;
                size[r] = -1;
                if (lengths[r] >= 0) size[r] = (at = LikePattern.Fold(content.Slice(starts[r], lengths[r]), at, ref room, end - starts[r] - lengths[r] + starts.Length - r)) - from[r];
                room[at++] = 0;
            }
            LikePattern.Fold(room.AsSpan(0, at));
            _room = room;
            Content = room.AsSpan(0, at);
            Starts = from;
            Lengths = size;
        }

        /// <summary>Up to the end of the last text.</summary>
        public ReadOnlySpan<byte> Content { get; }
        public ReadOnlySpan<int> Starts { get; }
        public ReadOnlySpan<int> Lengths { get; }

        public void Dispose() { if (_room is not null) ArrayPool<byte>.Shared.Return(_room); }
    }

    /// <summary>
    /// The fields of an event as its XML holds them: the names in the attributes (Data Name='ParentImage') and the values, not the tags. Of the part „System” right under „Event” only the
    /// account (Security UserID) is taken: its source, number, station and time have columns of their own, and the number of a record would answer for the number of an event. Any other
    /// element with that name, a comment and an instruction are searched: Windows does not write them, so what stands there was put there by somebody.
    /// </summary>
    internal static class EventXml
    {
        /// <summary>What the room for the fields needs more than the length of the XML.</summary>
        public const int Room = LikePattern.LongestFolded + 4;

        /// <summary>Writes the names and the values of folded XML, each closed by a NUL, and gives their length. What is no XML is taken as text: nothing that is there is left out.</summary>
        public static int Fields(ReadOnlySpan<byte> xml, Span<byte> to)
        {
            int at = 0, n = 0, depth = 0;
            bool anEvent = false, system = false, systemSeen = false;
            while (at < xml.Length)
            {
                var open = NextTag(xml, at);
                if (!system) n = Add(xml[at..open], to, n);
                if (open == xml.Length) break;
                at = open;
                if (xml[at + 1] is (byte)'!' or (byte)'?')      // characters, a comment, an instruction: as they are written
                {
                    var from = 2;
                    var mark = ">"u8;
                    if (xml[at..].StartsWith("<![cdata["u8)) { from = 9; mark = "]]>"u8; }
                    else if (xml[at..].StartsWith("<!--"u8)) { from = 4; mark = "-->"u8; }
                    else if (xml[at + 1] == (byte)'?') mark = "?>"u8;
                    var text = xml[(at + from)..];
                    var length = text.IndexOf(mark);
                    if (length < 0) length = text.Length;
                    text[..length].CopyTo(to[n..]);
                    n += length;
                    to[n++] = 0;
                    at = Math.Min(at + from + length + mark.Length, xml.Length);
                    continue;
                }
                var tag = xml[(at + 1)..];
                var closing = tag[0] == (byte)'/';
                var name = closing ? tag[1..] : tag;
                if (name.IndexOfAny(" \t\r\n/>"u8) is var after and >= 0) name = name[..after];
                var security = system && name.SequenceEqual("security"u8);
                int end = at + 1, before = n;
                var whole = false;
                while (xml[end..].IndexOfAny((byte)'>', (byte)'"', (byte)'\'') is var next and >= 0)
                {
                    end += next;
                    if (xml[end] == (byte)'>') { whole = true; break; }
                    var close = xml[(end + 1)..].IndexOf(xml[end]);
                    if (close < 0) break;
                    var attribute = xml[at..end].TrimEnd(" \t\r\n="u8);
                    attribute = attribute[(attribute.LastIndexOfAny(" \t\r\n"u8) + 1)..];
                    if (security ? attribute.SequenceEqual("userid"u8) : !system && !attribute.StartsWith("xmlns"u8)) n = Add(xml.Slice(end + 1, close), to, n);
                    end += close + 2;
                }
                if (!whole)      // a tag that is never closed is text, once: not also the attributes read until then
                {
                    n = Add(xml[at..], to, before);
                    break;
                }
                var named = name.SequenceEqual("system"u8);
                if (closing)
                {
                    if (depth > 0) depth--;
                    if (named) system = false;          // one that „Event” ends is not closed: see the last line
                }
                else
                {
                    var closed = xml[end - 1] == (byte)'/';
                    if (depth == 0) anEvent = name.SequenceEqual("event"u8);
                    else if (named && depth == 1 && anEvent && !systemSeen) (system, systemSeen) = (!closed, true);
                    if (!closed) depth++;
                }
                at = end + 1;
            }
            return system ? Add(xml, to, 0) : n;      // a „System” that is never closed would leave out all that follows it
        }

        /// <summary>A „&lt;” that opens no tag is text: the rows made from a table hold it as it was read.</summary>
        private static int NextTag(ReadOnlySpan<byte> xml, int from)
        {
            while (xml[from..].IndexOf((byte)'<') is var next and >= 0)
            {
                from += next;
                if (from + 1 < xml.Length && xml[from + 1] is >= (byte)'a' and <= (byte)'z' or (byte)'/' or (byte)'!' or (byte)'?' or (byte)'_') return from;
                from++;
            }
            return xml.Length;
        }

        private static int Add(ReadOnlySpan<byte> text, Span<byte> to, int n)
        {
            if (text.IndexOfAnyExcept(" \t\r\n"u8) < 0) return n;
            while (text.IndexOf((byte)'&') is var sign and >= 0)
            {
                text[..sign].CopyTo(to[n..]);
                n += sign;
                text = text[sign..];
                var length = Decoded(text, to[n..], out var read);
                n += length;
                text = text[read..];
            }
            text.CopyTo(to[n..]);
            n += text.Length;
            to[n] = 0;
            return n + 1;
        }

        /// <summary>The character written as &amp;amp; or as its number; anything else is the sign itself.</summary>
        private static int Decoded(ReadOnlySpan<byte> text, Span<byte> to, out int read)
        {
            read = 1;
            to[0] = (byte)'&';
            var end = text[..Math.Min(text.Length, 12)].IndexOf((byte)';');
            if (end < 2) return 1;
            var name = text[1..end];
            var c = name.SequenceEqual("amp"u8) ? '&' : name.SequenceEqual("lt"u8) ? '<' : name.SequenceEqual("gt"u8) ? '>' : name.SequenceEqual("quot"u8) ? '"' : name.SequenceEqual("apos"u8) ? '\'' : 0;
            if (c == 0)
            {
                var hex = name.Length > 2 && name[1] == (byte)'x';
                if (name[0] != (byte)'#' || !int.TryParse(name[(hex ? 2 : 1)..], hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, CultureInfo.InvariantCulture, out c) || c == 0 || !Rune.IsValid(c)) return 1;
            }
            read = end + 1;
            var length = LikePattern.Fold(new Rune(c), to);
            LikePattern.Fold(to[..length]);
            return length;
        }
    }
}
