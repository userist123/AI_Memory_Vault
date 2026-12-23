using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// One import of files while it runs: how far the reading is, and what the operator left out when he stopped it. The reading asks here before every file and at every record it still
    /// has; what it was given before the stop is kept. Read and stopped from different threads.
    /// </summary>
    internal sealed class ImportRun
    {
        // the reading of the files is the second of the four steps on the progress bar
        private const double From = 15, To = 60;
        private static readonly TimeSpan ShowEvery = TimeSpan.FromMilliseconds(250);

        private readonly Action<double, string> _show;
        private readonly Func<TimeSpan> _clock;
        private readonly List<string> _notRead = [], _refused = [], _copies = [], _empty = [];
        private readonly List<(string Name, long Kept)> _broken = [];
        private readonly List<string> _inPart = [], _loaded = [];
        /// <summary>Things true about the rows of a file (its times carry no zone), by the note; said at the end of the import.</summary>
        private readonly Dictionary<string, List<string>> _notes = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _seen = new(StringComparer.OrdinalIgnoreCase);
        private volatile bool _stopped;
        private long _all, _before, _size;
        private string _file = "", _cutIn = "";
        private TimeSpan _shown;

        /// <param name="show">Shows the percentage and the line under the bar.</param>
        /// <param name="clock">For the tests: the time that has passed.</param>
        public ImportRun(Action<double, string> show, Func<TimeSpan>? clock = null)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            (_show, _clock) = (show, clock ?? (() => watch.Elapsed));
        }

        public void Stop() => _stopped = true;
        public bool StopAsked => _stopped;

        /// <summary>True when something was left unread because of the stop. Asked for after the last record it changes nothing.</summary>
        public bool IsPartial => _cutIn.Length > 0 || _notRead.Count > 0;

        /// <summary>Asked before each file. True = the import was stopped and the file is not opened.</summary>
        public bool LeavesOut(string file)
        {
            if (!_stopped) return false;
            _notRead.Add(Path.GetFileName(file));
            return true;
        }

        /// <summary>A file that could not be taken in, so nothing of it was read.</summary>
        public void Refuses(string file) => _refused.Add(Path.GetFileName(file));

        /// <summary>A file that was read to its end and gave no row at all.</summary>
        public void GaveNothing(string file) => _empty.Add(Path.GetFileName(file));

        /// <summary>The reader of a file gave up before its end: what it had given until then is kept.</summary>
        public void BrokeOff(string file, long kept) => _broken.Add((Path.GetFileName(file), kept));

        /// <summary>A file of which some rows were left out: what was read stays, and the pages and the reports say both numbers.</summary>
        public void ReadInPart(string file, long read, long leftOut) => _inPart.Add(
            $"din „{Path.GetFileName(file)}” s-au citit {RoText.Count(read, "rând", "rânduri")}, {RoText.Count(leftOut, "rând a fost lăsat", "rânduri au fost lăsate")} deoparte");

        /// <summary>A file that gave rows to the pages.</summary>
        public void Loaded(string file) => _loaded.Add(Path.GetFileName(file));

        /// <summary>The names of the files that gave rows to the pages, until now.</summary>
        public IReadOnlyList<string> LoadedFiles => _loaded;

        public void Note(string file, string note)
        {
            if (!_notes.TryGetValue(note, out var files)) _notes[note] = files = [];
            files.Add(Path.GetFileName(file));
        }

        /// <summary>Each note once, with the files it is about.</summary>
        public IReadOnlyList<string> Notes => _notes.Select(n => $"{string.Join("; ", n.Value.Take(2))}{(n.Value.Count > 2 ? $" și încă {n.Value.Count - 2}" : "")}: {n.Key}").ToList();

        /// <summary>What the pages show, by the names of the files, and how many of the chosen files are of a kind this import does not read; "" = neither.</summary>
        public string Named(IReadOnlyList<string> skipped)
        {
            var said = new List<string>();
            if (_loaded.Count > 0)
                said.Add("Încărcate: " + string.Join("; ", _loaded.Take(2)) + (_loaded.Count > 2 ? $" și încă {RoText.Count(_loaded.Count - 2, "fișier", "fișiere")}" : ""));
            if (skipped.Count > 0)
            {
                var types = skipped.Select(f => Path.GetExtension(f).ToLowerInvariant()).Select(t => t.Length == 0 ? "fără extensie" : t).Distinct().ToList();
                said.Add(RoText.Count(skipped.Count, "fișier de alt tip NU a fost citit", "fișiere de alte tipuri NU au fost citite")
                    + $" de acest import ({string.Join(", ", types.Take(6))}{(types.Count > 6 ? " și altele" : "")})");
            }
            return string.Join(". ", said);
        }

        /// <summary>The percentage of a table is by its bytes: about how many one row of it takes, from its beginning. 0 = not known.</summary>
        internal static double BytesPerRow(string file)
        {
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var start = new byte[65536];
                int read = stream.ReadAtLeast(start, start.Length, false), rows = 0, end = 0;
                bool quoted = false;
                for (int i = 0; i < read; i++)
                {
                    if (start[i] == (byte)'"') quoted = !quoted;
                    else if (start[i] == (byte)'\n' && !quoted) (rows, end) = (rows + 1, i + 1);
                }
                return rows == 0 ? 0 : (double)end / rows;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
        }

        /// <summary>How the import reads a file, by its name; None = it does not read this kind.</summary>
        internal enum Kind { None, Evtx, Reg, Hive, Csv }

        internal static Kind KindOf(string file)
        {
            bool Ends(string with) => file.EndsWith(with, StringComparison.OrdinalIgnoreCase);
            return Ends(".evtx") ? Kind.Evtx : Ends(".reg") ? Kind.Reg : Ends(".dat") || Ends("ntuser") ? Kind.Hive : Ends(".csv") ? Kind.Csv : Kind.None;
        }

        /// <summary>The file received before with exactly the same content and read the same way: its rows would be there twice, so it is read once. Null for the first of them.</summary>
        public string? CopyOf(string file, string sha256, long length)
        {
            if (length == 0 || KindOf(file) is var kind && kind == Kind.None) return null;
            var key = kind + sha256;
            if (_seen.TryAdd(key, file)) return null;
            var first = _seen[key];
            var (name, of) = (Path.GetFileName(file), Path.GetFileName(first));
            if (name.Equals(of, StringComparison.OrdinalIgnoreCase)) (name, of) = (WithFolder(file), WithFolder(first));
            _copies.Add($"„{name}” este copia lui „{of}”");
            return of;
        }

        private static string WithFolder(string file) => Path.Combine(Path.GetFileName(Path.GetDirectoryName(file) ?? "") ?? "", Path.GetFileName(file));

        /// <summary>The files that were received twice and read once; "" when there were none.</summary>
        public string Copies => _copies.Count == 0 ? ""
            : (_copies.Count == 1 ? "Un fișier a fost primit de două ori și citit o singură dată (același SHA-256): " : $"{RoText.Count(_copies.Count, "fișier", "fișiere")} sunt copii ale altora și nu s-au citit a doua oară (același SHA-256): ")
              + Some(_copies) + ".";

        /// <summary>What the next start says about an import that never came to its end. Kept in the database from before its first row on.</summary>
        public static string NotEnded(string file) =>
            "Ultimul import nu s-a terminat (programul a fost închis, stația s-a oprit sau a apărut o eroare)"
            + (file.Length > 0 ? $" în timpul citirii fișierului „{Path.GetFileName(file)}”; din el și din fișierele care îi urmau lipsesc rânduri." : ", înainte de citirea primului fișier.")
            + " Paginile, alertele și rapoartele sunt incomplete: încărcați din nou fișierele.";

        /// <summary>The files that will be read: the percentage is by their size, a small file is not worth as much as a large one.</summary>
        public void Reads(IEnumerable<string> files) => _all = files.Sum(SizeOf);

        /// <summary>The reading of a file begins.</summary>
        public void Opens(string file)
        {
            (_before, _size, _file) = (_before + _size, SizeOf(file), Path.GetFileName(file));
            _shown = _clock();
            _show(Percent(0), $"Se citește {_file}");
        }

        /// <summary>Asked at each record that is there to be taken. True = the import was stopped, so this record and those after it are left.</summary>
        /// <param name="taken">Records of the file taken before this one.</param>
        /// <param name="announced">How many the file says it has; 0 = not known.</param>
        /// <param name="events">False = the records are values of the registry.</param>
        /// <param name="bytesPerRow">For a table that does not say how many rows it has: moves the percentage, is never said as a number.</param>
        public bool EndsHere(long taken = 0, long announced = 0, bool events = true, double bytesPerRow = 0)
        {
            if (_stopped) { _cutIn = _file; return true; }
            var now = _clock();
            if (taken == 0 || now - _shown < ShowEvery) return false;
            _shown = now;
            double share = announced > 0 ? Math.Min(1, (double)taken / announced) : 0;
            _show(Percent(announced > 0 || _size <= 0 ? share : Math.Min(1, taken * bytesPerRow / _size)), $"Se citește {_file}: " + (announced > 0
                ? $"{RoText.Number(taken)} din circa {RoText.Count(announced, "eveniment", "evenimente")} ({(int)(share * 100)}%)"
                : events ? RoText.Count(taken, "eveniment", "evenimente") : RoText.Count(taken, "valoare de registru", "valori de registru")));
            return false;
        }

        private double Percent(double shareOfFile) => _all <= 0 ? From : From + (To - From) * Math.Min(1, (_before + _size * shareOfFile) / _all);

        private static long SizeOf(string file)
        {
            try { return new FileInfo(file).Length; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return 0; }
        }

        private const int NamesSaid = 10;
        private static string Some(List<string> names) => string.Join("; ", names.Take(NamesSaid)) + (names.Count > NamesSaid ? $"; și încă {names.Count - NamesSaid}" : "");

        /// <summary>What a stopped import, a file that broke off or one that was refused left out, and what is on the pages; "" when everything was read.</summary>
        public string Partial(int events, int registry)
        {
            var said = new List<string>();
            if (IsPartial) said.Add("Importul a fost oprit de operator" + (_cutIn.Length > 0 ? $" în timpul citirii fișierului „{_cutIn}”; restul lui nu a fost citit." : "."));
            if (_broken.Count > 0)
                said.Add((_broken.Count == 1 ? "Un fișier nu a putut fi citit până la capăt: " : $"{RoText.Count(_broken.Count, "fișier", "fișiere")} nu au putut fi citite până la capăt: ")
                    + Some(_broken.Select(b => $"{b.Name} ({(b.Kept == 0 ? "nu s-a putut păstra nimic din el" : "s-au păstrat primele " + RoText.Count(b.Kept, "înregistrare", "înregistrări"))})").ToList()) + ".");
            if (_refused.Count > 0)
                said.Add((_refused.Count == 1 ? "Un fișier a fost respins și nu a fost citit: " : $"{RoText.Count(_refused.Count, "fișier", "fișiere")} au fost respinse și nu au fost citite: ") + Some(_refused) + ".");
            if (_inPart.Count > 0)
                said.Add((_inPart.Count == 1 ? "Un fișier a fost citit numai în parte: " : $"{RoText.Count(_inPart.Count, "fișier", "fișiere")} au fost citite numai în parte: ") + Some(_inPart) + ".");
            if (_empty.Count > 0)
                said.Add((_empty.Count == 1 ? "Într-un fișier nu s-a recunoscut niciun rând, deci nimic din el nu este în pagini: " : $"În {RoText.Count(_empty.Count, "fișier", "fișiere")} nu s-a recunoscut niciun rând, deci nimic din ele nu este în pagini: ") + Some(_empty) + ".");
            if (_notRead.Count > 0)
                said.Add((_notRead.Count == 1 ? "Un fișier nu a fost citit deloc: " : $"{RoText.Count(_notRead.Count, "fișier", "fișiere")} nu au fost citite deloc: ") + Some(_notRead) + ".");
            if (said.Count == 0) return "";
            return string.Join(" ", said) + $" Paginile, alertele și rapoartele arată numai ce s-a citit{(IsPartial ? " până atunci" : "")}: {RoText.Count(events, "eveniment", "evenimente")} și {RoText.Count(registry, "artefact", "artefacte")} de registru.";
        }
    }
}
