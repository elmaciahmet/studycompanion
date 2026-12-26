using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using StudyCompanion.Helpers;
using StudyCompanion.Models;
using StudyCompanion.Services;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.System;

namespace StudyCompanion.Views
{
    public sealed partial class DocumentsView : UserControl
    {
        private TuSyncCoordinator? _coordinator;
        private TuDashboardData _data = new();
        private string _searchQuery = string.Empty;
        private bool _suppressFilterEvent;

        private DocumentItem? _currentDoc;
        private PdfDocument? _pdfDoc;
        private uint _currentPageIndex;
        private double _zoomFactor = 1.0;

        public DocumentsView()
        {
            InitializeComponent();
        }

        public void Initialize(TuSyncCoordinator coordinator)
        {
            _coordinator = coordinator;
            TxtViewerPath.Text = $"Download-Ordner: {coordinator.DownloadsDirectory}";
        }

        public void Render(TuDashboardData data, string searchQuery)
        {
            _data = data;
            _searchQuery = searchQuery;

            _suppressFilterEvent = true;
            string previousTag = (CmbCourseFilter.SelectedItem as ComboBoxItem)?.Tag as string ?? "ALL";
            CmbCourseFilter.Items.Clear();

            int totalDocs = data.Documents.Count;
            CmbCourseFilter.Items.Add(new ComboBoxItem
            {
                Content = $"Alle Kurse ({totalDocs})",
                Tag = "ALL"
            });

            // Include ALL current-semester modules + any older course that has documents
            var docCounts = data.Documents
                .Where(d => !string.IsNullOrWhiteSpace(d.CourseName))
                .GroupBy(d => d.CourseName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

            var allCourseNames = data.Courses
                .Where(c => c.IsCurrentSemester && !string.IsNullOrWhiteSpace(c.FullName))
                .Select(c => c.FullName)
                .Concat(docCounts.Keys)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(c => c, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            ComboBoxItem? toSelect = CmbCourseFilter.Items[0] as ComboBoxItem;
            foreach (string courseName in allCourseNames)
            {
                int count = docCounts.TryGetValue(courseName, out int c) ? c : 0;
                ComboBoxItem item = new()
                {
                    Content = $"{courseName} ({count})",
                    Tag = courseName
                };
                CmbCourseFilter.Items.Add(item);
                if (courseName.Equals(previousTag, StringComparison.OrdinalIgnoreCase))
                {
                    toSelect = item;
                }
            }

            CmbCourseFilter.SelectedItem = toSelect;
            _suppressFilterEvent = false;

            RenderList();
        }

        private void RenderList()
        {
            PnlDocList.Children.Clear();
            string filterTag = (CmbCourseFilter.SelectedItem as ComboBoxItem)?.Tag as string ?? "ALL";

            var docs = _data.Documents
                .Where(d => filterTag == "ALL" || d.CourseName.Equals(filterTag, StringComparison.OrdinalIgnoreCase))
                .Where(d => string.IsNullOrWhiteSpace(_searchQuery) ||
                            HtmlParsingHelper.ContainsAny($"{d.Title} {d.FileName} {d.CourseName}", _searchQuery))
                .ToList();

            if (docs.Count == 0)
            {
                string msg = filterTag == "ALL"
                    ? "Keine Dokumente gefunden."
                    : $"In \"{filterTag}\" wurden keine direkten PDFs/Dateien gefunden.";
                PnlDocList.Children.Add(UiFactory.CreateEmptyText(msg));
                return;
            }

            foreach (DocumentItem doc in docs)
            {
                bool isLocal = !string.IsNullOrWhiteSpace(doc.LocalPath) && File.Exists(doc.LocalPath);
                Button btn = new()
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Background = UiFactory.GetThemeBrush("CardBackgroundFillColorDefaultBrush"),
                    BorderBrush = isLocal
                        ? UiFactory.GetThemeBrush("SystemFillColorSuccessBrush")
                        : UiFactory.GetThemeBrush("CardStrokeColorDefaultBrush"),
                    Padding = new Thickness(10, 8, 10, 8),
                    Content = new StackPanel
                    {
                        Spacing = 2,
                        Children =
                        {
                            UiFactory.CreateBoldText(doc.Title, 13),
                            UiFactory.CreateCaptionText($"{doc.CourseName} • {(isLocal ? "Lokal" : doc.FileSizeText)}")
                        }
                    }
                };
                btn.Click += async (_, _) => await OpenDocumentAsync(doc);
                PnlDocList.Children.Add(btn);
            }
        }

        public async Task OpenDocumentAsync(DocumentItem doc)
        {
            if (_coordinator is null) return;
            _currentDoc = doc;
            TxtViewerTitle.Text = doc.Title;
            SetLoading(true, "Dokument wird geladen…");

            try
            {
                string path = !string.IsNullOrWhiteSpace(doc.LocalPath) && File.Exists(doc.LocalPath)
                    ? doc.LocalPath
                    : await _coordinator.DownloadDocumentAsync(doc);

                TxtViewerPath.Text = path;
                RenderList();

                string ext = Path.GetExtension(path).ToLowerInvariant();
                if (ext == ".pdf")
                {
                    await LoadPdfAsync(path);
                }
                else if (ext is ".txt" or ".md" or ".csv" or ".json" or ".xml" or ".py" or ".cs" or ".java" or ".c" or ".h")
                {
                    string text = await File.ReadAllTextAsync(path);
                    ShowTextPreview(text);
                }
                else if (ext is ".png" or ".jpg" or ".jpeg" or ".bmp")
                {
                    BitmapImage bmp = new(new Uri(path));
                    ImgPdfPage.Source = bmp;
                    ShowImageViewer(isPdf: false);
                }
                else
                {
                    _pdfDoc = null;
                    PnlPageNav.Visibility = Visibility.Collapsed;
                    PnlZoom.Visibility = Visibility.Collapsed;
                    BtnOpenExternal.Visibility = Visibility.Visible;
                    SetLoading(false, $"Dateityp \"{ext}\" wird gespeichert unter:\n{path}\nNutze \"Extern öffnen\", um sie in deiner Standard-App anzuzeigen.");
                }
            }
            catch (Exception ex)
            {
                _pdfDoc = null;
                PnlPageNav.Visibility = Visibility.Collapsed;
                PnlZoom.Visibility = Visibility.Collapsed;
                BtnOpenExternal.Visibility = Visibility.Collapsed;
                SetLoading(false, $"Fehler beim Laden: {ex.Message}");
            }
        }

        private async Task LoadPdfAsync(string path)
        {
            StorageFile file = await StorageFile.GetFileFromPathAsync(path);
            _pdfDoc = await PdfDocument.LoadFromFileAsync(file);
            _currentPageIndex = 0;
            _zoomFactor = 1.0;

            await RenderCurrentPdfPageAsync();
            ShowImageViewer(isPdf: true);
        }

        private async Task RenderCurrentPdfPageAsync()
        {
            if (_pdfDoc is null || _pdfDoc.PageCount == 0) return;
            using PdfPage page = _pdfDoc.GetPage(_currentPageIndex);
            using InMemoryRandomAccessStream stream = new();

            PdfPageRenderOptions options = new()
            {
                DestinationWidth = (uint)Math.Clamp(page.Size.Width * 1.6 * _zoomFactor, 400, 3200)
            };
            await page.RenderToStreamAsync(stream, options);
            stream.Seek(0);

            BitmapImage bitmap = new();
            await bitmap.SetSourceAsync(stream);
            ImgPdfPage.Source = bitmap;

            TxtPageInfo.Text = $"Seite {_currentPageIndex + 1} / {_pdfDoc.PageCount}";
            TxtZoomInfo.Text = $"{Math.Round(_zoomFactor * 100)}%";
        }

        private void ShowImageViewer(bool isPdf)
        {
            PnlPlaceholder.Visibility = Visibility.Collapsed;
            ScrlText.Visibility = Visibility.Collapsed;
            ScrlPdf.Visibility = Visibility.Visible;
            PnlPageNav.Visibility = isPdf ? Visibility.Visible : Visibility.Collapsed;
            PnlZoom.Visibility = isPdf ? Visibility.Visible : Visibility.Collapsed;
            BtnOpenExternal.Visibility = Visibility.Visible;
        }

        private void ShowTextPreview(string content)
        {
            _pdfDoc = null;
            PnlPlaceholder.Visibility = Visibility.Collapsed;
            ScrlPdf.Visibility = Visibility.Collapsed;
            ScrlText.Visibility = Visibility.Visible;
            PnlPageNav.Visibility = Visibility.Collapsed;
            PnlZoom.Visibility = Visibility.Collapsed;
            BtnOpenExternal.Visibility = Visibility.Visible;
            TxtFilePreview.Text = content;
        }

        private void SetLoading(bool loading, string message)
        {
            ScrlPdf.Visibility = Visibility.Collapsed;
            ScrlText.Visibility = Visibility.Collapsed;
            PnlPlaceholder.Visibility = Visibility.Visible;
            PrgLoading.IsActive = loading;
            PrgLoading.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
            TxtPlaceholder.Text = message;
        }

        private void CmbCourseFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_suppressFilterEvent) RenderList();
        }

        private async void BtnPrevPage_Click(object sender, RoutedEventArgs e)
        {
            if (_pdfDoc is not null && _currentPageIndex > 0)
            {
                _currentPageIndex--;
                await RenderCurrentPdfPageAsync();
            }
        }

        private async void BtnNextPage_Click(object sender, RoutedEventArgs e)
        {
            if (_pdfDoc is not null && _currentPageIndex + 1 < _pdfDoc.PageCount)
            {
                _currentPageIndex++;
                await RenderCurrentPdfPageAsync();
            }
        }

        private async void BtnZoomIn_Click(object sender, RoutedEventArgs e)
        {
            if (_pdfDoc is not null && _zoomFactor < 2.5)
            {
                _zoomFactor += 0.25;
                await RenderCurrentPdfPageAsync();
            }
        }

        private async void BtnZoomOut_Click(object sender, RoutedEventArgs e)
        {
            if (_pdfDoc is not null && _zoomFactor > 0.5)
            {
                _zoomFactor -= 0.25;
                await RenderCurrentPdfPageAsync();
            }
        }

        private async void BtnOpenExternal_Click(object sender, RoutedEventArgs e)
        {
            if (_currentDoc is null || string.IsNullOrWhiteSpace(_currentDoc.LocalPath) || !File.Exists(_currentDoc.LocalPath))
            {
                return;
            }

            try
            {
                StorageFile file = await StorageFile.GetFileFromPathAsync(_currentDoc.LocalPath);
                await Launcher.LaunchFileAsync(file);
            }
            catch (Exception ex)
            {
                TxtViewerPath.Text = $"Externes Öffnen fehlgeschlagen: {ex.Message}";
            }
        }

        private async void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
        {
            if (_coordinator is null) return;
            try
            {
                Directory.CreateDirectory(_coordinator.DownloadsDirectory);
                await Launcher.LaunchFolderPathAsync(_coordinator.DownloadsDirectory);
            }
            catch (Exception ex)
            {
                TxtViewerPath.Text = $"Ordner konnte nicht geöffnet werden: {ex.Message}";
            }
        }
    }
}

