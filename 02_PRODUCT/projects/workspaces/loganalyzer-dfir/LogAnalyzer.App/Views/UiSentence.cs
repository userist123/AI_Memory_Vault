using System.Globalization;
using System.Linq;

namespace LogAnalyzer.UI.Views
{
    /// <summary>
    /// A message written as a fragment by a lower layer ("magazinul de certificate nu poate fi citit…") starts with a capital where it is shown. A first word
    /// that is a name or an identifier (it holds a dot, a digit, a backslash …) is left as written.
    /// </summary>
    public static class UiSentence
    {
        public static string Start(string? message)
        {
            if (string.IsNullOrEmpty(message)) return "";
            var first = message.TakeWhile(c => !char.IsWhiteSpace(c)).ToArray();
            if (!char.IsLower(message[0]) || !first.All(c => char.IsLetter(c) || c is '-' or ',' or ':')) return message;
            return char.ToUpper(message[0], CultureInfo.GetCultureInfo("ro-RO")) + message[1..];
        }
    }
}
