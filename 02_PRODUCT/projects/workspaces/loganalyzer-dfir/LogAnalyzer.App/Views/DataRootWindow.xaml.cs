using System;
using System.Windows;
using LogAnalyzer.Dfir.IO;

namespace LogAnalyzer.UI.Views
{
    /// <summary>Asks before anything is read from a data folder that holds content of an untrusted account or a link. Closing is the default.</summary>
    public partial class DataRootWindow : Window
    {
        public DataRootWindow(DataRootQuestion question, Func<string, string> accountName)
        {
            InitializeComponent();
            Intro.Text = "În folderul de date al aplicației (" + question.Root + ") există conținut pus de un cont care nu este Administrators sau SYSTEM, ori legături. " +
                         "Din acest folder se citesc profilul, persoanele autorizate, registrele și uneltele; aplicația nu a citit încă nimic din el. " +
                         (question.CanTakeOver
                             ? "Preluați folderul doar după ce ați deschis și verificat fiecare element din listă."
                             : "O legătură nu poate fi preluată: ștergeți-o de mână, apoi porniți din nou aplicația.") +
                         (question.Failure.Length > 0 ? " Preluarea anterioară nu a reușit: " + question.Failure : "");
            Items.Text = Services.DataRootStartup.Describe(question, accountName);
            TakeOverButton.IsEnabled = question.CanTakeOver;
        }

        private void OnClose(object sender, RoutedEventArgs e) => DialogResult = false;

        private void OnTakeOver(object sender, RoutedEventArgs e) => DialogResult = true;
    }
}
