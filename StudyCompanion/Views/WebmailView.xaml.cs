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
                Grid row = new() { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                if (mail.IsUnread)
                {
                    InfoBadge dot = new() { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
                    Grid.SetColumn(dot, 0);
                    row.Children.Add(dot);
                }

                StackPanel text = new() { Spacing = 2 };
                text.Children.Add(UiFactory.CreateBoldText(mail.Subject, 13));
                text.Children.Add(UiFactory.CreateCaptionText($"{mail.From} • {mail.DateText}"));
                Grid.SetColumn(text, 1);
                row.Children.Add(text);

                Button btn = new()
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Background = UiFactory.GetThemeBrush("CardBackgroundFillColorDefaultBrush"),
                    BorderBrush = mail.IsUnread
                        ? UiFactory.GetThemeBrush("AccentFillColorDefaultBrush")
                        : UiFactory.GetThemeBrush("CardStrokeColorDefaultBrush"),
                    BorderThickness = new Thickness(mail.IsUnread ? 2 : 1, 1, 1, 1),
                    Padding = new Thickness(12, 8, 12, 8),
                    Content = row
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

