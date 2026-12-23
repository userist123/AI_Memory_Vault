using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Infrastructure.Parsers
{
    /// <summary>What happened to one CSV file: what kind of table it was, how many rows were read and why the others were not.</summary>
    public sealed class CsvImportReport
    {
        /// <summary>The kind of table recognised by its header; empty when the file was refused.</summary>
        public string Kind { get; internal set; } = "";
        /// <summary>Why nothing (or nothing more) was read from the file; null when the file was read to its end.</summary>
        public string? Refusal { get; internal set; }
        /// <summary>True when the file was refused because no known table has its columns: <see cref="KnownTables"/> then says what is expected, once for all such files.</summary>
        public bool UnknownColumns { get; internal set; }
        /// <summary>The tables that can be read, with the columns each needs.</summary>
        public static string KnownTables { get; } = "Se așteaptă coloanele unuia dintre tabelele: "
            + string.Join("; ", CsvKind.All.Select(k => $"{k.Name} ({k.Expected})")) + ".";
        /// <summary>The names alone, for a window that must stay short.</summary>
        public static string KnownTableNames { get; } = string.Join(", ", CsvKind.All.Select(k => k.Name));
        /// <summary>How the refusal of a file with unknown columns begins.</summary>
        public const string ColumnsNotKnown = "nu recunosc coloanele";
        /// <summary>The page that reads a file this import does not; null = none is known.</summary>
        public static string? PageThatReads(string file)
        {
            string name = System.IO.Path.GetFileName(file).ToLowerInvariant(), ext = System.IO.Path.GetExtension(name);
            bool read = ext == ".csv" ? name.Contains("usn")
                : ext is ".pf" or ".lnk" or ".pcap" or ".pcapng" or ".hve" or ".hiv" or ".sqlite" || name is "system" or "software" or "sam" or "security" or "hosts" or "history" or "srudb.dat";
            return read ? "Îl citește „Investigație completă (caz)”" : null;
        }
        /// <summary>Said of the timeline.csv of a case: it is read by opening the case, not by an import.</summary>
        public const string CaseTimeline = "acest fișier este cronologia unui caz: deschideți cazul cu «Deschide un caz»";
        public long Read { get; internal set; }
        /// <summary>Rows cut off, too long, or with a quote that never closes.</summary>
        public long Cut { get; internal set; }
        /// <summary>Rows with another number of cells than the header.</summary>
        public long Misaligned { get; internal set; }
        /// <summary>Rows of an event table whose time could not be read.</summary>
        public long BadTime { get; internal set; }
        /// <summary>Rows with nothing to show in the columns that are read.</summary>
        public long NothingToShow { get; internal set; }
        public long LeftOut => Cut + Misaligned + BadTime + NothingToShow;
        /// <summary>Things true about the rows that were read, e.g. that their times carry no time zone.</summary>
        public List<string> Notes { get; } = [];

        /// <summary>The sentence for a person when the file was not used in full; null when every row was read.</summary>
        public string? Problem(string fileName)
        {
            var reasons = new List<string>();
            if (Cut > 0) reasons.Add($"tăiate, prea lungi sau cu ghilimele neînchise: {RoText.Number(Cut)}");
            if (Misaligned > 0) reasons.Add($"cu alt număr de celule decât antetul: {RoText.Number(Misaligned)}");
            if (BadTime > 0) reasons.Add($"cu o oră care nu poate fi citită: {RoText.Number(BadTime)}");
            if (NothingToShow > 0) reasons.Add($"fără nimic în coloanele citite: {RoText.Number(NothingToShow)}");
            var left = LeftOut == 0 ? null : $"{RoText.Count(LeftOut, "rând lăsat", "rânduri lăsate")} deoparte ({string.Join("; ", reasons)})";

            string? said = Refusal
                ?? (Read == 0 ? (left is null ? "fișierul are numai antetul, niciun rând" : "niciun rând citit: " + left)
                    : left is null ? null : $"{RoText.Count(Read, "rând citit", "rânduri citite")}, {left}");
            if (said is null) return null;
            if (Refusal is not null && left is not null) said += $". {left}";
            return $"{fileName} (CSV): {said.TrimEnd('.')}.";
        }
    }
}
