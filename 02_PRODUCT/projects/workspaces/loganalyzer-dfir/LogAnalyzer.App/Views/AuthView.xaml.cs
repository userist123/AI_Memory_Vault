using System.Windows;
using System.Windows.Controls;
using LogAnalyzer.UI.ViewModels;

namespace LogAnalyzer.UI.Views
{
    public partial class AuthView : UserControl
    {
        public AuthView()
        {
            InitializeComponent();
            // the users register is filled in on its own page: what is missing from it is read again each time this page is opened (T6-15)
            IsVisibleChanged += (_, e) => { if (e.NewValue is true) (DataContext as AuthViewModel)?.ReadRegisterGap(); };
        }

        private void ChangePassword_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not AuthViewModel vm) return;
            vm.ChangePassword(CurrentPw.Password, NewPw.Password, ConfirmPw.Password);
            CurrentPw.Clear(); NewPw.Clear(); ConfirmPw.Clear();
        }
    }
}
