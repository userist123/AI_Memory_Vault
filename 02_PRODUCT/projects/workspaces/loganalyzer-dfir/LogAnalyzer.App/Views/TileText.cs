namespace LogAnalyzer.UI.Views
{
    /// <summary>The number on a tile: a count that was not read is never shown as 0.</summary>
    public static class TileText
    {
        public const string NotRead = "—";
        public static string Count(int value, bool read) => read ? value.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("ro-RO")) : NotRead;
    }
}
