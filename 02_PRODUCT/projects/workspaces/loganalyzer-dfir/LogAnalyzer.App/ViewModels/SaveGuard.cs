using System;
using System.Collections.Generic;
using System.IO;
using LogAnalyzer.Dfir.Profile;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// The one rule of the editors whose „Salvează” rewrites a whole file (profile, registers, report header, signing settings): a file that is there
    /// but cannot be read is never written over. A locked file is waited for („Reîncarcă”); a damaged one is replaced only after a second „Salvează”,
    /// with a copy of it kept beside it.
    /// </summary>
    internal sealed class SaveGuard
    {
        /// <summary>Paths whose last load failed: what is on the screen did not come from them.</summary>
        private readonly HashSet<string> _unread = new(StringComparer.OrdinalIgnoreCase);
        private string _confirm = "";

        /// <summary>Why a file that is there cannot be read; null = it was read, or there is no file.</summary>
        public static string? Problem(string path, Func<string, bool> parses)
        {
            // no File.Exists first: it answers "no" also for a file that may not be looked at
            try { return parses(File.ReadAllText(path)) ? null : ReadFailure.Damaged; }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ReadFailure.Reason(ex); }
        }

        public void Loaded(string path, bool ok)
        {
            if (ok) _unread.Remove(path); else _unread.Add(path);
            _confirm = "";
        }

        /// <summary>
        /// Null = the file may be written; <paramref name="kept"/> then says where the damaged file was copied ("" = none). Otherwise the sentence
        /// for the operator, and nothing may be written. <paramref name="again"/> and <paramref name="save"/> name the buttons of the page that shows the sentence:
        /// a page with other buttons says its own.
        /// </summary>
        public string? Refusal(string path, string? problem, out string kept, string again = "apăsați „Reîncarcă”", string save = "Salvează")
        {
            kept = "";
            if (problem is null)
            {
                if (_unread.Contains(path) && File.Exists(path))
                    return $"Nu s-a salvat nimic: {path} poate fi citit acum, dar ce este pe ecran nu provine din el. {char.ToUpperInvariant(again[0])}{again[1..]}, apoi faceți modificările și salvați.";
                _unread.Remove(path);
                return null;
            }
            if (problem != ReadFailure.Damaged)
                return $"Nu s-a salvat nimic: {path} există, dar nu poate fi citit ({problem}). Închideți programul care îl ține deschis sau corectați drepturile, apoi {again}.";
            if (!string.Equals(_confirm, path, StringComparison.OrdinalIgnoreCase))
            {
                _confirm = path;
                return $"Nu s-a salvat nimic: {path} există, dar {problem}. Dacă vreți să îl înlocuiți cu ce este pe ecran, apăsați din nou „{save}”: o copie a fișierului deteriorat se păstrează lângă el.";
            }
            try
            {
                var copy = $"{path}.deteriorat-{DateTime.Now:yyyyMMdd-HHmmss-fff}";
                File.Copy(path, copy, overwrite: false);
                kept = " Fișierul deteriorat a fost păstrat ca " + copy + ".";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return $"Nu s-a salvat nimic: copia fișierului deteriorat nu a putut fi făcută ({ErrorText.Of(ex).TrimEnd('.')}).";
            }
            _confirm = "";
            _unread.Remove(path);
            return null;
        }
    }
}
