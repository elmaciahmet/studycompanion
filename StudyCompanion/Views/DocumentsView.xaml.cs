using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using StudyCompanion.Models;
using StudyCompanion.Services;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.UI.Core;

namespace StudyCompanion.Views
{
    public sealed partial class DocumentsView : UserControl
    {
        private const int MaxCachedPages = 4;

        public event Action? CloseRequested;
        public event Action? DocumentUpdated;

        private TuSyncCoordinator? _coordinator;
        private DocumentItem? _currentDoc;
        private PdfDocument? _pdfDoc;
        private uint _currentPageIndex;
        private int _releaseGeneration;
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
        }

        public async Task OpenDocumentAsync(DocumentItem doc, bool forceRedownload = false)
        {
            if (_coordinator is null) return;
            Interlocked.Increment(ref _releaseGeneration);
            _currentDoc = doc;
            TxtViewerTitle.Text = doc.Title;
            SetLoading(true, "Dokument wird geladen…");
            ClearPageCache();

            try
            {
                bool hasLocal = !forceRedownload && !string.IsNullOrWhiteSpace(doc.LocalPath) && File.Exists(doc.LocalPath);
                string path = hasLocal
                    ? doc.LocalPath
                    : await _coordinator.DownloadDocumentAsync(doc);

                DocumentUpdated?.Invoke();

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
                    SepToolbar.Visibility = Visibility.Collapsed;
                    PnlZoom.Visibility = Visibility.Collapsed;
                    BtnOpenExternal.Visibility = Visibility.Visible;
                    SetLoading(false, $"Dateityp \"{ext}\" wurde gespeichert unter:\n{path}\nNutze „Im Programm öffnen“, um sie anzuzeigen.");
                }
            }
            catch (Exception ex)
            {
                _pdfDoc = null;
                PnlPageNav.Visibility = Visibility.Collapsed;
                SepToolbar.Visibility = Visibility.Collapsed;
                PnlZoom.Visibility = Visibility.Collapsed;
                BtnOpenExternal.Visibility = Visibility.Collapsed;
                SetLoading(false, $"Fehler beim Laden: {ex.Message}");
            }
        }

        public void ReleaseCurrentDocument()
        {
            int gen = Interlocked.Increment(ref _releaseGeneration);

            _renderCts?.Cancel();
            _renderCts?.Dispose();
            _renderCts = null;

            _pageCache.Clear();
            _lruOrder.Clear();
            ImgPdfPage.Source = null;
            TxtFilePreview.Text = string.Empty;
            _pdfDoc = null;
            _currentDoc = null;

            ScrlPdf.Visibility = Visibility.Collapsed;
            ScrlText.Visibility = Visibility.Collapsed;
            PnlPageNav.Visibility = Visibility.Collapsed;
            SepToolbar.Visibility = Visibility.Collapsed;
            PnlZoom.Visibility = Visibility.Collapsed;
            BtnOpenExternal.Visibility = Visibility.Collapsed;

            // Deferred background GC so WinRT BitmapImage / PdfDocument RCWs release native WIC/D2D buffers
            _ = Task.Run(async () =>
            {
                await Task.Delay(300).ConfigureAwait(false);
                if (gen != Volatile.Read(ref _releaseGeneration)) return;
                GC.Collect(2, GCCollectionMode.Forced, blocking: false, compacting: true);
                GC.WaitForPendingFinalizers();
                if (gen != Volatile.Read(ref _releaseGeneration)) return;
                GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
            });
        }

        private async Task LoadPdfAsync(string path)
        {
            StorageFile file = await StorageFile.GetFileFromPathAsync(path);
            _pdfDoc = await PdfDocument.LoadFromFileAsync(file);
            _currentPageIndex = 0;

            TxtTotalPages.Text = $"von {_pdfDoc.PageCount}";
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

            bool ctrlDown = InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control)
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
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                e.Handled = true;
                TryJumpFromPageInput();
            }
            else if (e.Key == Windows.System.VirtualKey.Escape)
            {
                e.Handled = true;
                TxtPageInput.Text = (_currentPageIndex + 1).ToString();
                BtnBack.Focus(FocusState.Programmatic);
            }
        }

        private void TxtPageInput_LostFocus(object sender, RoutedEventArgs e) => TryJumpFromPageInput();

        private void DocumentsView_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (Visibility != Visibility.Visible) return;
            if (e.Key == Windows.System.VirtualKey.PageUp && _pdfDoc is not null && _currentPageIndex > 0)
            {
                e.Handled = true;
                _ = GoToPageAsync(_currentPageIndex - 1);
            }
            else if (e.Key == Windows.System.VirtualKey.PageDown && _pdfDoc is not null && _currentPageIndex + 1 < _pdfDoc.PageCount)
            {
                e.Handled = true;
                _ = GoToPageAsync(_currentPageIndex + 1);
            }
        }

        private void EscapeAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
        {
            if (Visibility != Visibility.Visible) return;
            CloseRequested?.Invoke();
            args.Handled = true;
        }

        private async void PageUpAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
        {
            if (Visibility != Visibility.Visible || _pdfDoc is null || _currentPageIndex == 0) return;
            args.Handled = true;
            await GoToPageAsync(_currentPageIndex - 1);
        }

        private async void PageDownAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
        {
            if (Visibility != Visibility.Visible || _pdfDoc is null || _currentPageIndex + 1 >= _pdfDoc.PageCount) return;
            args.Handled = true;
            await GoToPageAsync(_currentPageIndex + 1);
        }

        private void ShowImageViewer(bool isPdf)
        {
            PnlPlaceholder.Visibility = Visibility.Collapsed;
            ScrlText.Visibility = Visibility.Collapsed;
            ScrlPdf.Visibility = Visibility.Visible;
            PnlPageNav.Visibility = isPdf ? Visibility.Visible : Visibility.Collapsed;
            SepToolbar.Visibility = isPdf ? Visibility.Visible : Visibility.Collapsed;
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
            SepToolbar.Visibility = Visibility.Collapsed;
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

        private void BtnBack_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();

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
                await Windows.System.Launcher.LaunchFileAsync(file);
            }
            catch (Exception ex)
            {
                SetLoading(false, $"Externes Öffnen fehlgeschlagen: {ex.Message}");
            }
        }

        private async void MenuShowInFolder_Click(object sender, RoutedEventArgs e)
        {
            if (_coordinator is null) return;
            try
            {
                if (_currentDoc is not null && !string.IsNullOrWhiteSpace(_currentDoc.LocalPath) && File.Exists(_currentDoc.LocalPath))
                {
                    Process.Start("explorer.exe", $"/select,\"{_currentDoc.LocalPath}\"");
                }
                else
                {
                    Directory.CreateDirectory(_coordinator.DownloadsDirectory);
                    await Windows.System.Launcher.LaunchFolderPathAsync(_coordinator.DownloadsDirectory);
                }
            }
            catch
            {
                // Best-effort folder reveal
            }
        }

        private async void MenuReload_Click(object sender, RoutedEventArgs e)
        {
            if (_currentDoc is not null)
            {
                await OpenDocumentAsync(_currentDoc, forceRedownload: true);
            }
        }
    }
}
