using System;
using System.Globalization;
using System.Windows.Data;
using LogAnalyzer.Dfir.Analysis;

namespace LogAnalyzer.UI.Views
{
    /// <summary>The reason of an anti-forensics check, with the plain sentence of what happened in front when the check has one.</summary>
    public sealed class AntiForensicReasonConverter : IValueConverter
    {
        public static AntiForensicReasonConverter Instance { get; } = new();

        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is AntiForensicCheck c ? LogAnalyzer.Dfir.Language.ReportText.InPlace(c.Plain.Length == 0 ? c.Reason : $"{c.Plain} {c.Reason}") : "";

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }
}
