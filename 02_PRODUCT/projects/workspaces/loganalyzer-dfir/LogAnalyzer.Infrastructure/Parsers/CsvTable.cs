using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace LogAnalyzer.Infrastructure.Parsers
{
    /// <summary>
    /// Records of a CSV that may be hostile: read in pieces, never a whole line or file in memory. A record longer than <see cref="MaxRecord"/> characters
    /// (one endless line, a quote that never closes) is dropped and reading starts again at the next line; the lines lost are counted.
    /// </summary>
    internal sealed class CsvRecords(TextReader reader, char separator, CancellationToken ct)
    {
        public const int MaxRecord = 1 << 18, MaxFields = 1024;
        private readonly char[] _buffer = new char[1 << 15];
        private int _length, _at;
        private readonly StringBuilder _field = new();

        private int Peek()
        {
            if (_at == _length)
            {
                ct.ThrowIfCancellationRequested();
                (_length, _at) = (reader.Read(_buffer, 0, _buffer.Length), 0);
                if (_length == 0) return -1;
            }
            return _buffer[_at];
        }

        /// <summary>The next record into <paramref name="fields"/>; false at the end. <paramref name="lost"/> above 0 means the record was dropped with so many lines.</summary>
        public bool Next(List<string> fields, out long lost)
        {
            fields.Clear();
            _field.Clear();
            lost = 0;
            if (Peek() < 0) return false;
            bool quoted = false;
            int size = 0, lines = 0;
            while (true)
            {
                int next = Peek();
                if (next < 0)
                {
                    if (quoted) { lost = _field.Length > 0 && _field[^1] == '\n' ? lines : lines + 1; fields.Clear(); return true; }
                    break;
                }
                char c = (char)next;
                _at++;
                if (++size > MaxRecord || fields.Count >= MaxFields)
                {
                    while (c != '\n' && (next = Peek()) >= 0) { c = (char)next; _at++; }
                    lost = lines + 1;
                    fields.Clear();
                    return true;
                }
                if (quoted)
                {
                    if (c == '"')
                    {
                        if (Peek() == '"') { _at++; _field.Append('"'); }
                        else quoted = false;
                    }
                    else
                    {
                        if (c == '\n') lines++;
                        if (c != '\0') _field.Append(c);
                    }
                }
                else if (c == '"' && IsBlank(_field)) { _field.Clear(); quoted = true; }   // a quote inside a value (6" disk) is a character
                else if (c == separator) { fields.Add(_field.ToString().Trim()); _field.Clear(); }
                else if (c == '\n') break;
                else if (c == '\r') { if (Peek() != '\n') break; }
                else if (c != '\0') _field.Append(c);
            }
            fields.Add(_field.ToString().Trim());
            return true;
        }

        private static bool IsBlank(StringBuilder text)
        {
            for (int i = 0; i < text.Length; i++) if (text[i] != ' ') return false;
            return true;
        }

        /// <summary>Opens the text by its mark; without one, UTF-16 is seen by its zero bytes, and bytes that are not UTF-8 are read as the Romanian Windows code page.</summary>
        public static StreamReader Open(string path)
        {
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            try
            {
                var head = new byte[4096];
                int n = stream.ReadAtLeast(head, head.Length, false);
                stream.Position = 0;
                int even = 0, odd = 0;
                for (int i = 0; i < n; i++) if (head[i] == 0) { if (i % 2 == 0) even++; else odd++; }
                Encoding encoding = new UTF8Encoding(false);
                if (odd > n / 4 && even < n / 16) encoding = Encoding.Unicode;
                else if (even > n / 4 && odd < n / 16) encoding = Encoding.BigEndianUnicode;
                else
                {
                    try { new UTF8Encoding(false, true).GetDecoder().GetCharCount(head, 0, n, flush: false); }
                    catch (DecoderFallbackException) { encoding = CodePagesEncodingProvider.Instance.GetEncoding(1250) ?? encoding; }
                }
                return new StreamReader(stream, encoding, detectEncodingFromByteOrderMarks: true);
            }
            catch { stream.Dispose(); throw; }
        }

        /// <summary>A column name without case, spaces, marks and diacritics: „Data și ora (UTC)” is „datasiorautc”.</summary>
        public static string Key(string name)
        {
            var key = new StringBuilder();
            foreach (var c in name.Normalize(NormalizationForm.FormD))
                if (char.IsLetterOrDigit(c)) key.Append(char.ToLowerInvariant(c));
            return key.ToString();
        }
    }

    /// <summary>Which of the two numbers of „03/04/2026” is the day, as the whole column shows it.</summary>
    internal enum SlashOrder { Unknown, DayFirst, MonthFirst, Contradictory }

    /// <summary>The dates of a column. Nothing is guessed: an ambiguous date stays unread.</summary>
    internal sealed class CsvDates
    {
        private static readonly Regex Shape = new(
            @"^(?<a>[0-9]{1,4})(?<s>[-./])(?<b>[0-9]{1,2})\k<s>(?<c>[0-9]{1,4})(?:(?:T|,?\s+)(?<h>[0-9]{1,2}):(?<m>[0-9]{2})(?::(?<sec>[0-9]{2})(?:[.,](?<frac>[0-9]+))?)?\s*(?<ap>[AaPp]\.?[Mm]\.?)?\s*(?<z>Z|UTC|[+-][0-9]{2}:?[0-9]{2})?)?$",
            RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

        private bool _dayFirst, _monthFirst, _halfDay;

        public SlashOrder Order =>
            _dayFirst && _monthFirst ? SlashOrder.Contradictory : _dayFirst ? SlashOrder.DayFirst : _monthFirst || _halfDay ? SlashOrder.MonthFirst : SlashOrder.Unknown;   // „M/d/yyyy h:mm tt”

        /// <summary>True when no day is above 12 and only AM/PM speaks for the American order.</summary>
        public bool MonthFirstByHalfDay => _halfDay && !_dayFirst && !_monthFirst;

        private static Match Match(string cell) => Shape.Match(cell.Length > 64 ? "" : cell);

        /// <summary>One cell of the column, seen before any is read.</summary>
        public void Learn(string cell)
        {
            var m = Match(cell);
            if (!m.Success || m.Groups["s"].Value != "/" || m.Groups["a"].Length == 4) return;
            if (int.Parse(m.Groups["a"].Value, CultureInfo.InvariantCulture) > 12) _dayFirst = true;
            else if (int.Parse(m.Groups["b"].Value, CultureInfo.InvariantCulture) > 12) _monthFirst = true;
            if (m.Groups["ap"].Success) _halfDay = true;
        }

        /// <summary>The time as UTC when the cell names a zone, else the clock as written; null when it cannot be read for sure.</summary>
        public DateTime? Read(string cell, out bool zone)
        {
            zone = false;
            var m = Match(cell);
            if (!m.Success) return null;
            int Part(string name) => m.Groups[name].Success ? int.Parse(m.Groups[name].Value, CultureInfo.InvariantCulture) : 0;
            int year, month, day;
            if (m.Groups["a"].Length == 4) (year, month, day) = (Part("a"), Part("b"), Part("c"));
            else if (m.Groups["c"].Length != 4) return null;
            else if (m.Groups["s"].Value == ".") (year, month, day) = (Part("c"), Part("b"), Part("a"));
            else
            {
                if (m.Groups["s"].Value != "/") return null;
                var order = Order;
                if (order == SlashOrder.Contradictory) return null;
                if (order == SlashOrder.Unknown && Part("a") != Part("b")) return null;
                (year, month, day) = order == SlashOrder.DayFirst ? (Part("c"), Part("b"), Part("a")) : (Part("c"), Part("a"), Part("b"));
            }
            int hour = Part("h");
            if (m.Groups["ap"].Success)
            {
                if (hour is < 1 or > 12) return null;
                hour = hour % 12 + (char.ToLowerInvariant(m.Groups["ap"].Value[0]) == 'p' ? 12 : 0);
            }
            try
            {
                var time = new DateTime(year, month, day, hour, Part("m"), Part("sec"), DateTimeKind.Utc);
                if (m.Groups["frac"].Success) time = time.AddTicks(long.Parse(m.Groups["frac"].Value.PadRight(7, '0')[..7], CultureInfo.InvariantCulture));
                var z = m.Groups["z"].Value;
                zone = z.Length > 0;
                if (z is not ("" or "Z" or "UTC"))
                {
                    var offset = new TimeSpan(int.Parse(z.AsSpan(1, 2), CultureInfo.InvariantCulture), int.Parse(z.AsSpan(z.Length - 2), CultureInfo.InvariantCulture), 0);
                    time = z[0] == '+' ? time - offset : time + offset;
                }
                return time;
            }
            catch (ArgumentOutOfRangeException) { return null; }
        }
    }
}
