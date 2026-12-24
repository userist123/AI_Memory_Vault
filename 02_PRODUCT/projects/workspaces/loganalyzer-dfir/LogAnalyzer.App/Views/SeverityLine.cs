using System;
using System.Globalization;
using System.Windows.Data;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.UI.Views
{
    /// <summary>
    /// A line „RIDICATĂ · ce s-a întâmplat” in two parts, so the severity can be shown with its badge. Parameter „level”: the name of the severity
    /// ("" for a line that has none); without it, the rest of the line. A line without a severity in front is left whole.
    /// </summary>
    public sealed class SeverityLineConverter : IValueConverter
    {
        public static SeverityLineConverter Instance { get; } = new();

        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            var line = value as string ?? "";
            foreach (var severity in Enum.GetValues<Severity>())
            {
                var start = RoLabels.Severity(severity) + " · ";
                if (line.StartsWith(start, StringComparison.Ordinal))
                    return parameter is "level" ? severity.ToString() : line[start.Length..];
            }
            return parameter is "level" ? "" : line;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }
}
