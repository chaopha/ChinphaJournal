using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using ChinphaJournal.Controls;

namespace ChinphaJournal
{
    public partial class MainWindow
    {
        private bool _rightClickSelectActive = false;
        private JournalPageView? _rightClickSelectPage = null;
        private readonly List<Point> _rcLassoPoints = new();
        private Polyline? _rcLassoLine = null;
        private StrokeCollection? _lastRightClickStrokes = null;
        private bool _wiredPointerActions = false;

        private void WirePointerAndBarrelActions()
        {
            if (_wiredPointerActions) return;
            _wiredPointerActions = true;

            foreach (var pv in _pageViews)
                AttachPointerActionsToPage(pv);
        }

        private void AttachPointerActionsToPage(JournalPageView pv)
        {
            pv.Canvas.ContextMenu = null;

            pv.Canvas.PreviewMouseRightButtonDown += (_, e) =>
            {
                if (e.StylusDevice != null) return;

                _holdSnapTimer.Stop();
                ClearHoldSnapPreview();

                _rightClickSelectActive = true;
                _rightClickSelectPage = pv;
                _rcLassoPoints.Clear();

                Point pt = e.GetPosition(pv.Canvas);
                _rcLassoPoints.Add(pt);

                RemoveRightClickLassoVisual(pv.Canvas);
                _rcLassoLine = new Polyline
                {
                    Stroke = new SolidColorBrush(Color.FromRgb(37, 99, 235)),
                    StrokeThickness = 2.0,
                    StrokeDashArray = new DoubleCollection { 4, 3 },
                    IsHitTestVisible = false
                };
                Panel.SetZIndex(_rcLassoLine, 9999);
                _rcLassoLine.Points.Add(pt);
                pv.Canvas.Children.Add(_rcLassoLine);

                Mouse.Capture(pv.Canvas, CaptureMode.SubTree);
                StatusLabel.Text = IsEn
                    ? "Lasso select (release to return to pen)."
                    : "Khoanh chọn (thả chuột là về lại bút).";
                e.Handled = true;
            };

            pv.Canvas.PreviewMouseMove += (_, e) =>
            {
                if (!_rightClickSelectActive || _rightClickSelectPage != pv || _rcLassoLine == null) return;
                if (Mouse.RightButton != MouseButtonState.Pressed) return;

                Point pt = e.GetPosition(pv.Canvas);
                if (_rcLassoPoints.Count == 0 || (pt - _rcLassoPoints[^1]).Length > 2.0)
                {
                    _rcLassoPoints.Add(pt);
                    _rcLassoLine.Points.Add(pt);
                }
            };

            pv.Canvas.PreviewMouseRightButtonUp += (_, e) =>
            {
                if (!_rightClickSelectActive) return;
                FinishRightClickLasso(pv);
                e.Handled = true;
            };

            pv.Canvas.LostMouseCapture += (_, _) =>
            {
                if (_rightClickSelectActive && _rightClickSelectPage == pv && Mouse.RightButton != MouseButtonState.Pressed)
                    FinishRightClickLasso(pv);
            };
        }

        private void RemoveRightClickLassoVisual(JournalInkCanvas canvas)
        {
            if (_rcLassoLine != null)
            {
                canvas.Children.Remove(_rcLassoLine);
                _rcLassoLine = null;
            }
        }

        private void FinishRightClickLasso(JournalPageView pv)
        {
            _rightClickSelectActive = false;
            var target = _rightClickSelectPage ?? pv;
            _rightClickSelectPage = null;

            if (Equals(Mouse.Captured, target.Canvas))
                Mouse.Capture(null);

            var pts = _rcLassoPoints.ToList();
            _rcLassoPoints.Clear();
            RemoveRightClickLassoVisual(target.Canvas);

            _lastRightClickStrokes = null;

            if (pts.Count >= 3)
            {
                var closedPts = new List<Point>(pts) { pts[0] };
                var hitStrokes = new StrokeCollection();

                try
                {
                    var nativeHits = target.Canvas.Strokes.HitTest(closedPts, 60);
                    foreach (var s in nativeHits) hitStrokes.Add(s);
                }
                catch { }

                double minX = pts.Min(p => p.X), maxX = pts.Max(p => p.X);
                double minY = pts.Min(p => p.Y), maxY = pts.Max(p => p.Y);
                var lassoBounds = new Rect(minX, minY, Math.Max(1, maxX - minX), Math.Max(1, maxY - minY));

                foreach (var stroke in target.Canvas.Strokes)
                {
                    if (hitStrokes.Contains(stroke)) continue;
                    var sb = stroke.GetBounds();
                    if (!sb.IsEmpty && lassoBounds.IntersectsWith(sb))
                        hitStrokes.Add(stroke);
                }

                var hitElements = new List<UIElement>();
                foreach (UIElement child in target.Canvas.Children)
                {
                    if (child is not FrameworkElement fe || ReferenceEquals(fe, _rcLassoLine)) continue;
                    if (fe.ActualWidth <= 0 || fe.ActualHeight <= 0) continue;
                    try
                    {
                        var rect = fe.TransformToVisual(target.Canvas)
                            .TransformBounds(new Rect(0, 0, fe.ActualWidth, fe.ActualHeight));
                        if (lassoBounds.IntersectsWith(rect))
                            hitElements.Add(fe);
                    }
                    catch { }
                }

                if (hitStrokes.Count > 0 || hitElements.Count > 0)
                {
                    ClearOtherSelections(target);
                    _lastRightClickStrokes = hitStrokes;

                    var prevMode = target.Canvas.EditingMode;
                    target.Canvas.EditingMode = InkCanvasEditingMode.Select;
                    target.Canvas.Select(hitStrokes, hitElements);
                    _selectedPage = target;
                    UpdateFloatingSelectionBar();
                    }
                else
                {
                    ClearAllSelections();
                }
            }
            else
            {
                ClearAllSelections();
            }

            ReturnToPenAfterRightClick();
        }

        private void ReturnToPenAfterRightClick()
        {
        bool hadHits = (_lastRightClickStrokes?.Count ?? 0) > 0
                       || (_selectedPage?.Canvas.GetSelectedElements().Count ?? 0) > 0;

        if (!hadHits)
        {
            ActivatePenSlot(_config.ActivePenIndex);
            StatusLabel.Text = IsEn
                ? "✒️ Returned to pen."
                : "✒️ Đã về lại bút.";
            return;
        }

        if (_selectedPage != null)
        {
            _selectedPage.Canvas.EditingMode = InkCanvasEditingMode.Select;
            _selectedPage.SetElementsHitTestable(true);
        }

        UpdateFloatingSelectionBar();
        if (FloatingSelectionBar != null)
            FloatingSelectionBar.Visibility = Visibility.Visible;

        int strokeCount = _lastRightClickStrokes?.Count ?? 0;
        StatusLabel.Text = IsEn
            ? $"🖐️ Selected ({strokeCount} strokes) - drag border to move, click pen to draw."
            : $"🖐️ Đã chọn ({strokeCount} nét) - kéo viền để di chuyển, bấm bút để vẽ lại.";
        }
    }
}
