using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace StudyCompanion.Models
{
    public enum PdfLinkKind
    {
        InternalDest,
        ExternalUri
    }

    public readonly record struct PdfNormalizedRect(float Left, float Top, float Width, float Height);

    public readonly record struct PageSlot(
        uint PageIndex,
        double TopY,
        double LeftX,
        double LogicalWidth,
        double LogicalHeight,
        double RawWidthDip,
        double RawHeightDip);

    public readonly record struct PdfScrollPosition(uint PageIndex, float NormalizedY);

    public sealed class PdfPageLink
    {
        public PdfNormalizedRect Bounds { get; init; }
        public PdfLinkKind Kind { get; init; }
        public int TargetPageIndex { get; init; }
        public float TargetNormalizedX { get; init; }
        public float TargetNormalizedY { get; init; }
        public string? Uri { get; init; }
        public string Tooltip { get; init; } = string.Empty;
    }

    public sealed class PdfOutlineEntry
    {
        public string Title { get; init; } = string.Empty;
        public int Depth { get; init; }
        public int TargetPageIndex { get; init; }
        public float TargetNormalizedY { get; init; }
        public string PageLabel => (TargetPageIndex + 1).ToString();
        public Thickness IndentMargin => new(Math.Clamp(Depth, 0, 4) * 12, 0, 0, 0);
    }

    public sealed partial class PdfThumbnailItem : INotifyPropertyChanged
    {
        private ImageSource? _thumbnail;
        private bool _isCurrentPage;

        public uint PageIndex { get; }
        public int PageNumber => (int)PageIndex + 1;
        public double PreviewWidth { get; }
        public double PreviewHeight { get; }

        public ImageSource? Thumbnail
        {
            get => _thumbnail;
            set
            {
                if (!ReferenceEquals(_thumbnail, value))
                {
                    _thumbnail = value;
                    OnPropertyChanged();
                }
            }
        }

        public bool IsCurrentPage
        {
            get => _isCurrentPage;
            set
            {
                if (_isCurrentPage != value)
                {
                    _isCurrentPage = value;
                    OnPropertyChanged();
                }
            }
        }

        public PdfThumbnailItem(uint pageIndex, double previewWidth, double previewHeight)
        {
            PageIndex = pageIndex;
            PreviewWidth = previewWidth;
            PreviewHeight = previewHeight;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
