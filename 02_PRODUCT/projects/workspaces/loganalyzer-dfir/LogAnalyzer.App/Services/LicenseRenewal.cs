using System;

namespace LogAnalyzer.UI.Services
{
    /// <summary>
    /// What happens after a new licence was saved while the application runs: the user chooses. „Da” closes the main window on its normal closing path
    /// (never a forced shutdown that would skip the close checks); „Nu” leaves the application open.
    /// </summary>
    public static class LicenseRenewal
    {
        public const string Title = "Licență reînnoită";
        public const string Question = "Licența nouă a fost salvată. Paginile și drepturile noi apar după repornire. Închideți aplicația acum?";

        public static void AfterActivation(Func<string, string, bool> ask, Action closeMainWindow)
        {
            if (ask(Question, Title)) closeMainWindow();
        }
    }
}
