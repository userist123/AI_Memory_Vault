using System;
using System.IO;
using System.Windows;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.UI.ViewModels;

namespace LogAnalyzer.UI.Views
{
    /// <summary>„Despre și licență”: what <see cref="AboutViewModel"/> states, the renewal of the licence at any time and the third-party notices.</summary>
    public partial class AboutWindow : Window
    {
        private readonly AboutViewModel _viewModel;
        private readonly Action<Window> _renew;

        public AboutWindow(AboutViewModel viewModel, Action<Window> renew)
        {
            InitializeComponent();
            DataContext = _viewModel = viewModel;
            _renew = renew;
        }

        private void Renew_Click(object sender, RoutedEventArgs e) => _renew(this);

        private void CopyHwid_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText(_viewModel.HardwareId);
                TxtStatus.Text = "Hardware ID-ul a fost copiat.";
            }
            catch (System.Runtime.InteropServices.COMException) { TxtStatus.Text = "Hardware ID-ul nu a putut fi copiat: memoria temporară este folosită de alt program. Încercați din nou."; }
        }

        private void Guide_Click(object sender, RoutedEventArgs e) =>
            TxtStatus.Text = LogAnalyzer.UI.Services.ProductGuide.Open() ?? "Am cerut Windows să deschidă ghidul.";

        private void Notices_Click(object sender, RoutedEventArgs e)
        {
            if (_viewModel.NoticesPath is not { } path) return;
            try
            {
                TxtNotices.Text = File.ReadAllText(path);
                TxtNotices.Visibility = Visibility.Visible;
                TxtNotices.BringIntoView();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { TxtStatus.Text = "Fișierul nu a putut fi citit: " + ErrorText.Of(ex); }
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();
    }
}
