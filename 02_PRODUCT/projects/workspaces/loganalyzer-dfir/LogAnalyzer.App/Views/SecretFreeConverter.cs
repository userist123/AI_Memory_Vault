using System;
using System.Globalization;
using System.Windows.Data;

namespace LogAnalyzer.UI.Views
{
    /// <summary>
    /// The summary of an event on the screen, without the passwords of the command in it (<see cref="LogAnalyzer.Dfir.Privacy.SecretMask"/>). The row keeps the original: the filter, the
    /// rules and the hashes read that one.
    /// </summary>
    public sealed class SecretFreeConverter : IValueConverter
    {
        public static readonly SecretFreeConverter Instance = new();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => LogAnalyzer.Dfir.Privacy.SecretMask.Apply(value?.ToString());

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }
}
