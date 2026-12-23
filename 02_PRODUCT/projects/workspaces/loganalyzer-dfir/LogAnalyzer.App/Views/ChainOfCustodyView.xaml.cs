using System;
using System.Globalization;
using System.Windows.Controls;
using System.Windows.Data;

namespace LogAnalyzer.UI.Views
{
    public partial class ChainOfCustodyView : UserControl
    {
        public ChainOfCustodyView()
        {
            InitializeComponent();
        }
    }

    /// <summary>
    /// The names the program writes in the custody log (its parts, its own files), said in words on the page. Only the page changes:
    /// the log and its hash chain keep what was written, and the cell's tooltip shows it.
    /// </summary>
    public sealed class CustodyWords : IValueConverter
    {
        public static CustodyWords Instance { get; } = new();

        private static readonly (string Written, string Said)[] Names =
        [
            ("Exports/vault_proposals.jsonl", "propunerile pentru memorie"),
            ("Exports/vault_refused.json", "propunerile pentru memorie refuzate"),
            ("vault_proposals.jsonl", "propunerile pentru memorie"),
            ("vault_refused.json", "propunerile pentru memorie refuzate"),
            ("schema_manifest.json", "lista versiunilor de format"),
            ("Analysis/dependencies.json", "legăturile dintre constatări și probe"),
            ("InvestigationPipeline", "analiza cazului"),
            ("DependencyIndex", "indexul dependențelor"),
            ("VaultExport", "exportul pentru memorie"),
            ("depends=", "depinde de probele: "),
        ];

        public static string Of(string written)
        {
            if (written == "CASE") return "tot cazul";
            foreach (var (name, said) in Names) written = written.Replace(name, said, StringComparison.Ordinal);
            return written;
        }

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => Of(value as string ?? "");
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }
}
