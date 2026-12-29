using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ViewEverything.Native;

public sealed partial class PdfView
{
    private sealed class VisiblePdfPage(PdfPageSurface surface)
    {
        internal PdfPageSurface Surface { get; } = surface;
        internal PdfSnapshot? Snapshot { get; set; }
        internal int RenderedLayout { get; set; } = -1;
        internal bool Unavailable { get; set; }
    }

    private readonly PdfContinuousPanel _continuous = new();
    private readonly Dictionary<int, VisiblePdfPage> _visiblePdfPages = [];
    private CancellationTokenSource? _continuousRender;
    private PdfDocument? _continuousDocument;
    private Size _continuousViewport;
    private Size _continuousEstimate = new(612, 792);
    private PdfTool _readerTool = PdfTool.Select;
    private int _continuousLayoutNumber;
    private int _continuousRenderingPage = -1;
    private int _continuousCurrent = -1;
    private int? _continuousJump;
    private int? _continuousClickedPage;
    private bool _continuousMode;
    private bool _continuousQueued;
    private bool _continuousNeedsLayout;
    private bool _continuousEditing;
    private bool _searchRevealPending;
    private double? _wheelDestination;
    private readonly DispatcherTimer _wheelTimer = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(15) };

    private PdfPageSurface? ActiveSurface => !_continuousMode ? _surface :
        _visiblePdfPages.TryGetValue(_page, out var page) ? page.Surface : null;

    private void ConfigureSurface(PdfPageSurface surface, int index = -1)
    {
        bool CanUsePage() => index < 0 || _continuousMode && index == _page && _displayedPage == index;
        surface.Scroller = _scroll;
        surface.Tool = _readerTool;
        surface.MarkRequested = (start, length, tool) => { if (CanUsePage()) Mark(start, length, tool); };
        surface.DrawRequested = points =>
        {
            if (!CanUsePage()) return;
            int page = _page;
            _ = MutateAsync(doc => doc.Draw(page, points), page, "已添加手绘标注", false);
        };
        surface.NoteRequested = point => { if (CanUsePage()) AddNote(point); };
        surface.ExistingNoteRequested = note => { if (CanUsePage()) EditNote(note); };
        surface.FieldRequested = field => { if (CanUsePage()) FillField(field); };
        surface.PlaceRequested = point => { if (CanUsePage()) PlaceMark(point); };
        surface.CropRequested = rectangle =>
        {
            if (!CanUsePage()) return;
            int page = _page;
            _ = MutateAsync(document => document.Crop(page, rectangle), page, "已裁剪页面", true);
        };
        surface.SelectionChanged += () =>
        {
            if (surface == ActiveSurface) UpdateControls();
        };
        surface.ContextMenu = CreatePageMenu();
        if (index < 0) return;
        void Activate()
        {
            if (_busy || !_continuousMode || _disposed || _continuousClickedPage == index) return;
            if (ActiveSurface is { } previous && previous != surface) previous.ClearSelection();
            _continuousClickedPage = index;
            SetContinuousPage(index);
        }
        surface.PreviewMouseLeftButtonDown += (_, _) => Activate();
        surface.PreviewMouseRightButtonDown += (_, _) => Activate();
    }

    private void InitializeContinuousView()
    {
        _continuousMode = true;
        _continuous.ViewChanged += QueueContinuousRefresh;
        _wheelTimer.Tick += (_, _) => StepContinuousWheel();
        Unloaded += (_, _) =>
        {
            StopContinuousWheel();
            CancelContinuousRender();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (!_continuousMode) return;
            if (!IsVisible)
            {
                StopContinuousWheel();
                CancelContinuousRender();
            }
            else QueueContinuousRefresh();
        };
    }

    private void SwitchPageLayout()
    {
        if (_busy || _document == null) return;
        bool continuous = !_continuousMode;
        if (!continuous) CloseContinuousView();
        _continuousMode = continuous;
        if (!_continuousMode)
        {
            _scroll.CanContentScroll = false;
            _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _scroll.PanningMode = PanningMode.None;
            _scroll.Content = _paper;
        }
        RequestRender(true);
    }

    private void CloseContinuousView()
    {
        StopContinuousWheel();
        CancelContinuousRender();
        _visiblePdfPages.Clear();
        _continuous.ResetViews();
        _continuousDocument = null;
        _continuousCurrent = -1;
        _continuousJump = null;
        _continuousClickedPage = null;
        _continuousNeedsLayout = true;
    }

    private void InvalidateContinuousDocument()
    {
        if (!_continuousMode) return;
        StopContinuousWheel();
        CancelContinuousRender();
        _continuousEditing = true;
        _snapshot = null;
        _displayedPage = -1;
        foreach (var visible in _visiblePdfPages.Values) visible.Surface.IsEnabled = false;
    }

    private void RequestContinuous(bool explicitPage)
    {
        if (_document is not { } document) return;
        if (_scroll.Content != _continuous)
        {
            _scroll.CanContentScroll = true;
            _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Visible;
            _scroll.PanningMode = PanningMode.VerticalFirst;
            _scroll.Content = _continuous;
        }
        if (_continuousDocument != document || _continuousEditing)
        {
            if (_continuousEditing && !explicitPage && _continuous.Count == _pageTotal)
                _continuousClickedPage = null;
            else explicitPage = true;
            _continuousDocument = document;
            _continuousEditing = false;
            _continuous.ResetViews();
            _visiblePdfPages.Clear();
            _continuousCurrent = -1;
            _continuousNeedsLayout = true;
        }
        if (explicitPage)
        {
            StopContinuousWheel();
            _continuousJump = _page;
            _continuousClickedPage = _page;
            _snapshot = null;
            _displayedPage = -1;
            foreach (var visible in _visiblePdfPages.Values) visible.Surface.ClearSelection();
        }
        _continuousNeedsLayout = true;
        QueueContinuousRefresh();
    }

    private void QueueContinuousRefresh()
    {
        if (_continuousQueued || _disposed || !_continuousMode || !IsLoaded) return;
        _continuousQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _continuousQueued = false;
            RefreshContinuousViewport();
        });
    }

    private void RefreshContinuousViewport()
    {
        if (_disposed || !_continuousMode || _busy || !IsVisible || _continuousDocument != _document || _document == null) return;
        var viewport = new Size(_continuous.ViewportWidth, _continuous.ViewportHeight);
        if (viewport.Width < 5 || viewport.Height < 5) return;
        if (_continuousNeedsLayout || viewport != _continuousViewport || _continuous.Count != _pageTotal)
        {
            var (anchor, fraction) = _continuous.Count > 0 ? _continuous.CaptureAnchor() : (_page, 0d);
            if (_continuousJump is int pending) { anchor = pending; fraction = 0; }
            _continuousViewport = viewport;
            _continuousNeedsLayout = false;
            _continuousLayoutNumber++;
            CancelContinuousRender();
            _continuous.SetLayout(_pageTotal, ViewSize(_continuousEstimate), _pageSizes.Select(entry =>
                new KeyValuePair<int, Size>(entry.Key, ViewSize(entry.Value))), anchor, fraction);
        }
        if (_continuousJump is int requested)
        {
            _continuous.JumpTo(requested);
            _continuousJump = null;
        }

        double top = _continuous.VerticalOffset;
        double bottom = top + viewport.Height;
        int adjacentStart = _continuous.PageAt(Math.Max(0, top - Math.Min(320, viewport.Height * .45)));
        int adjacentEnd = _continuous.PageAt(bottom + Math.Min(320, viewport.Height * .45));
        int visibleStart = _continuous.PageAt(top + _continuous.TopInset + 1);
        int visibleEnd = _continuous.PageAt(bottom - 1);
        int preferred = _continuous.PageAt(top + _continuous.TopInset + Math.Min(viewport.Height * .24, _continuous.PageSize(visibleStart).Height * .3));
        if (_continuous.TowardEnd && visibleEnd == _pageTotal - 1) preferred = _pageTotal - 1;
        if (_continuousClickedPage is { } chosen && chosen >= visibleStart && chosen <= visibleEnd)
            preferred = chosen;
        else _continuousClickedPage = null;
        if (Mouse.Captured is PdfPageSurface capture)
        {
            foreach (var (index, visible) in _visiblePdfPages)
                if (visible.Surface == capture) { preferred = index; break; }
        }
        int first = Math.Min(visibleStart, Math.Max(adjacentStart, preferred - 6));
        int last = Math.Max(visibleEnd, Math.Min(adjacentEnd, preferred + 6));
        for (int page = first; page <= last; page++)
            if (!_visiblePdfPages.ContainsKey(page)) RealizeContinuousPage(page);
        foreach (int page in _visiblePdfPages.Keys.ToArray())
        {
            if (page >= first && page <= last || _visiblePdfPages[page].Surface.IsMouseCaptured) continue;
            _continuous.Release(page);
            _visiblePdfPages.Remove(page);
            if (_continuousRenderingPage == page) CancelContinuousRender();
        }
        SetContinuousPage(preferred);
        if (_searchRevealPending && _visiblePdfPages.TryGetValue(preferred, out var current))
            ApplyContinuousSearchHit(preferred, current.Surface);
        QueueNextPageBitmap(visibleStart, visibleEnd);
    }

    private void RealizeContinuousPage(int index)
    {
        var surface = new PdfPageSurface { Focusable = true, PlaceholderPageNumber = index + 1 };
        ConfigureSurface(surface, index);
        AutomationProperties.SetName(surface, $"PDF 第 {index + 1} 页");
        if (_thumbnailCache.TryGetValue(index, out var thumbnail)) surface.PlaceholderImage = thumbnail;
        var frame = new Border
        {
            Child = surface, Background = Brushes.White, BorderBrush = Brushes.White, SnapsToDevicePixels = true,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 12, ShadowDepth = 2, Direction = 270, Opacity = .15,
                RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance
            }
        };
        var visible = new VisiblePdfPage(surface);
        _visiblePdfPages.Add(index, visible);
        _continuous.Attach(index, frame);
    }

    private void SetContinuousPage(int page)
    {
        if (_continuousCurrent == page && _page == page) return;
        _continuousCurrent = _page = page;
        _snapshot = _visiblePdfPages.TryGetValue(page, out var visible) ? visible.Snapshot : null;
        _displayedPage = _snapshot == null ? -1 : page;
        UpdatePageNavigation();
    }

    private void QueueNextPageBitmap(int visibleStart, int visibleEnd)
    {
        if (_continuousRender != null || _document is not { } document) return;
        foreach (var (page, visible) in _visiblePdfPages.OrderBy(item =>
            item.Key == _page ? -1 : item.Key >= visibleStart && item.Key <= visibleEnd ? 0 : 1)
            .ThenBy(item => Math.Abs(item.Key - _page)))
        {
            if (visible.Unavailable || visible.RenderedLayout == _continuousLayoutNumber) continue;
            var source = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            _continuousRender = source;
            _continuousRenderingPage = page;
            _ = RenderContinuousPageAsync(document, page, visible, _continuousLayoutNumber, source);
            return;
        }
    }

    private void CancelContinuousRender()
    {
        Cancel(ref _continuousRender);
        _continuousRenderingPage = -1;
    }

    private async Task RenderContinuousPageAsync(PdfDocument document, int page, VisiblePdfPage visible, int layout, CancellationTokenSource job)
    {
        CancellationToken token = job.Token;
        try
        {
            if (!_pageSizes.TryGetValue(page, out var points))
            {
                points = await Task.Run(() => document.PageSize(page), token);
                token.ThrowIfCancellationRequested();
                if (_disposed) return;
                _pageSizes[page] = points;
                double offsetDelta;
                if (page == 0 && _continuousEstimate != points)
                {
                    double offset = _continuous.VerticalOffset;
                    var (anchor, fraction) = _continuous.CaptureAnchor();
                    _continuousEstimate = points;
                    _continuous.SetLayout(_pageTotal, ViewSize(points), _pageSizes.Select(entry =>
                        new KeyValuePair<int, Size>(entry.Key, ViewSize(entry.Value))), anchor, fraction);
                    offsetDelta = _continuous.VerticalOffset - offset;
                }
                else offsetDelta = _continuous.LearnPageSize(page, ViewSize(points));
                if (_wheelDestination is double target) _wheelDestination = target + offsetDelta;
            }
            Size size = ViewSize(points);
            var dpi = VisualTreeHelper.GetDpi(this);
            double pixelWidth = Math.Max(1, size.Width * dpi.DpiScaleX);
            double pixelHeight = Math.Max(1, size.Height * dpi.DpiScaleY);
            double scale = Math.Min(1, Math.Sqrt(4_000_000 / (pixelWidth * pixelHeight)));
            var snapshot = await Task.Run(() => document.Render(page, pixelWidth * scale, pixelHeight * scale, true, token), token);
            if (token.IsCancellationRequested || _disposed || layout != _continuousLayoutNumber) return;
            visible.Snapshot = snapshot;
            visible.RenderedLayout = layout;
            visible.Surface.Present(snapshot, false);
            if (_page == page)
            {
                _snapshot = snapshot;
                _displayedPage = page;
                UpdateControls();
            }
            _screenMessage.Visibility = Visibility.Collapsed;
            ApplyContinuousSearchHit(page, visible.Surface);
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested && !_disposed)
            {
                visible.Unavailable = true;
                visible.Surface.PlaceholderError = "无法渲染此页";
                visible.Surface.InvalidateVisual();
                _screenMessage.Visibility = Visibility.Collapsed;
                if (_page == page) Status(error.Message);
            }
        }
        finally
        {
            if (ReferenceEquals(_continuousRender, job))
            {
                _continuousRender = null;
                _continuousRenderingPage = -1;
                job.Dispose();
            }
            QueueContinuousRefresh();
        }
    }

    private void ApplyContinuousSearchHit(int page, PdfPageSurface surface)
    {
        PdfHit? match = _activeHit;
        surface.Find(match is { } hit && hit.Page == page ? (hit.Start, hit.Length) : null);
        if (!_searchRevealPending || _continuousJump.HasValue || match is not { } current || current.Page != page || _page != page) return;
        if (surface.SearchBounds().IsEmpty) return;
        _searchRevealPending = false;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (_disposed || !_continuousMode || _activeHit != match || surface != ActiveSurface) return;
            Rect box = surface.SearchBounds();
            if (!box.IsEmpty)
            {
                box.Inflate(22, 17);
                surface.BringIntoView(box);
                if (_continuous.TopInset > 0)
                {
                    double y = _continuous.PageTop(page) + box.Top - _continuous.VerticalOffset;
                    if (y < _continuous.TopInset) _continuous.SetVerticalOffset(_continuous.VerticalOffset - (_continuous.TopInset - y));
                }
            }
        });
    }

    private void ContinuousWheel(int delta, bool horizontally)
    {
        _continuousClickedPage = null;
        if (horizontally)
        {
            StopContinuousWheel();
            _continuous.SetHorizontalOffset(_continuous.HorizontalOffset - delta / 120d * 112);
            return;
        }
        int lines = SystemParameters.WheelScrollLines;
        if (lines == 0) return;
        double distance = delta / 120d * (lines < 0 ? _continuous.ViewportHeight * .87 : Math.Min(24, lines) * 37.5);
        if (!Theme.Motion || Math.Abs(delta) < 120)
        {
            StopContinuousWheel();
            _continuous.SetVerticalOffset(_continuous.VerticalOffset - distance);
            return;
        }
        _wheelDestination = Math.Clamp((_wheelDestination ?? _continuous.VerticalOffset) - distance,
            0, Math.Max(0, _continuous.ExtentHeight - _continuous.ViewportHeight));
        if (!_wheelTimer.IsEnabled) _wheelTimer.Start();
    }

    private void StepContinuousWheel()
    {
        if (_wheelDestination is not { } target || _disposed || !_continuousMode) { StopContinuousWheel(); return; }
        target = Math.Clamp(target, 0, Math.Max(0, _continuous.ExtentHeight - _continuous.ViewportHeight));
        double distance = target - _continuous.VerticalOffset;
        if (Math.Abs(distance) < 1)
        {
            _continuous.SetVerticalOffset(target);
            StopContinuousWheel();
        }
        else _continuous.SetVerticalOffset(_continuous.VerticalOffset + distance * .30);
    }

    private void StopContinuousWheel()
    {
        _wheelTimer.Stop();
        _wheelDestination = null;
    }
}
