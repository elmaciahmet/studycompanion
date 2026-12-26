using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using StudyCompanion.Helpers;
using StudyCompanion.Models;
using StudyCompanion.Services;

namespace StudyCompanion.Views
{
    public sealed partial class WebmailView : UserControl
    {
        public event Action<string, string>? OpenUrlRequested;

        private TuSyncCoordinator? _coordinator;

        public WebmailView()
        {
            InitializeComponent();
        }

        public void Initialize(TuSyncCoordinator coordinator) => _coordinator = coordinator;

        public void Render(TuDashboardData data, string searchQuery)
        {
            TxtInboxHeader.Text = $"Posteingang ({data.UnreadMailCount} ungelesen)";
            PnlMailList.Children.Clear();

            var mails = data.Mails
                .Where(m => string.IsNullOrWhiteSpace(searchQuery) ||
                            HtmlParsingHelper.ContainsAny($"{m.Subject} {m.From}", searchQuery))
                .ToList();

            if (mails.Count == 0)
            {
                PnlMailList.Children.Add(UiFactory.CreateEmptyText(
                    data.WebmailConnected
                        ? "Dein Posteingang ist leer."
                        : "TU-Webmail (IMAP) ist nicht verbunden. Stelle sicher, dass Benutzername und Passwort gespeichert sind."));
                return;
            }

            foreach (MailSummary mail in mails)
            {
                Button btn = new()
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Background = UiFactory.CreateBrush("#22252E"),
                    BorderBrush = UiFactory.CreateBrush(mail.IsUnread ? "#C50E1F" : "#303440"),
                    BorderThickness = new Thickness(mail.IsUnread ? 2 : 1, 1, 1, 1),
                    Padding = new Thickness(10, 8, 10, 8),
                    Content = new StackPanel
                    {
                        Spacing = 2,
                        Children =
                        {
                            UiFactory.CreateBoldText($"{(mail.IsUnread ? "● " : "")}{mail.Subject}", 13),
                            UiFactory.CreateCaptionText($"{mail.From} • {mail.DateText}")
                        }
                    }
                };
                btn.Click += async (_, _) => await OpenMailAsync(mail);
                PnlMailList.Children.Add(btn);
            }
        }

        public async Task OpenMailAsync(MailSummary mail)
        {
            TxtSubject.Text = mail.Subject;
            TxtFrom.Text = $"Von: {mail.From}" + (string.IsNullOrWhiteSpace(mail.To) ? "" : $"\nAn: {mail.To}");
            TxtDate.Text = mail.DateText;

            if (mail.HasFullBody)
            {
                ShowBody(mail.FullBody);
                return;
            }

            if (_coordinator is null) return;
            SetLoading(true, "Nachricht wird per IMAP geladen…");
            try
            {
                string body = await _coordinator.FetchMailBodyAsync(mail.Uid);
                mail.FullBody = body;
                mail.HasFullBody = true;
                ShowBody(body);
            }
            catch (Exception ex)
            {
                SetLoading(false, $"Fehler: {ex.Message}");
            }
        }

        private void ShowBody(string body)
        {
            PnlState.Visibility = Visibility.Collapsed;
            ScrlBody.Visibility = Visibility.Visible;
            TxtBody.Text = body;
        }

        private void SetLoading(bool loading, string text)
        {
            ScrlBody.Visibility = Visibility.Collapsed;
            PnlState.Visibility = Visibility.Visible;
            PrgLoading.IsActive = loading;
            PrgLoading.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
            TxtState.Text = text;
        }

        private void BtnOpenBrowser_Click(object sender, RoutedEventArgs e) =>
            OpenUrlRequested?.Invoke("https://webmail.tu-berlin.de/", "TU-Webmail");
    }
}

