using System;
using System.Globalization;
using System.Windows.Data;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Presentation;

namespace LogAnalyzer.UI.Views
{
    /// <summary>The severity of a row that already holds it in Romanian („Ridicată”), with the sign the other tables show („▲ Ridicată”): by that text the shared cell style colours it.</summary>
    public sealed class SeverityWordConverter : IValueConverter
    {
        public static readonly SeverityWordConverter Instance = new();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var word = (value as string ?? "").Trim();
            foreach (var severity in Enum.GetValues<Severity>())
                if (SeverityLabels.Romanian(severity).Equals(word, StringComparison.OrdinalIgnoreCase)) return $"{SeverityLabels.Icon(severity)} {SeverityLabels.Romanian(severity)}";
            return SeverityTextConverter.Instance.Convert(value!, targetType, parameter, culture);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }
}
