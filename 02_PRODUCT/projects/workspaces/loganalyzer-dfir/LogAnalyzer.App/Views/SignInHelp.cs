namespace LogAnalyzer.UI.Views
{
    /// <summary>What the sign-in window says to a person who cannot get in (tester T1, 22.12.2026); apart from the window, so it can be tested.</summary>
    public static class SignInHelp
    {
        /// <summary>Why the buttons are grey; empty when they are not.</summary>
        public static string NoticeReason(bool buttonsActive) => buttonsActive ? ""
            : "Butonul devine activ după ce bifați „Am citit și accept condițiile de utilizare”, în partea de sus a ferestrei.";

        /// <summary>What to do about a forgotten password. It gives nothing to a stranger: the procedure asks for a Windows administrator and stays in the audit.</summary>
        public const string ForgottenPassword =
            "Parolă uitată: aplicația nu o poate afla. Un administrator Windows al stației urmează „Parola administratorului principal a fost uitată” din Ghidul de instalare și activare.";
    }
}
