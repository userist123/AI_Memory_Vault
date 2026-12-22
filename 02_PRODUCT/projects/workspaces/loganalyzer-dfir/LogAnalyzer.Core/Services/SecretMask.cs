namespace LogAnalyzer.Core.Services
{
    /// <summary>The name this class had here; the mask itself is <see cref="LogAnalyzer.Dfir.Privacy.SecretMask"/>, one for the live alerts, the investigations and their outputs.</summary>
    internal static class SecretMask
    {
        public static string Apply(string text) => LogAnalyzer.Dfir.Privacy.SecretMask.Apply(text);
    }
}
