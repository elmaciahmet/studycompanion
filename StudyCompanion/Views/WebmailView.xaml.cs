using System;
using System.Collections.Generic;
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
        public event Action<string, string, ExternalLinkMode?>? OpenExternalLinkRequested;
        public event Action? DetailStateChanged;

        private TuSyncCoordinator? _coordinator;
        private bool _isCompact;
        private bool _showingDetailInCompact;

        public bool IsMobileDetailOpen => _isCompact && _showingDetailInCompact;

        public WebmailView()
        {
            InitializeComponent();
            WebmailSplitHost.Content = UiFactory.CreateExternalLinkSplitButton(
                "Webmail öffnen",
                "https://webmail.tu-berlin.de/",
                "TU-Webmail",
                (u, t, m) => OpenExternalLinkRequested?.Invoke(u, t, m));
        }

        public void Initialize(TuSyncCoordinator coordinator) => _coordinator = coordinator;

        public bool TryCloseMobileDetail()
        {
            if (!_isCompact || !_showingDetailInCompact)
            {
                return false;
            }

            _showingDetailInCompact = false;
            ApplyResponsiveLayout();
            DetailStateChanged?.Invoke();
            return true;
        }

        public void Render(TuDashboardData data, string searchQuery)
        {
            TxtSubtitle.Text = data.UnreadMailCount > 0
                ? $"{data.UnreadMailCount} ungelesen"
                : "Posteingang";

            PnlMailList.Children.Clear();
            var mails = data.Mails
                .Where(m => string.IsNullOrWhiteSpace(searchQuery) ||
                            HtmlParsingHelper.ContainsAny($"{m.Subject} {m.From}", searchQuery))
                .ToList();

            if (mails.Count == 0)
            {
                string msg = data.WebmailConnected
                    ? "Dein Posteingang ist leer."
                    : "TU-Webmail (IMAP) ist nicht verbunden. Prüfe deine Anmeldung in den Einstellungen.";
                PnlMailList.Children.Add(UiFactory.CreateListCard(
                    new UIElement[] { UiFactory.CreateEmptyText(msg) }));
                return;
            }

            List<UIElement> rows = new();
            foreach (MailSummary mail in mails)
            {
                Grid row = new() { ColumnSpacing = 10 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                if (mail.IsUnread)
                {
                    Border dot = new() { Style = UiFactory.GetStyle("UnreadDotBorderStyle") };
                    Grid.SetColumn(dot, 0);
                    row.Children.Add(dot);
                }

                StackPanel text = new() { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                text.Children.Add(UiFactory.CreateBoldText(mail.Subject, 13));
                text.Children.Add(UiFactory.CreateCaptionText(mail.From));
                Grid.SetColumn(text, 1);
                row.Children.Add(text);

                TextBlock dateTxt = UiFactory.CreateCaptionText(mail.DateText);
                dateTxt.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(dateTxt, 2);
                row.Children.Add(dateTxt);

                Button btn = new()
                {
                    Style = UiFactory.GetStyle("ListRowButtonStyle"),
                    Content = row
                };
                btn.Click += async (_, _) => await OpenMailAsync(mail);
                rows.Add(btn);
            }

            PnlMailList.Children.Add(UiFactory.CreateListCard(rows));
        }

        public async Task OpenMailAsync(MailSummary mail)
        {
            if (_isCompact)
            {
                _showingDetailInCompact = true;
                ApplyResponsiveLayout();
                DetailStateChanged?.Invoke();
            }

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

        private void Root_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            bool compact = e.NewSize.Width < 700;
            if (compact == _isCompact)
            {
                return;
            }

            _isCompact = compact;
            if (!_isCompact)
            {
                _showingDetailInCompact = false;
            }

            ApplyResponsiveLayout();
            DetailStateChanged?.Invoke();
        }

        private void ApplyResponsiveLayout()
        {
            if (_isCompact)
            {
                SplitGrid.ColumnSpacing = 0;
                if (_showingDetailInCompact)
                {
                    ColList.Width = new GridLength(0);
                    ColDetail.Width = new GridLength(1, GridUnitType.Star);
                    ScrlList.Visibility = Visibility.Collapsed;
                    BdrDetail.Visibility = Visibility.Visible;
                    BtnBackToList.Visibility = Visibility.Visible;
                }
                else
                {
                    ColList.Width = new GridLength(1, GridUnitType.Star);
                    ColDetail.Width = new GridLength(0);
                    ScrlList.Visibility = Visibility.Visible;
                    BdrDetail.Visibility = Visibility.Collapsed;
                    BtnBackToList.Visibility = Visibility.Collapsed;
                }
            }
            else
            {
                SplitGrid.ColumnSpacing = 22;
                ColList.Width = new GridLength(2, GridUnitType.Star);
                ColDetail.Width = new GridLength(3, GridUnitType.Star);
                ScrlList.Visibility = Visibility.Visible;
                BdrDetail.Visibility = Visibility.Visible;
                BtnBackToList.Visibility = Visibility.Collapsed;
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

        private void BtnBackToList_Click(object sender, RoutedEventArgs e) => TryCloseMobileDetail();
    }
}
