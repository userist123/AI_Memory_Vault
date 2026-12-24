using System;
using System.Windows;
using LogAnalyzer.Dfir.IO;

namespace LogAnalyzer.UI.Views
{
    /// <summary>Asks before anything is used from a data folder that holds content of an untrusted account or a link. Closing is the default.</summary>
    public partial class DataRootWindow : Window
    {
        public DataRootWindow(DataRootQuestion question, Func<string, string> accountName)
        {
            InitializeComponent();
            Intro.Text = Services.DataRootStartup.Intro(question);
            Items.Text = Services.DataRootStartup.Describe(question, accountName);
            TakeOverButton.IsEnabled = question.CanTakeOver;
        }

        private void OnClose(object sender, RoutedEventArgs e) => DialogResult = false;

        private void OnTakeOver(object sender, RoutedEventArgs e) => DialogResult = true;
    }
}
