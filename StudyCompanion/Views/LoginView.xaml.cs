using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using StudyCompanion.Models;

namespace StudyCompanion.Views
{
    public sealed partial class LoginView : UserControl
    {
        public event Action<UserCredentials>? DirectLoginRequested;
        public event Action<UserCredentials>? WebViewLoginRequested;

        public LoginView()
        {
            InitializeComponent();
        }

        public void SetLogo(BitmapImage? logo)
        {
            if (logo is null)
            {
                ImgLogo.Visibility = Visibility.Collapsed;
                PnlLogoFallback.Visibility = Visibility.Visible;
                return;
            }

            ImgLogo.Source = logo;
            ImgLogo.Visibility = Visibility.Visible;
            PnlLogoFallback.Visibility = Visibility.Collapsed;
        }

        public void SetBusy(bool busy, string message)
        {
            PrgBusy.IsActive = busy;
            PrgBusy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            TxtBusyMessage.Text = message;
            BtnLoginDirect.IsEnabled = !busy;
            BtnLoginWebView.IsEnabled = !busy;
        }

        public void ShowStatus(InfoBarSeverity severity, string title, string message)
        {
            InfStatus.Severity = severity;
            InfStatus.Title = title;
            InfStatus.Message = message;
            InfStatus.IsOpen = true;
        }

        public void HideStatus() => InfStatus.IsOpen = false;

        public void PrefillUsername(string username) => TxtUsername.Text = username;

        public void ClearSensitiveFields()
        {
            TxtUsername.Text = string.Empty;
            PwdPassword.Password = string.Empty;
        }

        public void ClearPassword() => PwdPassword.Password = string.Empty;

        private UserCredentials BuildDraft() => new()
        {
            Username = TxtUsername.Text.Trim(),
            Password = PwdPassword.Password,
            RememberCredentials = ChkRememberMe.IsChecked ?? true,
            AutoSyncEnabled = true
        };

        private void Input_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.Enter && BtnLoginDirect.IsEnabled)
            {
                e.Handled = true;
                DirectLoginRequested?.Invoke(BuildDraft());
            }
        }

        private void BtnLoginDirect_Click(object sender, RoutedEventArgs e) => DirectLoginRequested?.Invoke(BuildDraft());

        private void BtnLoginWebView_Click(object sender, RoutedEventArgs e) => WebViewLoginRequested?.Invoke(BuildDraft());
    }
}

