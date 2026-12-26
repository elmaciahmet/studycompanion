using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using StudyCompanion.Helpers;
using StudyCompanion.Models;
using StudyCompanion.Services;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI.Core;

namespace StudyCompanion.Views
{
    public sealed partial class DocumentsView : UserControl
    {
        private const int MaxCachedPages = 8;

        private TuSyncCoordinator? _coordinator;
        private TuDashboardData _data = new();
        private string _searchQuery = string.Empty;
        private bool _suppressFilterEvent;

        private DocumentItem? _currentDoc;
        private PdfDocument? _pdfDoc;
        private uint _currentPageIndex;
        private CancellationTokenSource? _renderCts;

        private readonly Dictionary<uint, (BitmapImage Image, double LogicalWidth)> _pageCache = new();
        private readonly LinkedList<uint> _lruOrder = new();

        public DocumentsView()
        {
            InitializeComponent();
            ScrlPdf.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(ScrlPdf_PointerWheelChanged), handledEventsToo: true);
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

            CmbCourseFilter.Items.Add(new ComboBoxItem
            {
                Content = $"Alle Kurse ({data.Documents.Count})",
                Tag = "ALL"
            });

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
                Button btn = UiFactory.CreateListCardButton(
                    new StackPanel
                    {
                        Spacing = 2,
                        Children =
                        {
                            UiFactory.CreateBoldText(doc.Title, 13),
                            UiFactory.CreateCaptionText($"{doc.CourseName} • {(isLocal ? "Lokal" : doc.FileSizeText)}")
                        }
                    },
                    isLocal ? "ListCardSuccessButtonStyle" : "ListCardButtonStyle");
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
            ClearPageCache();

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
                    ShowTextPreview(await File.ReadAllTextAsync(path));
                }
                else if (ext is ".png" or ".jpg" or ".jpeg" or ".bmp")
                {
                    ImgPdfPage.Width = double.NaN;
                    ImgPdfPage.Source = new BitmapImage(new Uri(path));
                    ScrlPdf.ChangeView(0, 0, 1.0f, disableAnimation: true);
                    ShowImageViewer(isPdf: false);
                }
                else
                {
                    _pdfDoc = null;
                    PnlPageNav.Visibility = Visibility.Collapsed;
                    PnlZoom.Visibility = Visibility.Collapsed;
                    BtnOpenExternal.Visibility = Visibility.Visible;
                    SetLoading(false, $"Dateityp \"{ext}\" wird gespeichert unter:\n{path}\nNutze \"Extern\", um sie in deiner Standard-App anzuzeigen.");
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

            TxtTotalPages.Text = $"/ {_pdfDoc.PageCount}";
            ShowImageViewer(isPdf: true);
            await GoToPageAsync(0, resetZoom: true);
        }

        private async Task GoToPageAsync(uint pageIndex, bool resetZoom = false)
        {
            if (_pdfDoc is null || _pdfDoc.PageCount == 0) return;
            pageIndex = Math.Min(pageIndex, _pdfDoc.PageCount - 1);
            _currentPageIndex = pageIndex;
            TxtPageInput.Text = (pageIndex + 1).ToString();

            _renderCts?.Cancel();
            _renderCts?.Dispose();
            _renderCts = new CancellationTokenSource();
            CancellationToken ct = _renderCts.Token;
            PdfDocument activeDoc = _pdfDoc;

            try
            {
                var (bitmap, logicalWidth) = await GetOrRenderPageAsync(activeDoc, pageIndex, ct);
                if (ct.IsCancellationRequested || _pdfDoc != activeDoc) return;

                ImgPdfPage.Width = logicalWidth;
                ImgPdfPage.Source = bitmap;
                ScrlPdf.ChangeView(null, 0, resetZoom ? 1.0f : null, disableAnimation: true);

                // Opportunistic prefetch of next page for instant page flips
                if (pageIndex + 1 < activeDoc.PageCount && !_pageCache.ContainsKey(pageIndex + 1))
                {
                    _ = PrefetchPageAsync(activeDoc, pageIndex + 1, ct);
                }
            }
            catch (OperationCanceledException)
            {
                // Superseded by newer page navigation
            }
        }

        private async Task<(BitmapImage Image, double LogicalWidth)> GetOrRenderPageAsync(
            PdfDocument doc,
            uint pageIndex,
            CancellationToken ct)
        {
            if (_pageCache.TryGetValue(pageIndex, out var cached))
            {
                TouchLru(pageIndex);
                return cached;
            }

            using PdfPage page = doc.GetPage(pageIndex);
            using InMemoryRandomAccessStream stream = new();

            double logicalWidth = Math.Clamp(page.Size.Width * 1.15, 520, 950);
            uint rasterWidth = (uint)Math.Clamp(page.Size.Width * 2.0, 1200, 2000);

            PdfPageRenderOptions options = new()
            {
                DestinationWidth = rasterWidth
            };

            await page.RenderToStreamAsync(stream, options);
            ct.ThrowIfCancellationRequested();

            stream.Seek(0);
            BitmapImage bitmap = new();
            await bitmap.SetSourceAsync(stream);
            ct.ThrowIfCancellationRequested();

            var entry = (bitmap, logicalWidth);
            if (_pdfDoc == doc)
            {
                StoreInCache(pageIndex, entry);
            }

            return entry;
        }

        private async Task PrefetchPageAsync(PdfDocument doc, uint pageIndex, CancellationToken ct)
        {
            try
            {
                await GetOrRenderPageAsync(doc, pageIndex, ct);
            }
            catch
            {
                // Best-effort prefetch
            }
        }

        private void TouchLru(uint pageIndex)
        {
            _lruOrder.Remove(pageIndex);
            _lruOrder.AddLast(pageIndex);
        }

        private void StoreInCache(uint pageIndex, (BitmapImage Image, double LogicalWidth) entry)
        {
            if (_pageCache.ContainsKey(pageIndex))
            {
                _pageCache[pageIndex] = entry;
                TouchLru(pageIndex);
                return;
            }

            while (_pageCache.Count >= MaxCachedPages && _lruOrder.First is { } oldest)
            {
                _lruOrder.RemoveFirst();
                _pageCache.Remove(oldest.Value);
            }

            _pageCache[pageIndex] = entry;
            _lruOrder.AddLast(pageIndex);
        }

        private void ClearPageCache()
        {
            _renderCts?.Cancel();
            _pageCache.Clear();
            _lruOrder.Clear();
            ImgPdfPage.Source = null;
        }

        private void ScrlPdf_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
        {
            if (ScrlPdf.Visibility != Visibility.Visible) return;

            bool ctrlDown = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
                .HasFlag(CoreVirtualKeyStates.Down);
            if (!ctrlDown) return;

            int delta = e.GetCurrentPoint(ScrlPdf).Properties.MouseWheelDelta;
            if (delta == 0) return;

            float factor = (float)Math.Pow(1.12, delta / 120.0);
            float nextZoom = Math.Clamp(ScrlPdf.ZoomFactor * factor, 0.5f, 4.0f);
            ScrlPdf.ChangeView(null, null, nextZoom, disableAnimation: true);
            e.Handled = true;
        }

        private void ScrlPdf_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
        {
            BtnZoomReset.Content = $"{Math.Round(ScrlPdf.ZoomFactor * 100)}%";
        }

        private async void TryJumpFromPageInput()
        {
            if (_pdfDoc is null || _pdfDoc.PageCount == 0) return;

            if (int.TryParse(TxtPageInput.Text.Trim(), out int requested))
            {
                uint clamped = (uint)Math.Clamp(requested, 1, (int)_pdfDoc.PageCount) - 1;
                if (clamped != _currentPageIndex)
                {
                    await GoToPageAsync(clamped);
                }
                else
                {
                    TxtPageInput.Text = (_currentPageIndex + 1).ToString();
                }
            }
            else
            {
                TxtPageInput.Text = (_currentPageIndex + 1).ToString();
            }
        }

        private void TxtPageInput_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                TryJumpFromPageInput();
            }
        }

        private void TxtPageInput_LostFocus(object sender, RoutedEventArgs e) => TryJumpFromPageInput();

        private void ShowImageViewer(bool isPdf)
        {
            PnlPlaceholder.Visibility = Visibility.Collapsed;
            ScrlText.Visibility = Visibility.Collapsed;
            ScrlPdf.Visibility = Visibility.Visible;
            PnlPageNav.Visibility = isPdf ? Visibility.Visible : Visibility.Collapsed;
            PnlZoom.Visibility = Visibility.Visible;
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
                await GoToPageAsync(_currentPageIndex - 1);
            }
        }

        private async void BtnNextPage_Click(object sender, RoutedEventArgs e)
        {
            if (_pdfDoc is not null && _currentPageIndex + 1 < _pdfDoc.PageCount)
            {
                await GoToPageAsync(_currentPageIndex + 1);
            }
        }

        private void BtnZoomIn_Click(object sender, RoutedEventArgs e)
        {
            float next = Math.Clamp(ScrlPdf.ZoomFactor + 0.25f, 0.5f, 4.0f);
            ScrlPdf.ChangeView(null, null, next, disableAnimation: false);
        }

        private void BtnZoomOut_Click(object sender, RoutedEventArgs e)
        {
            float next = Math.Clamp(ScrlPdf.ZoomFactor - 0.25f, 0.5f, 4.0f);
            ScrlPdf.ChangeView(null, null, next, disableAnimation: false);
        }

        private void BtnZoomReset_Click(object sender, RoutedEventArgs e)
        {
            ScrlPdf.ChangeView(null, null, 1.0f, disableAnimation: false);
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
