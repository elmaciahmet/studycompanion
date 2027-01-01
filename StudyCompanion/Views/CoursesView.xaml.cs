using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using StudyCompanion.Helpers;
using StudyCompanion.Models;
using StudyCompanion.Services;
using Windows.Storage;

namespace StudyCompanion.Views
{
    public sealed partial class CoursesView : UserControl
    {
        private const string AllFilesKey = "__ALL_FILES__";

        public event Action<string, string, ExternalLinkMode?>? OpenExternalLinkRequested;
        public event Action? ViewerStateChanged;

        private TuSyncCoordinator? _coordinator;
        private TuDashboardData _data = new();
        private string _searchQuery = string.Empty;
        private string _selectedKey = AllFilesKey;
        private bool _hasInitialSelection;
        private bool _isCompact;
        private bool _suppressComboEvent;

        public void ResetSelection()
        {
            _hasInitialSelection = false;
            _selectedKey = AllFilesKey;
        }

        public bool IsPdfViewerOpen => PdfViewer.Visibility == Visibility.Visible;

        public CoursesView()
        {
            InitializeComponent();
            PdfViewer.CloseRequested += () => TryClosePdfViewer();
            PdfViewer.DocumentUpdated += RenderFilesPane;
            PdfViewer.OpenExternalUriRequested += HandlePdfExternalUri;
        }

        public void SetPdfViewMode(PdfViewMode mode) => PdfViewer.SetViewMode(mode);

        public void Initialize(TuSyncCoordinator coordinator)
        {
            _coordinator = coordinator;
            PdfViewer.Initialize(coordinator);
        }

        public void Render(TuDashboardData data, string searchQuery)
        {
            _data = data;
            _searchQuery = searchQuery;

            int currentCount = data.Courses.Count(c => c.IsCurrentSemester);
            TxtSubtitle.Text = $"{currentCount} Kurse, {data.Documents.Count} Dateien";

            // Default on first open: pick current-semester course with fewest documents (>= 1 preferred)
            if (!_hasInitialSelection ||
                (_selectedKey != AllFilesKey &&
                 !data.Courses.Any(c => c.FullName.Equals(_selectedKey, StringComparison.OrdinalIgnoreCase))))
            {
                Dictionary<string, int> initialCounts = data.Documents
                    .Where(d => !string.IsNullOrWhiteSpace(d.CourseName))
                    .GroupBy(d => d.CourseName, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

                var pool = data.Courses.Where(c => c.IsCurrentSemester).ToList();
                if (pool.Count == 0) pool = data.Courses;

                CourseItem? best = pool
                    .Select(c => new { Course = c, Count = initialCounts.TryGetValue(c.FullName, out int n) ? n : 0 })
                    .OrderBy(x => x.Count == 0 ? 1 : 0)
                    .ThenBy(x => x.Count)
                    .ThenBy(x => x.Course.FullName, StringComparer.CurrentCultureIgnoreCase)
                    .Select(x => x.Course)
                    .FirstOrDefault();

                _selectedKey = best?.FullName ?? AllFilesKey;
                _hasInitialSelection = true;
            }

            RenderCourseSelectors();
            RenderFilesPane();
        }

        public bool TryNavigateBackInViewerOrClose()
        {
            if (PdfViewer.Visibility != Visibility.Visible)
            {
                return false;
            }

            if (PdfViewer.TryJumpHistoryBack())
            {
                return true;
            }

            return TryClosePdfViewer();
        }

        public bool TryNavigateForwardInViewer()
        {
            return PdfViewer.Visibility == Visibility.Visible && PdfViewer.TryJumpHistoryForward();
        }

        public bool TryClosePdfViewer()
        {
            if (PdfViewer.Visibility != Visibility.Visible)
            {
                return false;
            }

            PdfViewer.Visibility = Visibility.Collapsed;
            PdfViewer.ReleaseCurrentDocument();
            PnlBrowserView.Visibility = Visibility.Visible;
            RenderFilesPane();
            ViewerStateChanged?.Invoke();
            return true;
        }

        public async Task OpenDocumentInViewerAsync(DocumentItem doc, bool forceRedownload = false)
        {
            PnlBrowserView.Visibility = Visibility.Collapsed;
            PdfViewer.Visibility = Visibility.Visible;
            ViewerStateChanged?.Invoke();
            await PdfViewer.OpenDocumentAsync(doc, forceRedownload);
        }

        private void Root_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            bool compact = e.NewSize.Width < 700;
            if (compact == _isCompact)
            {
                return;
            }

            _isCompact = compact;
            if (_isCompact)
            {
                ColCourseList.Width = new GridLength(0);
                ScrlCourseList.Visibility = Visibility.Collapsed;
                SplitGrid.ColumnSpacing = 0;
                CmbCoursePicker.Visibility = Visibility.Visible;
            }
            else
            {
                ColCourseList.Width = new GridLength(250);
                ScrlCourseList.Visibility = Visibility.Visible;
                SplitGrid.ColumnSpacing = 22;
                CmbCoursePicker.Visibility = Visibility.Collapsed;
            }
        }

        private void RenderCourseSelectors()
        {
            PnlCourseList.Children.Clear();
            _suppressComboEvent = true;
            CmbCoursePicker.Items.Clear();

            var docCounts = _data.Documents
                .Where(d => !string.IsNullOrWhiteSpace(d.CourseName))
                .GroupBy(d => d.CourseName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

            var courses = _data.Courses
                .Where(c => string.IsNullOrWhiteSpace(_searchQuery) ||
                            HtmlParsingHelper.ContainsAny($"{c.FullName} {c.ShortName} {c.Category}", _searchQuery) ||
                            _data.Documents.Any(d => d.CourseName.Equals(c.FullName, StringComparison.OrdinalIgnoreCase) &&
                                                     HtmlParsingHelper.ContainsAny($"{d.Title} {d.FileName} {d.SectionName}", _searchQuery)))
                .OrderByDescending(c => c.IsCurrentSemester)
                .ThenBy(c => c.FullName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            // Top item: "Alle Dateien"
            PnlCourseList.Children.Add(BuildCourseNavButton(
                AllFilesKey,
                "Alle Dateien",
                $"{_data.Documents.Count} Dateien",
                colorIndex: -1,
                isSelected: _selectedKey == AllFilesKey));

            ComboBoxItem allItem = new()
            {
                Content = $"Alle Dateien ({_data.Documents.Count})",
                Tag = AllFilesKey
            };
            CmbCoursePicker.Items.Add(allItem);
            ComboBoxItem toSelect = allItem;

            bool addedDivider = false;
            foreach (CourseItem course in courses)
            {
                if (!addedDivider && !course.IsCurrentSemester)
                {
                    addedDivider = true;
                    PnlCourseList.Children.Add(new TextBlock
                    {
                        Text = "Ältere Semester",
                        Style = UiFactory.GetStyle("SecondaryCaptionTextBlockStyle"),
                        Margin = new Thickness(10, 12, 0, 2)
                    });
                }

                int count = docCounts.TryGetValue(course.FullName, out int c) ? c : 0;
                int colorIdx = CourseColorHelper.GetColorIndex(course.FullName, _data);
                bool selected = _selectedKey.Equals(course.FullName, StringComparison.OrdinalIgnoreCase);

                PnlCourseList.Children.Add(BuildCourseNavButton(
                    course.FullName,
                    course.FullName,
                    count == 1 ? "1 Datei" : $"{count} Dateien",
                    colorIdx,
                    selected));

                ComboBoxItem item = new()
                {
                    Content = $"{course.FullName} ({count})",
                    Tag = course.FullName
                };
                CmbCoursePicker.Items.Add(item);
                if (selected) toSelect = item;
            }

            CmbCoursePicker.SelectedItem = toSelect;
            _suppressComboEvent = false;
        }

        private Button BuildCourseNavButton(string key, string title, string subtitle, int colorIndex, bool isSelected)
        {
            Grid content = new() { ColumnSpacing = 10 };
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            if (colorIndex >= 0)
            {
                Border bar = CourseColorHelper.CreateCourseBar(colorIndex, 28);
                Grid.SetColumn(bar, 0);
                content.Children.Add(bar);
            }
            else
            {
                FontIcon icon = UiFactory.CreateFontIcon("\uE8A5", 16);
                icon.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(icon, 0);
                content.Children.Add(icon);
            }

            StackPanel text = new() { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(UiFactory.CreateBoldText(title, 13));
            text.Children.Add(UiFactory.CreateCaptionText(subtitle));
            Grid.SetColumn(text, 1);
            content.Children.Add(text);

            Button btn = new()
            {
                Style = UiFactory.GetStyle(isSelected ? "CourseNavItemSelectedButtonStyle" : "CourseNavItemButtonStyle"),
                Content = content
            };
            btn.Click += (_, _) =>
            {
                _selectedKey = key;
                RenderCourseSelectors();
                RenderFilesPane();
            };
            return btn;
        }

        private void RenderFilesPane()
        {
            PnlCourseFiles.Children.Clear();

            if (_selectedKey == AllFilesKey)
            {
                var docs = _data.Documents
                    .Where(d => MatchDoc(d, _searchQuery))
                    .ToList();

                if (docs.Count == 0)
                {
                    PnlCourseFiles.Children.Add(UiFactory.CreateListCard(
                        new UIElement[] { UiFactory.CreateEmptyText("Keine Kursdateien gefunden.") }));
                    return;
                }

                var groups = docs
                    .GroupBy(d => string.IsNullOrWhiteSpace(d.CourseName) ? "Sonstige Dateien" : d.CourseName)
                    .OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase);

                foreach (var g in groups)
                {
                    AddFileGroup(g.Key, g.ToList());
                }
                return;
            }

            CourseItem? course = _data.Courses.FirstOrDefault(c => c.FullName.Equals(_selectedKey, StringComparison.OrdinalIgnoreCase));
            if (course is null)
            {
                return;
            }

            // Course Header with SplitButton "In ISIS öffnen"
            Grid header = new() { ColumnSpacing = 12 };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel titleStack = new() { Spacing = 3 };
            titleStack.Children.Add(new TextBlock
            {
                Text = course.FullName,
                Style = UiFactory.GetStyle("SubtitleTextBlockStyle"),
                TextWrapping = TextWrapping.Wrap
            });
            List<string> metaParts = new();
            if (!string.IsNullOrWhiteSpace(course.ShortName)) metaParts.Add(course.ShortName);
            if (course.DetectedEcts.HasValue) metaParts.Add($"{course.DetectedEcts} LP");
            if (!course.IsCurrentSemester) metaParts.Add("Älteres Semester");
            if (metaParts.Count > 0)
            {
                titleStack.Children.Add(UiFactory.CreateCaptionText(string.Join(" • ", metaParts)));
            }
            Grid.SetColumn(titleStack, 0);
            header.Children.Add(titleStack);

            if (!string.IsNullOrWhiteSpace(course.CourseUrl))
            {
                SplitButton openIsis = UiFactory.CreateExternalLinkSplitButton(
                    "In ISIS öffnen",
                    course.CourseUrl,
                    course.ShortName,
                    (u, t, m) => OpenExternalLinkRequested?.Invoke(u, t, m));
                openIsis.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(openIsis, 1);
                header.Children.Add(openIsis);
            }

            PnlCourseFiles.Children.Add(header);

            // Group course files by ISIS SectionName
            var courseDocs = _data.Documents
                .Where(d => d.CourseName.Equals(course.FullName, StringComparison.OrdinalIgnoreCase))
                .Where(d => MatchDoc(d, _searchQuery))
                .ToList();

            if (courseDocs.Count == 0)
            {
                PnlCourseFiles.Children.Add(UiFactory.CreateListCard(
                    new UIElement[] { UiFactory.CreateEmptyText("Keine direkten PDFs oder Dateien in diesem Kurs gefunden.") }));
                return;
            }

            var sectionGroups = courseDocs
                .GroupBy(d => string.IsNullOrWhiteSpace(d.SectionName) ? "Allgemeines" : d.SectionName);

            foreach (var section in sectionGroups)
            {
                AddFileGroup(section.Key, section.ToList());
            }
        }

        private void AddFileGroup(string heading, List<DocumentItem> docs)
        {
            StackPanel section = new() { Spacing = 8 };
            section.Children.Add(new TextBlock
            {
                Text = heading,
                Style = UiFactory.GetStyle("BodyStrongTextBlockStyle")
            });

            List<UIElement> rows = docs.Select(BuildFileRow).ToList();
            section.Children.Add(UiFactory.CreateListCard(rows));
            PnlCourseFiles.Children.Add(section);
        }

        private UIElement BuildFileRow(DocumentItem doc)
        {
            // Avoid synchronous File.Exists() disk I/O on UI thread during list rendering
            bool isLocal = doc.IsDownloaded && !string.IsNullOrWhiteSpace(doc.LocalPath);
            string extLabel = string.IsNullOrWhiteSpace(doc.Extension)
                ? "Datei"
                : doc.Extension.TrimStart('.').ToUpperInvariant();
            string sizeLabel = isLocal ? doc.FileSizeText : "Online";

            Grid outer = new() { ColumnSpacing = 4, MinHeight = 54 };
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Grid mainContent = new() { ColumnSpacing = 12 };
            mainContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            mainContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            mainContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            FontIcon fileIcon = UiFactory.CreateFontIcon(extLabel == "PDF" ? "\uEA90" : "\uE8A5", 18);
            fileIcon.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(fileIcon, 0);
            mainContent.Children.Add(fileIcon);

            StackPanel text = new() { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(UiFactory.CreateBoldText(doc.Title, 14));
            text.Children.Add(UiFactory.CreateCaptionText($"{extLabel}, {sizeLabel}"));
            Grid.SetColumn(text, 1);
            mainContent.Children.Add(text);

            if (isLocal)
            {
                TextBlock localStatus = UiFactory.CreateCaptionText("Auf dem PC");
                localStatus.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(localStatus, 2);
                mainContent.Children.Add(localStatus);
            }
            else
            {
                FontIcon dlIcon = UiFactory.CreateFontIcon("\uE896", 14);
                dlIcon.VerticalAlignment = VerticalAlignment.Center;
                ToolTipService.SetToolTip(dlIcon, "Herunterladen und öffnen");
                Grid.SetColumn(dlIcon, 2);
                mainContent.Children.Add(dlIcon);
            }

            Button rowBtn = new()
            {
                Style = UiFactory.GetStyle("ListRowButtonStyle"),
                Content = mainContent
            };
            rowBtn.Click += async (_, _) => await OpenDocumentInViewerAsync(doc);
            rowBtn.ContextRequested += (_, args) =>
            {
                MenuFlyout menu = CreateFileMenuFlyout(doc);
                if (args.TryGetPosition(rowBtn, out Windows.Foundation.Point pt))
                {
                    menu.ShowAt(rowBtn, new FlyoutShowOptions { Position = pt });
                }
                else
                {
                    menu.ShowAt(rowBtn);
                }
                args.Handled = true;
            };
            Grid.SetColumn(rowBtn, 0);
            outer.Children.Add(rowBtn);

            // Lazy-allocated "..." button (avoids creating hundreds of MenuFlyout objects up front)
            Button moreBtn = new()
            {
                Style = UiFactory.GetStyle("CompactIconButtonStyle"),
                Content = UiFactory.CreateFontIcon("\uE712", 14),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            ToolTipService.SetToolTip(moreBtn, $"Weitere Aktionen für {doc.Title}");
            AutomationProperties.SetName(moreBtn, $"Weitere Aktionen für {doc.Title}");
            moreBtn.Click += (_, _) =>
            {
                MenuFlyout menu = CreateFileMenuFlyout(doc);
                menu.ShowAt(moreBtn, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight });
            };
            Grid.SetColumn(moreBtn, 1);
            outer.Children.Add(moreBtn);

            return outer;
        }

        private MenuFlyout CreateFileMenuFlyout(DocumentItem doc)
        {
            MenuFlyout menu = new();
            MenuFlyoutItem openExternal = new()
            {
                Text = "Im Programm öffnen",
                Icon = UiFactory.CreateFontIcon("\uE8A7", 14)
            };
            openExternal.Click += async (_, _) => await OpenInDefaultAppAsync(doc);
            menu.Items.Add(openExternal);

            MenuFlyoutItem showInFolder = new()
            {
                Text = "Im Ordner zeigen",
                Icon = UiFactory.CreateFontIcon("\uE838", 14)
            };
            showInFolder.Click += async (_, _) => await ShowInFolderAsync(doc);
            menu.Items.Add(showInFolder);

            MenuFlyoutItem reload = new()
            {
                Text = "Neu laden",
                Icon = UiFactory.CreateFontIcon("\uE72C", 14)
            };
            reload.Click += async (_, _) => await OpenDocumentInViewerAsync(doc, forceRedownload: true);
            menu.Items.Add(reload);
            return menu;
        }

        private async void HandlePdfExternalUri(string url, string title)
        {
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
            {
                return;
            }

            if (uri.Scheme.Equals("mailto", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    await Windows.System.Launcher.LaunchUriAsync(uri);
                }
                catch
                {
                    // Ignore mail handler launch errors
                }
                return;
            }

            OpenExternalLinkRequested?.Invoke(url, title, null);
        }

        private async Task OpenInDefaultAppAsync(DocumentItem doc)
        {
            if (_coordinator is null) return;
            try
            {
                string path = !string.IsNullOrWhiteSpace(doc.LocalPath) && File.Exists(doc.LocalPath)
                    ? doc.LocalPath
                    : await _coordinator.DownloadDocumentAsync(doc);
                RenderFilesPane();
                StorageFile file = await StorageFile.GetFileFromPathAsync(path);
                await Windows.System.Launcher.LaunchFileAsync(file);
            }
            catch
            {
                // Ignore shell launch errors
            }
        }

        private async Task ShowInFolderAsync(DocumentItem doc)
        {
            if (_coordinator is null) return;
            try
            {
                if (!string.IsNullOrWhiteSpace(doc.LocalPath) && File.Exists(doc.LocalPath))
                {
                    Process.Start("explorer.exe", $"/select,\"{doc.LocalPath}\"");
                }
                else
                {
                    Directory.CreateDirectory(_coordinator.DownloadsDirectory);
                    await Windows.System.Launcher.LaunchFolderPathAsync(_coordinator.DownloadsDirectory);
                }
            }
            catch
            {
                // Ignore explorer launch errors
            }
        }

        private static bool MatchDoc(DocumentItem d, string q) =>
            string.IsNullOrWhiteSpace(q) ||
            HtmlParsingHelper.ContainsAny($"{d.Title} {d.FileName} {d.CourseName} {d.SectionName}", q);

        private void CmbCoursePicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressComboEvent) return;
            if (CmbCoursePicker.SelectedItem is ComboBoxItem ci && ci.Tag is string key)
            {
                _selectedKey = key;
                RenderFilesPane();
            }
        }

        private async void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
        {
            if (_coordinator is null) return;
            try
            {
                Directory.CreateDirectory(_coordinator.DownloadsDirectory);
                await Windows.System.Launcher.LaunchFolderPathAsync(_coordinator.DownloadsDirectory);
            }
            catch
            {
                // Ignore folder open errors
            }
        }
    }
}
