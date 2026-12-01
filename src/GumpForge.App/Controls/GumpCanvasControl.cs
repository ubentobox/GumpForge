using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using GumpForge.App.ViewModels;
using GumpForge.App.Helpers;
using GumpForge.App.Services;
using GumpForge.Core.Commands;
using GumpForge.Core.Models;
using System.Globalization;
using System.Text.RegularExpressions;

namespace GumpForge.App.Controls;

/// <summary>
/// Custom canvas control for rendering gump elements with full interaction:
/// - Grid, rulers, center crosshair
/// - Element rendering with selection handles
/// - Click/shift-click/marquee selection
/// - Drag to move, resize handles
/// - Pan (middle mouse) and zoom (Ctrl+wheel)
/// - Arrow key nudge
/// </summary>
public class GumpCanvasControl : Control
{
    private CanvasViewModel? _vm;
    private Point _dragStart;
    private Point _dragElementStart;
    private bool _isDragging;
    private bool _isMarquee;
    private Rect _marqueeRect;
    private GumpElement? _dragTarget;
    private int _resizeHandle = -1; // -1 = none, 0=TL, 1=T, 2=TR, 3=R, 4=BR, 5=B, 6=BL, 7=L
    private int _resizeStartW;
    private int _resizeStartH;

    // Canvas offset (centering the workspace in the control)
    private double _offsetX;
    private double _offsetY;

    // Smart guides — alignment lines shown during drag
    private const int GuideSnapThreshold = 5;
    private readonly List<double> _guideHorizontal = []; // Y positions in canvas coords
    private readonly List<double> _guideVertical = [];   // X positions in canvas coords

    // Debounce flag — prevents thousands of queued InvalidateVisual calls
    private volatile bool _invalidatePending;

    public GumpCanvasControl()
    {
        Focusable = true;
        ClipToBounds = true;
    }

    /// <summary>
    /// Schedules a single repaint. Multiple calls before the next render
    /// are coalesced into one, preventing UI freeze from cascade storms.
    /// </summary>
    private void RequestRepaint()
    {
        if (_invalidatePending) return;
        _invalidatePending = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _invalidatePending = false;
            InvalidateVisual();
        }, Avalonia.Threading.DispatcherPriority.Render);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is CanvasViewModel vm)
        {
            AttachViewModel(vm);
            RequestRepaint();
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        AttachViewModel(DataContext as CanvasViewModel);
    }

    private void AttachViewModel(CanvasViewModel? nextVm)
    {
        if (ReferenceEquals(nextVm, _vm))
        {
            if (_vm is not null) RequestRepaint();
            return;
        }

        if (_vm is not null)
            _vm.RepaintRequested -= RequestRepaint;

        _vm = nextVm;
        if (_vm is null) return;

        // Repaint when explicit repaint is requested (e.g. Script Analyzer render or asset load finished)
        _vm.RepaintRequested += RequestRepaint;

        // Repaint when ViewModel properties change (zoom, pan, grid, document swap)
        _vm.PropertyChanged += (_, args) =>
        {
            // If the Document was swapped (e.g., by ApplyCode), re-subscribe
            if (args.PropertyName == nameof(CanvasViewModel.Document))
                SubscribeToDocument(_vm.Document);
            RequestRepaint();
        };

        // Repaint when selection changes
        _vm.Selection.PropertyChanged += (_, _) => RequestRepaint();

        // Repaint when undo/redo stack changes (element moves, adds, deletes)
        _vm.UndoStack.PropertyChanged += (_, _) => RequestRepaint();

        // Watch document pages for element add/remove
        SubscribeToDocument(_vm.Document);
        RequestRepaint();
    }

    private void SubscribeToDocument(GumpDocument doc)
    {
        doc.Pages.CollectionChanged += (_, _) =>
        {
            foreach (var page in doc.Pages)
                SubscribeToPage(page);
            RequestRepaint();
        };

        foreach (var page in doc.Pages)
            SubscribeToPage(page);
    }

    private void SubscribeToPage(GumpPage page)
    {
        page.Elements.CollectionChanged += (_, args) =>
        {
            // Subscribe to newly added elements
            if (args.NewItems is not null)
                foreach (GumpElement el in args.NewItems)
                    el.PropertyChanged += OnElementPropertyChanged;
            RequestRepaint();
        };

        // Subscribe to all existing elements
        foreach (var el in page.Elements)
            el.PropertyChanged += OnElementPropertyChanged;
    }

    private void OnElementPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        RequestRepaint();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var bounds = Bounds;
        if (bounds.Width <= 0 || bounds.Height <= 0) return;

        _vm = DataContext as CanvasViewModel;
        if (_vm is null) return;

        var doc = _vm.Document;
        double zoom = _vm.Zoom;
        double canvasW = doc.CanvasWidth * zoom;
        double canvasH = doc.CanvasHeight * zoom;

        _offsetX = Math.Max(40, (bounds.Width - canvasW) / 2 + _vm.PanX);
        _offsetY = Math.Max(25, (bounds.Height - canvasH) / 2 + _vm.PanY);

        // Background
        context.FillRectangle(new SolidColorBrush(Color.Parse("#0a0a1a")), bounds);

        var canvasRect = new Rect(_offsetX, _offsetY, canvasW, canvasH);

        // Canvas workspace background
        context.FillRectangle(new SolidColorBrush(Color.Parse("#12122a")), canvasRect);

        // Grid
        if (_vm.ShowGrid)
            DrawGrid(context, canvasW, canvasH, zoom);

        // Center crosshair
        var centerPen = new Pen(new SolidColorBrush(Color.Parse("#252555")), 1);
        context.DrawLine(centerPen, new Point(_offsetX + canvasW / 2, _offsetY),
                                    new Point(_offsetX + canvasW / 2, _offsetY + canvasH));
        context.DrawLine(centerPen, new Point(_offsetX, _offsetY + canvasH / 2),
                                    new Point(_offsetX + canvasW, _offsetY + canvasH / 2));

        // Render elements from page 0 + active page
        RenderElements(context, doc, zoom);

        // Canvas border
        var borderPen = new Pen(new SolidColorBrush(Color.Parse("#e94560")), 1);
        context.DrawRectangle(borderPen, canvasRect);

        // Selection handles
        if (_vm.Selection.HasSelection)
            DrawSelectionHandles(context, zoom);

        // Marquee selection rectangle
        if (_isMarquee)
        {
            var marqueePen = new Pen(new SolidColorBrush(Color.Parse("#e94560")), 1,
                new DashStyle([4, 4], 0));
            var marqueeFill = new SolidColorBrush(Color.FromArgb(30, 233, 69, 96));
            context.FillRectangle(marqueeFill, _marqueeRect);
            context.DrawRectangle(marqueePen, _marqueeRect);
        }

        // Smart alignment guides
        if (_isDragging && (_guideVertical.Count > 0 || _guideHorizontal.Count > 0))
        {
            var guidePen = new Pen(new SolidColorBrush(Color.Parse("#00d4ff")), 1,
                new DashStyle([3, 3], 0));

            foreach (var gx in _guideVertical)
            {
                double screenX = _offsetX + gx * zoom;
                context.DrawLine(guidePen, new Point(screenX, 0), new Point(screenX, Bounds.Height));
            }
            foreach (var gy in _guideHorizontal)
            {
                double screenY = _offsetY + gy * zoom;
                context.DrawLine(guidePen, new Point(0, screenY), new Point(Bounds.Width, screenY));
            }
        }
        // User-defined guide lines (persistent, magenta)
        if (_vm.UserGuidesX.Count > 0 || _vm.UserGuidesY.Count > 0)
        {
            var userGuidePen = new Pen(new SolidColorBrush(Color.FromArgb(180, 255, 100, 200)), 1,
                new DashStyle([6, 4], 0));

            foreach (var gx in _vm.UserGuidesX)
            {
                double screenX = _offsetX + gx * zoom;
                context.DrawLine(userGuidePen, new Point(screenX, _offsetY), new Point(screenX, _offsetY + canvasH));
            }
            foreach (var gy in _vm.UserGuidesY)
            {
                double screenY = _offsetY + gy * zoom;
                context.DrawLine(userGuidePen, new Point(_offsetX, screenY), new Point(_offsetX + canvasW, screenY));
            }
        }

        // Rulers
        if (_vm.ShowRulers)
            DrawRulers(context, canvasW, canvasH, zoom);

        // Origin + size labels
        DrawLabels(context, canvasW, canvasH, doc);
    }

    private void RenderElements(DrawingContext context, GumpDocument doc, double zoom)
    {
        // Page 0 is always visible (base layer in UO gumps)
        var page0 = doc.Pages.FirstOrDefault(p => p.PageNumber == 0);
        if (page0 is not null)
            RenderPageElements(context, page0, zoom);

        // Also render the active page if different from page 0
        int activePageNum = _vm!.ActivePage;
        if (activePageNum != 0)
        {
            var activePage = doc.Pages.FirstOrDefault(p => p.PageNumber == activePageNum);
            if (activePage is not null)
                RenderPageElements(context, activePage, zoom);
        }
    }

    private void RenderPageElements(DrawingContext context, GumpPage page, double zoom)
    {
        var mgr = AssetManager.Instance;
        var alphaRegions = page.Elements.OfType<GumpAlphaRegion>().Where(a => a.IsVisible).ToList();

        foreach (var element in page.Elements)
        {
            if (!element.IsVisible) continue;

            double ex = _offsetX + element.X * zoom;
            double ey = _offsetY + element.Y * zoom;
            double ew = Math.Max(element.Width, 1) * zoom;
            double eh = Math.Max(element.Height, 1) * zoom;
            var elementRect = new Rect(ex, ey, ew, eh);

            var isSelected = _vm!.Selection.SelectedElements.Contains(element);

            switch (element)
            {
                case GumpBackground bg:
                    Draw9SliceBackground(context, bg.GumpId, elementRect, mgr, zoom);
                    if (isSelected)
                    {
                        var selectPen = new Pen(new SolidColorBrush(Color.Parse("#e94560")), 1.5 * zoom);
                        context.DrawRectangle(selectPen, elementRect);
                    }
                    break;
                case GumpImage img:
                    DrawGumpArt(context, img.GumpId, ex, ey, elementRect, "#2a4a3c", $"IMG 0x{img.GumpId:X4}", isSelected, mgr, zoom, img.Hue);
                    break;
                case GumpImageTiled tiled:
                {
                    bool hasAlphaOverlay = alphaRegions.Any(a =>
                        Math.Abs(a.X - tiled.X) <= 4 && Math.Abs(a.Y - tiled.Y) <= 4 &&
                        Math.Abs(a.Width - tiled.Width) <= 8 && Math.Abs(a.Height - tiled.Height) <= 8)
                        || tiled.GumpId == 2624;
                    if (hasAlphaOverlay)
                    {
                        using (context.PushOpacity(0.55))
                        {
                            DrawTiledGumpArt(context, tiled.GumpId, elementRect, isSelected, mgr, zoom);
                        }
                    }
                    else
                    {
                        DrawTiledGumpArt(context, tiled.GumpId, elementRect, isSelected, mgr, zoom);
                    }
                    break;
                }
                case GumpButton btn:
                    DrawGumpArt(context, btn.NormalId, ex, ey, elementRect, "#5c1a3a", $"BTN {btn.ButtonId}", isSelected, mgr, zoom);
                    break;
                case GumpCheck chk:
                    DrawGumpArt(context, chk.InitialState ? chk.ActiveId : chk.InactiveId, ex, ey, elementRect, "#3a3a1a", "☐ Check", isSelected, mgr, zoom);
                    break;
                case GumpRadio radio:
                    DrawGumpArt(context, radio.InitialState ? radio.ActiveId : radio.InactiveId, ex, ey, elementRect, "#3a3a1a", "◉ Radio", isSelected, mgr, zoom);
                    break;
                case GumpLabel label:
                    DrawLabelElement(context, ex, ey, zoom, label, isSelected);
                    break;
                case GumpLabelCropped cropped:
                    DrawCroppedLabelElement(context, elementRect, zoom, cropped, isSelected);
                    break;
                case GumpHtml html:
                    DrawHtmlElement(context, elementRect, html, isSelected, mgr, zoom);
                    break;
                case GumpHtmlLocalized htmlLoc:
                    DrawHtmlLocalizedElement(context, elementRect, htmlLoc, isSelected, mgr, zoom);
                    break;
                case GumpAlphaRegion:
                    if (isSelected)
                    {
                        var alphaFill = new SolidColorBrush(Color.FromArgb(40, 100, 100, 180));
                        context.FillRectangle(alphaFill, elementRect);
                        DrawSelectedBorder(context, elementRect);
                    }
                    break;
                case GumpTextEntry entry:
                    DrawTextEntryElement(context, elementRect, entry, isSelected, mgr, zoom);
                    break;
                case GumpItem item:
                    DrawStaticItemArt(context, item.ItemId, ex, ey, elementRect, isSelected, mgr, zoom, item.Hue);
                    break;
                case GumpGroup group:
                    // Draw group bounding box with dashed border
                    var groupFill = new SolidColorBrush(Color.FromArgb(20, 233, 69, 96));
                    context.FillRectangle(groupFill, elementRect);
                    var groupBorder = new Pen(new SolidColorBrush(Color.Parse(isSelected ? "#e94560" : "#666")),
                        isSelected ? 2 : 1, new DashStyle([6, 3], 0));
                    context.DrawRectangle(groupBorder, elementRect);

                    // Draw group label
                    var grpTypeface = new Typeface("Inter, Segoe UI");
                    var grpText = new FormattedText($"⬚ {group.Name} ({group.Children.Count})",
                        CultureInfo.InvariantCulture, FlowDirection.LeftToRight, grpTypeface, 9,
                        new SolidColorBrush(Color.Parse("#e94560")));
                    context.DrawText(grpText, new Point(elementRect.X + 4, elementRect.Y + 2));

                    // Render children within the group
                    foreach (var child in group.Children)
                    {
                        if (!child.IsVisible) continue;
                        double cx = _offsetX + child.X * zoom;
                        double cy = _offsetY + child.Y * zoom;
                        double cw = Math.Max(child.Width, 1) * zoom;
                        double ch = Math.Max(child.Height, 1) * zoom;
                        var childRect = new Rect(cx, cy, cw, ch);
                        var childSelected = _vm!.Selection.SelectedElements.Contains(child);

                        switch (child)
                        {
                            case GumpImage cImg:
                                DrawGumpArt(context, cImg.GumpId, cx, cy, childRect, "#2a4a3c", $"IMG 0x{cImg.GumpId:X4}", childSelected, mgr, zoom, cImg.Hue);
                                break;
                            case GumpBackground cBg:
                                Draw9SliceBackground(context, cBg.GumpId, childRect, mgr, zoom);
                                if (childSelected)
                                {
                                    var selectPen = new Pen(new SolidColorBrush(Color.Parse("#e94560")), 1.5 * zoom);
                                    context.DrawRectangle(selectPen, childRect);
                                }
                                break;
                            case GumpButton cBtn:
                                DrawGumpArt(context, cBtn.NormalId, cx, cy, childRect, "#5c1a3a", $"BTN {cBtn.ButtonId}", childSelected, mgr, zoom);
                                break;
                            case GumpLabel cLbl:
                                DrawLabelElement(context, cx, cy, zoom, cLbl, childSelected);
                                break;
                            default:
                                DrawElementBox(context, childRect, "#2a2a2a", child.ElementType, childSelected);
                                break;
                        }
                    }

                    if (isSelected) DrawSelectedBorder(context, elementRect);
                    break;
                default:
                    DrawElementBox(context, elementRect, "#2a2a2a", element.ElementType, isSelected);
                    break;
            }

            // Template Preview Diff Overlay outlines
            if (_vm.HighlightAddedIds.Contains(element.Id))
            {
                var addedPen = new Pen(new SolidColorBrush(Color.Parse("#22c55e")), 2.0);
                context.DrawRectangle(addedPen, elementRect.Inflate(1));
            }
            else if (_vm.HighlightModifiedIds.Contains(element.Id))
            {
                var modPen = new Pen(new SolidColorBrush(Color.Parse("#f59e0b")), 1.75);
                context.DrawRectangle(modPen, elementRect.Inflate(1));
            }
            else if (_vm.HighlightOptedOutIds.Contains(element.Id))
            {
                var optPen = new Pen(new SolidColorBrush(Color.Parse("#ef4444")), 1.5, new DashStyle([4, 3], 0));
                context.DrawRectangle(optPen, elementRect.Inflate(1));
            }

            // Lock indicator overlay
            if (element.IsLocked && isSelected)
            {
                var lockBg = new SolidColorBrush(Color.FromArgb(200, 30, 30, 40));
                var lockRect = new Rect(elementRect.Right - 16 * zoom, elementRect.Top, 16 * zoom, 16 * zoom);
                context.FillRectangle(lockBg, lockRect);
                var lockPen = new Pen(new SolidColorBrush(Color.Parse("#e94560")), 1);
                context.DrawRectangle(lockPen, lockRect);

                // Draw a small "L" for locked
                var lockText = new FormattedText("🔒", System.Globalization.CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight, Typeface.Default, 9 * zoom, new SolidColorBrush(Color.Parse("#e94560")));
                context.DrawText(lockText, new Point(lockRect.X + 1, lockRect.Y));
            }
        }
    }

    private void Draw9SliceBackground(DrawingContext context, int baseGumpId, Rect rect, AssetManager mgr, double zoom)
    {
        var tl = mgr.IsLoaded ? mgr.GetBitmap(baseGumpId) : null;
        var t  = mgr.IsLoaded ? mgr.GetBitmap(baseGumpId + 1) : null;
        var tr = mgr.IsLoaded ? mgr.GetBitmap(baseGumpId + 2) : null;
        var l  = mgr.IsLoaded ? mgr.GetBitmap(baseGumpId + 3) : null;
        var c  = mgr.IsLoaded ? mgr.GetBitmap(baseGumpId + 4) : null;
        var r  = mgr.IsLoaded ? mgr.GetBitmap(baseGumpId + 5) : null;
        var bl = mgr.IsLoaded ? mgr.GetBitmap(baseGumpId + 6) : null;
        var b  = mgr.IsLoaded ? mgr.GetBitmap(baseGumpId + 7) : null;
        var br = mgr.IsLoaded ? mgr.GetBitmap(baseGumpId + 8) : null;

        if (tl == null || t == null || tr == null || l == null || c == null || r == null || bl == null || b == null || br == null)
        {
            // Fallback: solid color box with border
            context.FillRectangle(new SolidColorBrush(Color.Parse("#1a1a2e")), rect);
            var fallbackBorder = new Pen(new SolidColorBrush(Color.Parse("#3f3f5f")), 1.5 * zoom);
            context.DrawRectangle(fallbackBorder, rect);
            return;
        }

        double wTL = tl.Size.Width * zoom;
        double hTL = tl.Size.Height * zoom;
        double wTR = tr.Size.Width * zoom;
        double hTR = tr.Size.Height * zoom;
        double wBL = bl.Size.Width * zoom;
        double hBL = bl.Size.Height * zoom;
        double wBR = br.Size.Width * zoom;
        double hBR = br.Size.Height * zoom;

        double hT = t.Size.Height * zoom;
        double wL = l.Size.Width * zoom;
        double wR = r.Size.Width * zoom;
        double hB = b.Size.Height * zoom;

        double x = rect.X;
        double y = rect.Y;
        double w = rect.Width;
        double h = rect.Height;

        // Draw Center first so edges and corners overlap cleanly on small backgrounds
        DrawTiledImageSegment(context, c, new Rect(x + wL, y + hT, Math.Max(0, w - wL - wR), Math.Max(0, h - hT - hB)), zoom);

        // Draw Edges
        DrawTiledImageSegment(context, t, new Rect(x + wTL, y, Math.Max(0, w - wTL - wTR), hT), zoom);
        DrawTiledImageSegment(context, b, new Rect(x + wBL, y + h - hB, Math.Max(0, w - wBL - wBR), hB), zoom);
        DrawTiledImageSegment(context, l, new Rect(x, y + hTL, wL, Math.Max(0, h - hTL - hBL)), zoom);
        DrawTiledImageSegment(context, r, new Rect(x + w - wR, y + hTR, wR, Math.Max(0, h - hTR - hBR)), zoom);

        // Draw Corners
        context.DrawImage(tl, new Rect(x, y, wTL, hTL));
        context.DrawImage(tr, new Rect(x + w - wTR, y, wTR, hTR));
        context.DrawImage(bl, new Rect(x, y + h - hBL, wBL, hBL));
        context.DrawImage(br, new Rect(x + w - wBR, y + h - hBR, wBR, hBR));
    }

    private void DrawTiledImageSegment(DrawingContext context, Avalonia.Media.Imaging.Bitmap bitmap, Rect destRect, double zoom)
    {
        if (destRect.Width <= 0 || destRect.Height <= 0) return;

        double tileW = bitmap.Size.Width * zoom;
        double tileH = bitmap.Size.Height * zoom;
        if (tileW <= 0 || tileH <= 0) return;

        using (context.PushClip(destRect))
        {
            for (double tx = destRect.X; tx < destRect.Right; tx += tileW)
            {
                for (double ty = destRect.Y; ty < destRect.Bottom; ty += tileH)
                {
                    context.DrawImage(bitmap, new Rect(tx, ty, tileW, tileH));
                }
            }
        }
    }

    /// <summary>
    /// Draws a gump art bitmap at its native dimensions if available, otherwise falls back to a colored box.
    /// </summary>
    private void DrawGumpArt(DrawingContext context, int gumpId, double ex, double ey, Rect fallbackRect, string fallbackColor,
        string label, bool selected, AssetManager mgr, double zoom, int hue = 0)
    {
        var bitmap = mgr.IsLoaded
            ? (hue > 0 ? mgr.GetHuedBitmap(gumpId, hue) : mgr.GetBitmap(gumpId))
            : null;

        Rect drawRect;
        if (bitmap is not null)
        {
            // Always draw UO gump art at its exact native dimensions from gumpart.mul
            drawRect = new Rect(ex, ey, bitmap.Size.Width * zoom, bitmap.Size.Height * zoom);
            context.DrawImage(bitmap, drawRect);
        }
        else
        {
            drawRect = new Rect(ex, ey, Math.Max(fallbackRect.Width, 20 * zoom), Math.Max(fallbackRect.Height, 20 * zoom));
            context.FillRectangle(new SolidColorBrush(Color.Parse(fallbackColor)), drawRect);
            var fallbackPen = new Pen(new SolidColorBrush(Color.Parse("#555")), 1);
            context.DrawRectangle(fallbackPen, drawRect);
        }

        if (selected)
        {
            var borderPen = new Pen(new SolidColorBrush(Color.Parse("#e94560")), 2);
            context.DrawRectangle(borderPen, drawRect);
        }

        if (bitmap is null)
        {
            var typeface = new Typeface("Inter, Segoe UI");
            var fontSize = Math.Min(11, drawRect.Height / 2);
            if (fontSize > 5)
            {
                var text = new FormattedText(label, CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, typeface, fontSize,
                    new SolidColorBrush(Color.Parse("#bbb")));
                double tx = drawRect.X + (drawRect.Width - text.Width) / 2;
                double ty = drawRect.Y + (drawRect.Height - text.Height) / 2;
                context.DrawText(text, new Point(tx, ty));
            }
        }
    }

    /// <summary>
    /// Draws static item art from art.mul / artLegacyMUL.uop for GumpItem (AddItem).
    /// </summary>
    private void DrawStaticItemArt(DrawingContext context, int itemId, double ex, double ey, Rect fallbackRect,
        bool selected, AssetManager mgr, double zoom, int hue = 0)
    {
        var bitmap = mgr.IsLoaded ? mgr.GetStaticArtBitmap(itemId, hue) : null;

        if (bitmap is not null)
        {
            var drawRect = new Rect(ex, ey, bitmap.Size.Width * zoom, bitmap.Size.Height * zoom);
            context.DrawImage(bitmap, drawRect);
            if (selected)
            {
                var borderPen = new Pen(new SolidColorBrush(Color.Parse("#e94560")), 2);
                context.DrawRectangle(borderPen, drawRect);
            }
            return;
        }

        // Fallback if art.mul is not available in the client folder
        DrawGumpArt(context, itemId, ex, ey, fallbackRect, "#3a2a1a", $"Item 0x{itemId:X4}", selected, mgr, zoom, hue);
    }

    /// <summary>
    /// Draws a gump art bitmap tiled (repeated) to fill the target rect.
    /// This matches UO's AddImageTiled behavior.
    /// </summary>
    private void DrawTiledGumpArt(DrawingContext context, int gumpId, Rect rect, bool selected,
        AssetManager mgr, double zoom)
    {
        var bitmap = mgr.IsLoaded ? mgr.GetBitmap(gumpId) : null;

        if (bitmap is not null)
        {
            double srcW = bitmap.Size.Width;
            double srcH = bitmap.Size.Height;

            if (srcW > 0 && srcH > 0)
            {
                using (context.PushClip(rect))
                {
                    for (double ty = rect.Top; ty < rect.Bottom; ty += srcH * zoom)
                    {
                        for (double tx = rect.Left; tx < rect.Right; tx += srcW * zoom)
                        {
                            double drawW = Math.Min(srcW * zoom, rect.Right - tx);
                            double drawH = Math.Min(srcH * zoom, rect.Bottom - ty);
                            var tileRect = new Rect(tx, ty, drawW, drawH);

                            if (drawW < srcW * zoom || drawH < srcH * zoom)
                            {
                                var srcRect = new Rect(0, 0, drawW / zoom, drawH / zoom);
                                context.DrawImage(bitmap, srcRect, tileRect);
                            }
                            else
                            {
                                context.DrawImage(bitmap, tileRect);
                            }
                        }
                    }
                }
            }
        }
        else
        {
            context.FillRectangle(new SolidColorBrush(Color.Parse("#2a4a3c")), rect);
            var fallbackPen = new Pen(new SolidColorBrush(Color.Parse("#555")), 1);
            context.DrawRectangle(fallbackPen, rect);
        }

        if (selected)
        {
            var borderPen = new Pen(new SolidColorBrush(Color.Parse("#e94560")), 2);
            context.DrawRectangle(borderPen, rect);
        }
    }

    private void DrawHtmlElement(DrawingContext context, Rect rect, GumpHtml html, bool selected, AssetManager mgr, double zoom)
    {
        DrawFormattedUoHtml(context, rect, html.Text ?? string.Empty, html.HasBackground, html.HasScrollbar,
            Color.FromRgb(220, 220, 210), selected, mgr, zoom);
    }

    private void DrawHtmlLocalizedElement(DrawingContext context, Rect rect, GumpHtmlLocalized htmlLoc, bool selected, AssetManager mgr, double zoom)
    {
        string rawText = mgr.GetClilocText(htmlLoc.ClilocId) ?? $"Cliloc #{htmlLoc.ClilocId}";
        if (!string.IsNullOrEmpty(htmlLoc.Args))
        {
            var argParts = htmlLoc.Args.Split(['\t', '~'], StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < argParts.Length; i++)
            {
                string part = argParts[i].Trim();
                if (part.StartsWith('#') && int.TryParse(part.AsSpan(1), out int nestedCliloc))
                {
                    part = mgr.GetClilocText(nestedCliloc) ?? part;
                }
                rawText = Regex.Replace(rawText, $@"~{i + 1}_[^~]*~", part, RegexOptions.IgnoreCase);
            }
        }

        Color defaultColor = AssetManager.ColorFromRgb555(htmlLoc.Color, Color.FromRgb(220, 220, 210));
        DrawFormattedUoHtml(context, rect, rawText, htmlLoc.HasBackground, htmlLoc.HasScrollbar, defaultColor, selected, mgr, zoom);
    }

    private void DrawFormattedUoHtml(DrawingContext context, Rect rect, string rawHtml, bool hasBackground,
        bool hasScrollbar, Color defaultTextColor, bool selected, AssetManager mgr, double zoom)
    {
        if (hasBackground)
        {
            if (mgr.IsLoaded && mgr.HasGump(9350))
            {
                Draw9SliceBackground(context, 9350, rect, mgr, zoom);
            }
            else
            {
                context.FillRectangle(new SolidColorBrush(Color.Parse("#d8d0c0")), rect);
                var bgBorder = new Pen(new SolidColorBrush(Color.Parse("#5a5040")), 1 * zoom);
                context.DrawRectangle(bgBorder, rect);
            }
            if (defaultTextColor == Color.FromRgb(220, 220, 210))
                defaultTextColor = Color.FromRgb(20, 20, 20);
        }

        double scrollbarWidth = hasScrollbar ? 14 * zoom : 0;
        if (hasScrollbar && rect.Width > scrollbarWidth)
        {
            var scrollRect = new Rect(rect.Right - scrollbarWidth, rect.Top, scrollbarWidth, rect.Height);
            context.FillRectangle(new SolidColorBrush(Color.FromArgb(140, 40, 35, 30)), scrollRect);
            var thumbRect = new Rect(scrollRect.X + 2 * zoom, scrollRect.Y + 2 * zoom, Math.Max(2, scrollRect.Width - 4 * zoom), Math.Min(20 * zoom, Math.Max(4, scrollRect.Height - 4 * zoom)));
            context.FillRectangle(new SolidColorBrush(Color.Parse("#8a7a6a")), thumbRect);
        }

        if (!string.IsNullOrEmpty(rawHtml))
        {
            Color textColor = defaultTextColor;
            TextAlignment alignment = TextAlignment.Left;
            bool isBold = false;

            // Check alignment tags
            if (Regex.IsMatch(rawHtml, @"<\s*(CENTER|DIV\s+ALIGN\s*=\s*""?CENTER""?|P\s+ALIGN\s*=\s*""?CENTER""?)", RegexOptions.IgnoreCase))
                alignment = TextAlignment.Center;
            else if (Regex.IsMatch(rawHtml, @"<\s*(RIGHT|DIV\s+ALIGN\s*=\s*""?RIGHT""?|P\s+ALIGN\s*=\s*""?RIGHT""?)", RegexOptions.IgnoreCase))
                alignment = TextAlignment.Right;

            if (Regex.IsMatch(rawHtml, @"<\s*B\s*>", RegexOptions.IgnoreCase))
                isBold = true;

            // Check <BASEFONT COLOR=...> or <FONT COLOR=...>
            var colorMatch = Regex.Match(rawHtml, @"COLOR\s*=\s*""?#?([0-9A-Fa-f]{6}|[A-Za-z]+)""?", RegexOptions.IgnoreCase);
            if (colorMatch.Success)
            {
                string colorVal = colorMatch.Groups[1].Value;
                if (colorVal.Length == 6 && uint.TryParse(colorVal, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint hexRgb))
                {
                    textColor = Color.FromUInt32(0xFF000000 | hexRgb);
                }
                else if (Color.TryParse(colorVal, out var namedColor))
                {
                    textColor = namedColor;
                }
            }

            // Convert line breaks and strip tags
            string cleanText = Regex.Replace(rawHtml, @"<\s*BR\s*/?\s*>", "\n", RegexOptions.IgnoreCase);
            cleanText = Regex.Replace(cleanText, @"<\s*/?\s*P[^>]*>", "\n", RegexOptions.IgnoreCase);
            cleanText = Regex.Replace(cleanText, @"<[^>]+>", string.Empty);
            cleanText = cleanText
                .Replace("&nbsp;", " ")
                .Replace("&lt;", "<")
                .Replace("&gt;", ">")
                .Replace("&amp;", "&")
                .Replace("&quot;", "\"")
                .Trim('\r', '\n');

            if (!string.IsNullOrEmpty(cleanText))
            {
                double pad = hasBackground ? 4 * zoom : 0;
                double availWidth = Math.Max(10, rect.Width - scrollbarWidth - pad * 2);
                var typeface = new Typeface("Inter, Segoe UI", FontStyle.Normal, isBold ? FontWeight.SemiBold : FontWeight.Normal);
                double fontSize = Math.Max(8, 12 * zoom);

                var ft = new FormattedText(cleanText, CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, typeface, fontSize,
                    new SolidColorBrush(textColor))
                {
                    MaxTextWidth = availWidth,
                    TextAlignment = alignment
                };

                using (context.PushClip(rect))
                {
                    if (!hasBackground)
                    {
                        var shadowFt = new FormattedText(cleanText, CultureInfo.InvariantCulture,
                            FlowDirection.LeftToRight, typeface, fontSize,
                            new SolidColorBrush(Color.FromArgb(180, 0, 0, 0)))
                        {
                            MaxTextWidth = availWidth,
                            TextAlignment = alignment
                        };
                        context.DrawText(shadowFt, new Point(rect.X + pad + 1, rect.Y + pad + 1));
                    }
                    context.DrawText(ft, new Point(rect.X + pad, rect.Y + pad));
                }
            }
        }

        if (selected)
        {
            var borderPen = new Pen(new SolidColorBrush(Color.Parse("#e94560")), 2);
            context.DrawRectangle(borderPen, rect);
        }
    }

    private void DrawTextEntryElement(DrawingContext context, Rect rect, GumpTextEntry entry, bool selected, AssetManager mgr, double zoom)
    {
        if (selected)
        {
            var borderPen = new Pen(new SolidColorBrush(Color.Parse("#e94560")), 2);
            context.DrawRectangle(borderPen, rect);
        }

        var typeface = new Typeface("Inter, Segoe UI");
        double fontSize = Math.Max(8, 12 * zoom);
        var displayText = string.IsNullOrEmpty(entry.InitialText) ? string.Empty : entry.InitialText;
        if (!string.IsNullOrEmpty(displayText))
        {
            Color textColor = mgr.GetHueColor(entry.Hue, Color.FromRgb(225, 225, 215));
            var text = new FormattedText(displayText, CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, typeface, fontSize,
                new SolidColorBrush(textColor));
            using (context.PushClip(rect))
            {
                context.DrawText(text, new Point(rect.X, rect.Y));
            }
        }
    }

    private void DrawElementBox(DrawingContext context, Rect rect, string bgColor, string label, bool selected)
    {
        context.FillRectangle(new SolidColorBrush(Color.Parse(bgColor)), rect);
        var borderPen = new Pen(new SolidColorBrush(Color.Parse(selected ? "#e94560" : "#555")), selected ? 2 : 1);
        context.DrawRectangle(borderPen, rect);

        // Label
        var typeface = new Typeface("Inter, Segoe UI");
        var fontSize = Math.Min(11, rect.Height / 2);
        if (fontSize > 5)
        {
            var text = new FormattedText(label, CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, typeface, fontSize,
                new SolidColorBrush(Color.Parse(selected ? "#fff" : "#bbb")));
            double tx = rect.X + (rect.Width - text.Width) / 2;
            double ty = rect.Y + (rect.Height - text.Height) / 2;
            context.DrawText(text, new Point(tx, ty));
        }
    }

    private void DrawCroppedLabelElement(DrawingContext context, Rect rect, double zoom, GumpLabelCropped cropped, bool selected)
    {
        var mgr = AssetManager.Instance;
        var typeface = new Typeface("Inter, Segoe UI");
        var displayText = cropped.Text ?? string.Empty;
        double fontSize = Math.Max(8, 12 * zoom);

        if (!string.IsNullOrEmpty(displayText))
        {
            Color textColor = selected ? Color.Parse("#e94560") : mgr.GetHueColor(cropped.Hue, Color.FromRgb(225, 225, 215));
            var shadow = new FormattedText(displayText, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                typeface, fontSize, new SolidColorBrush(Color.FromArgb(180, 0, 0, 0)));
            var text = new FormattedText(displayText, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                typeface, fontSize, new SolidColorBrush(textColor));

            using (context.PushClip(rect))
            {
                context.DrawText(shadow, new Point(rect.X + 1, rect.Y + 1));
                context.DrawText(text, new Point(rect.X, rect.Y));
            }
        }

        if (selected)
        {
            DrawSelectedBorder(context, rect);
        }
    }

    private void DrawLabelElement(DrawingContext context, double x, double y, double zoom, GumpLabel label, bool selected)
    {
        var mgr = AssetManager.Instance;
        var typeface = new Typeface("Inter, Segoe UI");
        var displayText = string.IsNullOrEmpty(label.Text) ? string.Empty : label.Text;
        if (string.IsNullOrEmpty(displayText) && !selected) return;
        if (string.IsNullOrEmpty(displayText)) displayText = "(empty)";

        double fontSize = Math.Max(8, 12 * zoom);
        Color textColor = selected ? Color.Parse("#e94560") : mgr.GetHueColor(label.Hue, Color.FromRgb(225, 225, 215));

        var shadow = new FormattedText(displayText,
            CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            typeface, fontSize,
            new SolidColorBrush(Color.FromArgb(180, 0, 0, 0)));
        context.DrawText(shadow, new Point(x + 1, y + 1));

        var text = new FormattedText(displayText,
            CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            typeface, fontSize,
            new SolidColorBrush(textColor));
        context.DrawText(text, new Point(x, y));

        if (selected)
        {
            var rect = new Rect(x - 2, y - 2, text.Width + 4, text.Height + 4);
            DrawSelectedBorder(context, rect);
        }
    }

    private void DrawSelectedBorder(DrawingContext context, Rect rect)
    {
        var pen = new Pen(new SolidColorBrush(Color.Parse("#e94560")), 2);
        context.DrawRectangle(pen, rect);
    }

    private void DrawSelectionHandles(DrawingContext context, double zoom)
    {
        foreach (var element in _vm!.Selection.SelectedElements)
        {
            double ex = _offsetX + element.X * zoom;
            double ey = _offsetY + element.Y * zoom;
            double ew = Math.Max(element.Width * zoom, 20 * zoom);
            double eh = Math.Max(element.Height * zoom, 20 * zoom);

            var handleBrush = new SolidColorBrush(Color.Parse("#e94560"));
            var handleBg = new SolidColorBrush(Color.Parse("#1a1a2e"));
            double hs = 6; // handle size

            // 8 handles: corners + edge midpoints
            Point[] handles =
            [
                new(ex - hs/2, ey - hs/2),                    // TL
                new(ex + ew/2 - hs/2, ey - hs/2),             // T
                new(ex + ew - hs/2, ey - hs/2),               // TR
                new(ex + ew - hs/2, ey + eh/2 - hs/2),        // R
                new(ex + ew - hs/2, ey + eh - hs/2),          // BR
                new(ex + ew/2 - hs/2, ey + eh - hs/2),        // B
                new(ex - hs/2, ey + eh - hs/2),               // BL
                new(ex - hs/2, ey + eh/2 - hs/2),             // L
            ];

            foreach (var h in handles)
            {
                var handleRect = new Rect(h.X, h.Y, hs, hs);
                context.FillRectangle(handleBg, handleRect);
                context.FillRectangle(handleBrush, handleRect.Inflate(-1));
            }
        }
    }

    private void DrawGrid(DrawingContext context, double canvasW, double canvasH, double zoom)
    {
        var gridPen = new Pen(new SolidColorBrush(Color.Parse("#1a1a3a")), 0.5);
        double gridStep = _vm!.GridSize * zoom;
        if (gridStep < 4) return; // Don't draw if too dense

        for (double x = 0; x <= canvasW; x += gridStep)
            context.DrawLine(gridPen, new Point(_offsetX + x, _offsetY),
                                      new Point(_offsetX + x, _offsetY + canvasH));
        for (double y = 0; y <= canvasH; y += gridStep)
            context.DrawLine(gridPen, new Point(_offsetX, _offsetY + y),
                                      new Point(_offsetX + canvasW, _offsetY + y));
    }

    private void DrawRulers(DrawingContext context, double canvasW, double canvasH, double zoom)
    {
        var rulerBg = new SolidColorBrush(Color.Parse("#16213e"));
        var rulerPen = new Pen(new SolidColorBrush(Color.Parse("#444")), 0.5);
        var typeface = new Typeface("Inter, Segoe UI");
        int step = zoom >= 0.5 ? 50 : 100;

        // Top ruler
        context.FillRectangle(rulerBg, new Rect(_offsetX, _offsetY - 18, canvasW, 18));
        for (int x = 0; x <= (int)(canvasW / zoom); x += step)
        {
            double px = _offsetX + x * zoom;
            context.DrawLine(rulerPen, new Point(px, _offsetY - 6), new Point(px, _offsetY));
            var label = new FormattedText(x.ToString(), CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, typeface, 8, new SolidColorBrush(Color.Parse("#888")));
            context.DrawText(label, new Point(px + 2, _offsetY - 16));
        }

        // Left ruler
        context.FillRectangle(rulerBg, new Rect(_offsetX - 30, _offsetY, 30, canvasH));
        for (int y = 0; y <= (int)(canvasH / zoom); y += step)
        {
            double py = _offsetY + y * zoom;
            context.DrawLine(rulerPen, new Point(_offsetX - 6, py), new Point(_offsetX, py));
            var label = new FormattedText(y.ToString(), CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, typeface, 8, new SolidColorBrush(Color.Parse("#888")));
            context.DrawText(label, new Point(_offsetX - 28, py + 1));
        }
    }

    private void DrawLabels(DrawingContext context, double canvasW, double canvasH, GumpDocument doc)
    {
        var typeface = new Typeface("Inter, Segoe UI");
        var originText = new FormattedText("(0, 0)", CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, typeface, 10, new SolidColorBrush(Color.Parse("#666")));
        context.DrawText(originText, new Point(_offsetX + 4, _offsetY + 2));

        var sizeText = new FormattedText($"{doc.CanvasWidth} × {doc.CanvasHeight}", CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, typeface, 10, new SolidColorBrush(Color.Parse("#e94560")));
        context.DrawText(sizeText, new Point(_offsetX + canvasW - sizeText.Width - 4, _offsetY + canvasH - sizeText.Height - 2));

        // Selection info
        if (_vm!.Selection.HasSingleSelection)
        {
            var sel = _vm.Selection.PrimarySelection!;
            var selText = new FormattedText(
                $"{sel.ElementType}: ({sel.X}, {sel.Y}) {sel.Width}×{sel.Height}",
                CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                typeface, 10, new SolidColorBrush(Color.Parse("#e94560")));
            context.DrawText(selText, new Point(_offsetX + 4, _offsetY + canvasH + 4));
        }
    }

    // ═══════════ MOUSE INTERACTION ═══════════

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_vm is null) return;

        Focus();
        var pos = e.GetPosition(this);
        var props = e.GetCurrentPoint(this).Properties;

        if (_vm.IsPreviewReadOnly)
        {
            if (props.IsMiddleButtonPressed)
            {
                _isDragging = true;
                _dragStart = pos;
                _dragTarget = null;
                _resizeHandle = -1;
                e.Handled = true;
                return;
            }
            if (props.IsLeftButtonPressed)
            {
                double z = _vm.Zoom;
                double cx = (pos.X - _offsetX) / z;
                double cy = (pos.Y - _offsetY) / z;
                var elementHit = HitTest(cx, cy);
                if (elementHit is not null)
                {
                    _vm.TriggerPreviewClick(elementHit);
                    InvalidateVisual();
                }
            }
            e.Handled = true;
            return;
        }

        if (_vm.IsSimulationMode)
        {
            if (props.IsLeftButtonPressed)
            {
                double z = _vm.Zoom;
                double cx = (pos.X - _offsetX) / z;
                double cy = (pos.Y - _offsetY) / z;
                var elementHit = HitTest(cx, cy);
                if (elementHit is not null)
                {
                    _vm.TriggerSimulatedClick(elementHit);
                    InvalidateVisual();
                }
            }
            e.Handled = true;
            return;
        }

        // Middle button = Pan
        if (props.IsMiddleButtonPressed)
        {
            _isDragging = true;
            _dragStart = pos;
            _dragTarget = null;
            _resizeHandle = -1;
            e.Handled = true;
            return;
        }

        if (!props.IsLeftButtonPressed && !props.IsRightButtonPressed) return;

        double zoom = _vm.Zoom;
        double canvasX = (pos.X - _offsetX) / zoom;
        double canvasY = (pos.Y - _offsetY) / zoom;

        // Right-click on rulers removes nearest guide
        if (props.IsRightButtonPressed && _vm.ShowRulers)
        {
            bool inTopRuler = pos.Y >= _offsetY - 18 && pos.Y < _offsetY && pos.X >= _offsetX;
            bool inLeftRuler = pos.X >= _offsetX - 30 && pos.X < _offsetX && pos.Y >= _offsetY;

            if (inTopRuler || inLeftRuler)
            {
                _vm.RemoveGuideNear((int)canvasX, (int)canvasY);
                InvalidateVisual();
                e.Handled = true;
                return;
            }
        }

        if (!props.IsLeftButtonPressed) return;

        // Double-click on rulers adds guide
        if (e.ClickCount == 2 && _vm.ShowRulers)
        {
            bool inTopRuler = pos.Y >= _offsetY - 18 && pos.Y < _offsetY && pos.X >= _offsetX;
            bool inLeftRuler = pos.X >= _offsetX - 30 && pos.X < _offsetX && pos.Y >= _offsetY;

            if (inTopRuler)
            {
                _vm.AddVerticalGuide((int)canvasX);
                InvalidateVisual();
                e.Handled = true;
                return;
            }
            if (inLeftRuler)
            {
                _vm.AddHorizontalGuide((int)canvasY);
                InvalidateVisual();
                e.Handled = true;
                return;
            }
        }

        // Check if clicking a resize handle of the currently selected element
        if (_vm.Selection.HasSingleSelection)
        {
            int handle = HitTestHandle(pos, zoom);
            if (handle >= 0)
            {
                _resizeHandle = handle;
                _isDragging = true;
                _dragStart = pos;
                _dragTarget = _vm.Selection.PrimarySelection;
                _dragElementStart = new Point(_dragTarget!.X, _dragTarget.Y);
                _resizeStartW = _dragTarget.Width;
                _resizeStartH = _dragTarget.Height;
                e.Handled = true;
                return;
            }
        }

        // Hit test elements
        var hit = HitTest(canvasX, canvasY);

        if (hit is not null)
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                _vm.Selection.ToggleSelect(hit);
            else if (!_vm.Selection.SelectedElements.Contains(hit))
                _vm.Selection.Select(hit);

            // Only allow drag/resize if element is not locked
            if (!hit.IsLocked)
            {
                _isDragging = true;
                _dragStart = pos;
                _dragTarget = hit;
                _dragElementStart = new Point(hit.X, hit.Y);
                _resizeHandle = -1;
            }
        }
        else
        {
            if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                _vm.Selection.ClearSelection();
            _isMarquee = true;
            _dragStart = pos;
            _marqueeRect = new Rect(pos, new Size(0, 0));
            _resizeHandle = -1;
        }

        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_vm is null) return;

        var pos = e.GetPosition(this);
        var props = e.GetCurrentPoint(this).Properties;

        // Pan with middle button
        if (_isDragging && _dragTarget is null && _resizeHandle < 0 && props.IsMiddleButtonPressed)
        {
            _vm.PanX += pos.X - _dragStart.X;
            _vm.PanY += pos.Y - _dragStart.Y;
            _dragStart = pos;
            InvalidateVisual();
            return;
        }

        // Resize via handle
        if (_isDragging && _resizeHandle >= 0 && _dragTarget is not null && props.IsLeftButtonPressed)
        {
            double zoom = _vm.Zoom;
            double dx = (pos.X - _dragStart.X) / zoom;
            double dy = (pos.Y - _dragStart.Y) / zoom;
            ApplyResize(dx, dy);
            InvalidateVisual();
            return;
        }

        // Drag element
        if (_isDragging && _dragTarget is not null && props.IsLeftButtonPressed)
        {
            double zoom = _vm.Zoom;
            double dx = (pos.X - _dragStart.X) / zoom;
            double dy = (pos.Y - _dragStart.Y) / zoom;

            int newX = (int)(_dragElementStart.X + dx);
            int newY = (int)(_dragElementStart.Y + dy);

            // Alt key temporarily disables all snapping
            bool altHeld = e.KeyModifiers.HasFlag(KeyModifiers.Alt);

            if (_vm.SnapToGrid && !altHeld)
            {
                newX = SnapToGrid(newX);
                newY = SnapToGrid(newY);
            }

            // Smart guide snapping (disabled when Alt is held)
            _guideHorizontal.Clear();
            _guideVertical.Clear();

            if (!altHeld)
            {
                var pages = _vm.Document.Pages
                    .Where(p => p.PageNumber == 0 || p.PageNumber == _vm.ActivePage)
                    .ToList();
                int w = _dragTarget.Width;
                int h = _dragTarget.Height;
                int cx = newX + w / 2;
                int cy = newY + h / 2;
                int right = newX + w;
                int bottom = newY + h;

                foreach (var page in pages)
                {
                    foreach (var other in page.Elements)
                    {
                        if (other == _dragTarget || !other.IsVisible) continue;
                        int ox = other.X, oy = other.Y;
                        int ow = other.Width, oh = other.Height;
                        int ocx = ox + ow / 2, ocy = oy + oh / 2;
                        int oRight = ox + ow, oBottom = oy + oh;

                        // Vertical guides (X alignment)
                        if (Math.Abs(newX - ox) <= GuideSnapThreshold) { newX = ox; _guideVertical.Add(ox); }
                        else if (Math.Abs(right - oRight) <= GuideSnapThreshold) { newX = oRight - w; _guideVertical.Add(oRight); }
                        else if (Math.Abs(cx - ocx) <= GuideSnapThreshold) { newX = ocx - w / 2; _guideVertical.Add(ocx); }
                        else if (Math.Abs(newX - oRight) <= GuideSnapThreshold) { newX = oRight; _guideVertical.Add(oRight); }
                        else if (Math.Abs(right - ox) <= GuideSnapThreshold) { newX = ox - w; _guideVertical.Add(ox); }

                        // Horizontal guides (Y alignment)
                        if (Math.Abs(newY - oy) <= GuideSnapThreshold) { newY = oy; _guideHorizontal.Add(oy); }
                        else if (Math.Abs(bottom - oBottom) <= GuideSnapThreshold) { newY = oBottom - h; _guideHorizontal.Add(oBottom); }
                        else if (Math.Abs(cy - ocy) <= GuideSnapThreshold) { newY = ocy - h / 2; _guideHorizontal.Add(ocy); }
                        else if (Math.Abs(newY - oBottom) <= GuideSnapThreshold) { newY = oBottom; _guideHorizontal.Add(oBottom); }
                        else if (Math.Abs(bottom - oy) <= GuideSnapThreshold) { newY = oy - h; _guideHorizontal.Add(oy); }
                    }
                }
            }

            // If dragging a group, move all children by the same delta
            if (_dragTarget is GumpGroup dragGroup)
            {
                int dx2 = newX - _dragTarget.X;
                int dy2 = newY - _dragTarget.Y;
                foreach (var child in dragGroup.Children)
                {
                    child.X += dx2;
                    child.Y += dy2;
                }
            }

            _dragTarget.X = newX;
            _dragTarget.Y = newY;
            InvalidateVisual();
            return;
        }

        // Marquee selection
        if (_isMarquee)
        {
            double x1 = Math.Min(_dragStart.X, pos.X);
            double y1 = Math.Min(_dragStart.Y, pos.Y);
            double x2 = Math.Max(_dragStart.X, pos.X);
            double y2 = Math.Max(_dragStart.Y, pos.Y);
            _marqueeRect = new Rect(x1, y1, x2 - x1, y2 - y1);
            InvalidateVisual();
        }

        // Cursor change for resize handles
        if (!_isDragging && _vm.Selection.HasSingleSelection)
        {
            int handle = HitTestHandle(pos, _vm.Zoom);
            Cursor = handle switch
            {
                0 or 4 => new Cursor(StandardCursorType.TopLeftCorner),
                2 or 6 => new Cursor(StandardCursorType.TopRightCorner),
                1 or 5 => new Cursor(StandardCursorType.SizeNorthSouth),
                3 or 7 => new Cursor(StandardCursorType.SizeWestEast),
                _ => Cursor.Default
            };
        }

        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_vm is null) return;

        // Finish resize — commit as undo command
        if (_isDragging && _resizeHandle >= 0 && _dragTarget is not null)
        {
            int finalX = _dragTarget.X;
            int finalY = _dragTarget.Y;
            int finalW = _dragTarget.Width;
            int finalH = _dragTarget.Height;

            // Reset to original, then execute through command
            _dragTarget.X = (int)_dragElementStart.X;
            _dragTarget.Y = (int)_dragElementStart.Y;
            _dragTarget.Width = _resizeStartW;
            _dragTarget.Height = _resizeStartH;

            if (finalX != (int)_dragElementStart.X || finalY != (int)_dragElementStart.Y ||
                finalW != _resizeStartW || finalH != _resizeStartH)
            {
                _vm.UndoStack.Execute(new ResizeElementCommand(_dragTarget, finalX, finalY, finalW, finalH));
            }
        }
        // Finish drag — commit as undo command
        else if (_isDragging && _dragTarget is not null)
        {
            int finalX = _dragTarget.X;
            int finalY = _dragTarget.Y;

            if (finalX != (int)_dragElementStart.X || finalY != (int)_dragElementStart.Y)
            {
                _dragTarget.X = (int)_dragElementStart.X;
                _dragTarget.Y = (int)_dragElementStart.Y;
                _vm.UndoStack.Execute(new MoveElementCommand(_dragTarget, finalX, finalY));
            }
        }

        // Finish marquee — select elements within
        if (_isMarquee && _marqueeRect.Width > 3 && _marqueeRect.Height > 3)
        {
            double zoom = _vm.Zoom;
            var elements = new List<GumpElement>();
            var pages = _vm.Document.Pages
                .Where(p => p.PageNumber == 0 || p.PageNumber == _vm.ActivePage)
                .ToList();
            foreach (var page in pages)
            {
                foreach (var el in page.Elements)
                {
                    if (!el.IsVisible) continue;
                    double ex = _offsetX + el.X * zoom;
                    double ey = _offsetY + el.Y * zoom;
                    double ew = Math.Max(el.Width * zoom, 12 * zoom);
                    double eh = Math.Max(el.Height * zoom, 12 * zoom);
                    var elRect = new Rect(ex, ey, ew, eh);
                    if (_marqueeRect.Intersects(elRect))
                        elements.Add(el);
                }
            }
            if (elements.Count > 0)
                _vm.Selection.SelectMany(elements);
        }

        _isDragging = false;
        _isMarquee = false;
        _dragTarget = null;
        _resizeHandle = -1;
        _guideHorizontal.Clear();
        _guideVertical.Clear();
        Cursor = Cursor.Default;
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_vm is null) return;

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            // Zoom
            double delta = e.Delta.Y > 0 ? 1.1 : 0.9;
            _vm.Zoom = Math.Clamp(_vm.Zoom * delta, 0.1, 5.0);
            InvalidateVisual();
            e.Handled = true;
        }
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (_vm is null || !_vm.IsSimulationMode) return;

        if (_vm.FocusedTextEntry is not null && !string.IsNullOrEmpty(e.Text))
        {
            _vm.FocusedTextEntry.InitialText += e.Text;
            InvalidateVisual();
            e.Handled = true;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_vm is null || _vm.IsPreviewReadOnly) return;

        if (_vm.IsSimulationMode)
        {
            if (_vm.FocusedTextEntry is not null && (e.Key == Key.Back || e.Key == Key.Delete))
            {
                var txt = _vm.FocusedTextEntry.InitialText;
                if (txt.Length > 0)
                {
                    _vm.FocusedTextEntry.InitialText = txt.Substring(0, txt.Length - 1);
                    InvalidateVisual();
                }
                e.Handled = true;
            }
            return;
        }

        int step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 10 : 1;

        switch (e.Key)
        {
            case Key.Left:
                NudgeSelection(-step, 0);
                e.Handled = true;
                break;
            case Key.Right:
                NudgeSelection(step, 0);
                e.Handled = true;
                break;
            case Key.Up:
                NudgeSelection(0, -step);
                e.Handled = true;
                break;
            case Key.Down:
                NudgeSelection(0, step);
                e.Handled = true;
                break;
            case Key.Delete:
            case Key.Back:
                // Delete handled by ViewModel command
                break;
            case Key.Z when e.KeyModifiers.HasFlag(KeyModifiers.Control):
                _vm.UndoStack.Undo();
                InvalidateVisual();
                e.Handled = true;
                break;
            case Key.Y when e.KeyModifiers.HasFlag(KeyModifiers.Control):
                _vm.UndoStack.Redo();
                InvalidateVisual();
                e.Handled = true;
                break;
        }
    }

    // ═══════════ HELPERS ═══════════

    private GumpElement? HitTest(double canvasX, double canvasY)
    {
        // Check active page first (drawn on top), then page 0
        var pagesToCheck = new List<GumpPage>();

        int activePageNum = _vm?.ActivePage ?? 0;
        if (activePageNum != 0)
        {
            var activePage = _vm?.Document.Pages.FirstOrDefault(p => p.PageNumber == activePageNum);
            if (activePage is not null) pagesToCheck.Add(activePage);
        }

        var page0 = _vm?.Document.Pages.FirstOrDefault(p => p.PageNumber == 0);
        if (page0 is not null) pagesToCheck.Add(page0);

        foreach (var page in pagesToCheck)
        {
            // Iterate in reverse for z-order (last drawn = on top)
            for (int i = page.Elements.Count - 1; i >= 0; i--)
            {
                var el = page.Elements[i];
                if (!el.IsVisible) continue;

                // If it's a group, check children first (they're drawn on top)
                if (el is GumpGroup group)
                {
                    for (int j = group.Children.Count - 1; j >= 0; j--)
                    {
                        var child = group.Children[j];
                        if (!child.IsVisible) continue;
                        double cw = Math.Max(child.Width, 20);
                        double ch = Math.Max(child.Height, 20);
                        if (canvasX >= child.X && canvasX <= child.X + cw &&
                            canvasY >= child.Y && canvasY <= child.Y + ch)
                        {
                            return group; // Return the GROUP, not the child — group moves as a unit
                        }
                    }
                }

                // Check the element itself
                double ew = Math.Max(el.Width, 20);
                double eh = Math.Max(el.Height, 20);
                if (canvasX >= el.X && canvasX <= el.X + ew &&
                    canvasY >= el.Y && canvasY <= el.Y + eh)
                {
                    return el;
                }
            }
        }
        return null;
    }

    private void NudgeSelection(int dx, int dy)
    {
        if (_vm?.Selection.HasSelection != true) return;

        var commands = new List<IEditCommand>();
        foreach (var el in _vm.Selection.SelectedElements.Where(el => !el.IsLocked))
        {
            commands.Add(new MoveElementCommand(el, el.X + dx, el.Y + dy));
            // Also nudge group children
            if (el is GumpGroup group)
            {
                foreach (var child in group.Children)
                    commands.Add(new MoveElementCommand(child, child.X + dx, child.Y + dy));
            }
        }
        if (commands.Count == 0) return;
        _vm.UndoStack.Execute(new BatchCommand(commands, "Nudge"));
        InvalidateVisual();
    }

    private int SnapToGrid(int value)
    {
        int grid = _vm?.GridSize ?? 10;
        return (int)Math.Round((double)value / grid) * grid;
    }

    /// <summary>
    /// Tests if the screen position is over one of the 8 resize handles of the selected element.
    /// Returns handle index (0-7) or -1 if no hit.
    /// </summary>
    private int HitTestHandle(Point screenPos, double zoom)
    {
        var el = _vm?.Selection.PrimarySelection;
        if (el is null) return -1;

        double ex = _offsetX + el.X * zoom;
        double ey = _offsetY + el.Y * zoom;
        double ew = Math.Max(el.Width * zoom, 20 * zoom);
        double eh = Math.Max(el.Height * zoom, 20 * zoom);
        double hs = 8; // handle hit size (slightly larger than visual)

        Point[] handles =
        [
            new(ex, ey),                            // 0 TL
            new(ex + ew / 2, ey),                   // 1 T
            new(ex + ew, ey),                       // 2 TR
            new(ex + ew, ey + eh / 2),              // 3 R
            new(ex + ew, ey + eh),                  // 4 BR
            new(ex + ew / 2, ey + eh),              // 5 B
            new(ex, ey + eh),                       // 6 BL
            new(ex, ey + eh / 2),                   // 7 L
        ];

        for (int i = 0; i < handles.Length; i++)
        {
            var h = handles[i];
            if (Math.Abs(screenPos.X - h.X) <= hs && Math.Abs(screenPos.Y - h.Y) <= hs)
                return i;
        }
        return -1;
    }

    /// <summary>
    /// Applies a resize delta to the drag target based on which handle is being dragged.
    /// </summary>
    private void ApplyResize(double dx, double dy)
    {
        if (_dragTarget is null) return;

        int origX = (int)_dragElementStart.X;
        int origY = (int)_dragElementStart.Y;
        int origW = _resizeStartW;
        int origH = _resizeStartH;

        int newX = origX, newY = origY, newW = origW, newH = origH;

        switch (_resizeHandle)
        {
            case 0: // TL — move origin, shrink
                newX = origX + (int)dx;
                newY = origY + (int)dy;
                newW = origW - (int)dx;
                newH = origH - (int)dy;
                break;
            case 1: // T — move top edge
                newY = origY + (int)dy;
                newH = origH - (int)dy;
                break;
            case 2: // TR — move top, extend right
                newY = origY + (int)dy;
                newW = origW + (int)dx;
                newH = origH - (int)dy;
                break;
            case 3: // R — extend right
                newW = origW + (int)dx;
                break;
            case 4: // BR — extend both
                newW = origW + (int)dx;
                newH = origH + (int)dy;
                break;
            case 5: // B — extend bottom
                newH = origH + (int)dy;
                break;
            case 6: // BL — move left edge, extend bottom
                newX = origX + (int)dx;
                newW = origW - (int)dx;
                newH = origH + (int)dy;
                break;
            case 7: // L — move left edge
                newX = origX + (int)dx;
                newW = origW - (int)dx;
                break;
        }

        // Enforce minimum size
        if (newW < 10) { newW = 10; newX = origX + origW - 10; }
        if (newH < 10) { newH = 10; newY = origY + origH - 10; }

        if (_vm?.SnapToGrid == true)
        {
            newX = SnapToGrid(newX);
            newY = SnapToGrid(newY);
            newW = SnapToGrid(newW);
            newH = SnapToGrid(newH);
        }

        _dragTarget.X = newX;
        _dragTarget.Y = newY;
        _dragTarget.Width = Math.Max(newW, 10);
        _dragTarget.Height = Math.Max(newH, 10);
    }
}
