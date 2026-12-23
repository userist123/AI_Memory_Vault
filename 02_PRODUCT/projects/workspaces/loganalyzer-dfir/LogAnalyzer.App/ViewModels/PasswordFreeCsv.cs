using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Privacy;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// The rows of a table on their way to a file: a password written in a command („net use … /user:x parola”) or held by the registry value „DefaultPassword” is not written, in its place is
    /// „•••”. Every cell is read back as the text it holds and made again by <see cref="MainViewModel.CsvCell"/>; a cell without a password is written as it came.
    /// </summary>
    internal sealed class PasswordFreeCsv(TextWriter inner) : TextWriter
    {
        /// <summary>Said by the file itself.</summary>
        public const string Notice = SecretMask.Notice;

        private int _name = -1, _content = -1;   // the columns of a registry value, told by the header

        public override Encoding Encoding => inner.Encoding;
        public override void Write(char value) => inner.Write(value);
        public override void WriteLine(char[]? buffer) => WriteLine(new string(buffer ?? []));

        public override void WriteLine(string? value) => inner.WriteLine(Protect(value ?? ""));

        /// <summary>The line as it may be written; without a password in it, the same line.</summary>
        private string Protect(string line)
        {
            var (cells, separators) = Split(line);
            if (cells.IndexOf("Nume valoare") is >= 0 and var name && cells.IndexOf("Date valoare") is >= 0 and var content) (_name, _content) = (name, content);
            else
                for (int i = 0; i < cells.Count; i++)
                {
                    var text = Text(cells[i]);
                    var shown = i == _content && _name < cells.Count && text.Length > 0 && SecretMask.IsSecretName(Text(cells[_name])) ? SecretMask.Hidden : SecretMask.Apply(text);
                    if (shown != text) cells[i] = MainViewModel.CsvCell(shown);
                }
            return string.Concat(cells.Select((c, i) => i < separators.Count ? c + separators[i] : c));
        }

        /// <summary>The cells as they are written; „,” and „;” end a cell when they are not between quotation marks (a cell that holds one is always quoted).</summary>
        private static (List<string> Cells, List<char> Separators) Split(string line)
        {
            var cells = new List<string>();
            var separators = new List<char>();
            bool quoted = false;
            int from = 0;
            for (int i = 0; i < line.Length; i++)
            {
                if (line[i] == '"') quoted = !quoted;
                else if (!quoted && line[i] is ',' or ';') { cells.Add(line[from..i]); separators.Add(line[i]); from = i + 1; }
            }
            cells.Add(line[from..]);
            return (cells, separators);
        }

        // the sign put before „=”, „+”, „-” and „@” against formulas would hide the option „-p” from the search
        private static readonly Regex Neutralised = new(@"(^|[;\t] *)'(?=[=+\-@])", RegexOptions.CultureInvariant);

        private static string Text(string cell) =>
            Neutralised.Replace(cell.Length >= 2 && cell[0] == '"' && cell[^1] == '"' ? cell[1..^1].Replace("\"\"", "\"") : cell, "$1");
    }
}
