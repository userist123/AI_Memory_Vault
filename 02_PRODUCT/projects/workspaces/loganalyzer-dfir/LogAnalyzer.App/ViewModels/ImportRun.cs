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
        private readonly List<string> _notRead = [];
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
        public bool EndsHere(long taken = 0, long announced = 0)
        {
            if (_stopped) { _cutIn = _file; return true; }
            var now = _clock();
            if (taken == 0 || now - _shown < ShowEvery) return false;
            _shown = now;
            double share = announced > 0 ? Math.Min(1, (double)taken / announced) : 0;
            _show(Percent(share), $"Se citește {_file}: " + (announced > 0
                ? $"{RoText.Number(taken)} din circa {RoText.Count(announced, "eveniment", "evenimente")} ({(int)(share * 100)}%)"
                : RoText.Count(taken, "eveniment", "evenimente")));
            return false;
        }

        private double Percent(double shareOfFile) => _all <= 0 ? From : From + (To - From) * Math.Min(1, (_before + _size * shareOfFile) / _all);

        private static long SizeOf(string file)
        {
            try { return new FileInfo(file).Length; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return 0; }
        }

        private const int NamesSaid = 10;

        /// <summary>What a stopped import left out and what is on the pages; "" when everything was read.</summary>
        public string Partial(int events, int registry)
        {
            if (!IsPartial) return "";
            var said = "Importul a fost oprit de operator" + (_cutIn.Length > 0 ? $" în timpul citirii fișierului „{_cutIn}”; restul lui nu a fost citit." : ".");
            if (_notRead.Count > 0)
                said += (_notRead.Count == 1 ? " Un fișier nu a fost citit deloc: " : $" {RoText.Count(_notRead.Count, "fișier", "fișiere")} nu au fost citite deloc: ")
                    + string.Join("; ", _notRead.Take(NamesSaid)) + (_notRead.Count > NamesSaid ? $"; și încă {_notRead.Count - NamesSaid}." : ".");
            return said + $" Paginile, alertele și rapoartele arată numai ce s-a citit până atunci: {RoText.Count(events, "eveniment", "evenimente")} și {RoText.Count(registry, "artefact", "artefacte")} de registru.";
        }
    }
}
