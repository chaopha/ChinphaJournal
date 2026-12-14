using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using ChinphaJournal.Services;
using Shapes = System.Windows.Shapes;

namespace ChinphaJournal.Controls
{
    public class JournalRuler : Border
    {
        public const double RulerWidth = 560;
        public const double RulerHeight = 68;

        private readonly RotateTransform _rotate = new(0);
        private readonly Button _btnFreeRot = new();
        private readonly Button _btnAngle = new();
        private readonly Button _btnRotLeft = new();
        private readonly Button _btnRotRight = new();
        private readonly Button _btnClose = new();

        private bool _dragging = false;
        private Point _dragStartInParent;
        private double _startLeft, _startTop;

        private bool _freeRotating = false;
        private int _freeRotTouchId = -1;
        private Window? _freeRotWindow;
        private MouseEventHandler? _winMoveHandler;
        private MouseButtonEventHandler? _winUpHandler;
        private Point _rulerCenterInParent;
        private double _freeRotStartPointerDeg;
        private double _freeRotBaseAngle;

        public event Action? CloseRequested;

        public double Angle
        {
            get => _rotate.Angle;
            set
            {
                double norm = ((value % 360) + 360) % 360;
                if (norm > 180) norm -= 360;
                _rotate.Angle = Math.Round(norm, 1);
                _btnAngle.Content = $"{Math.Round(_rotate.Angle)}°";
            }
        }

        public JournalRuler()
        {
            Width = RulerWidth;
            Height = RulerHeight;
            CornerRadius = new CornerRadius(7);
            Background = new SolidColorBrush(Color.FromArgb(228, 241, 245, 249));
            BorderBrush = new SolidColorBrush(Color.FromRgb(59, 130, 246));
            BorderThickness = new Thickness(1.6);
            RenderTransformOrigin = new Point(0.5, 0.5);
            RenderTransform = _rotate;
            Cursor = Cursors.SizeAll;
            IsManipulationEnabled = true;

            Stylus.SetIsFlicksEnabled(this, false);
            Stylus.SetIsPressAndHoldEnabled(this, false);

            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 14,
                ShadowDepth = 3,
                Opacity = 0.28,
                Color = Colors.Black
            };

            var root = new Grid();

            // Vạch chia cm & mm ở cả mép trên lẫn mép dưới
            var ticks = new Canvas { IsHitTestVisible = false };
            var tickBrush = new SolidColorBrush(Color.FromRgb(71, 85, 105));
            const double pxPerCm = 38.0; // ~1 cm
            int totalMm = (int)((RulerWidth - 24) / (pxPerCm / 10.0));
            for (int mm = 0; mm <= totalMm; mm++)
            {
                double x = 12 + mm * (pxPerCm / 10.0);
                double len = (mm % 10 == 0) ? 14 : (mm % 5 == 0 ? 10 : 6);
                ticks.Children.Add(new Shapes.Line { X1 = x, Y1 = 0, X2 = x, Y2 = len, Stroke = tickBrush, StrokeThickness = mm % 10 == 0 ? 1.4 : 0.9 });
                ticks.Children.Add(new Shapes.Line { X1 = x, Y1 = RulerHeight - len, X2 = x, Y2 = RulerHeight, Stroke = tickBrush, StrokeThickness = mm % 10 == 0 ? 1.4 : 0.9 });

                if (mm % 10 == 0)
                {
                    var num = new TextBlock { Text = (mm / 10).ToString(), FontSize = 9.5, Foreground = tickBrush, FontWeight = FontWeights.SemiBold };
                    Canvas.SetLeft(num, x - 3);
                    Canvas.SetTop(num, 14);
                    ticks.Children.Add(num);
                }
            }
            root.Children.Add(ticks);

            // Cụm nút quay tự do, xoay bước, góc nhanh & đóng nằm gọn ở chính giữa thân thước
            var controls = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            StyleSmallBtn(_btnRotLeft, "↺", (_, _) => Angle -= 15);
            StyleSmallBtn(_btnAngle, "0°", (_, _) =>
            {
                double a = Math.Round(Angle);
                Angle = a == 0 ? 45 : (a == 45 ? 90 : (a == 90 ? -45 : 0));
            });
            _btnAngle.Width = 48;
            _btnAngle.Background = new SolidColorBrush(Color.FromRgb(37, 99, 235));
            _btnAngle.Foreground = Brushes.White;

            StyleSmallBtn(_btnRotRight, "↻", (_, _) => Angle += 15);

            // Nút quay tự do: kéo giữ để quay 360° mượt quanh tâm thước bằng chuột hoặc cảm ứng
            _btnFreeRot.Content = "◎";
            _btnFreeRot.Width = 30;
            _btnFreeRot.Height = 24;
            _btnFreeRot.Margin = new Thickness(4, 0, 2, 0);
            _btnFreeRot.Padding = new Thickness(0);
            _btnFreeRot.FontSize = 12;
            _btnFreeRot.FontWeight = FontWeights.Bold;
            _btnFreeRot.Background = new SolidColorBrush(Color.FromRgb(15, 118, 110));
            _btnFreeRot.Foreground = Brushes.White;
            _btnFreeRot.BorderBrush = new SolidColorBrush(Color.FromRgb(13, 148, 136));
            _btnFreeRot.BorderThickness = new Thickness(1);
            _btnFreeRot.Cursor = Cursors.Hand;
            AttachFreeRotateEvents();

            StyleSmallBtn(_btnClose, "✕", (_, _) => CloseRequested?.Invoke());
            _btnClose.Margin = new Thickness(8, 0, 0, 0);

            controls.Children.Add(_btnRotLeft);
            controls.Children.Add(_btnAngle);
            controls.Children.Add(_btnRotRight);
            controls.Children.Add(_btnFreeRot);
            controls.Children.Add(_btnClose);
            root.Children.Add(controls);

            Child = root;
            SetLanguage(false);

            // Di chuyển bằng chuột / bút
            MouseLeftButtonDown += OnBodyMouseDown;
            MouseMove += OnBodyMouseMove;
            MouseLeftButtonUp += OnBodyMouseUp;
            LostMouseCapture += (_, _) => { if (!_freeRotating) _dragging = false; };
            IsVisibleChanged += (_, _) => { if (!IsVisible) StopFreeRotateAll(); };

            // Lăn chuột trên thước để xoay mượt (±2°, giữ Shift để xoay ±15°)
            MouseWheel += (_, e) =>
            {
                double step = Keyboard.Modifiers == ModifierKeys.Shift ? 15 : 2;
                Angle += e.Delta > 0 ? step : -step;
                e.Handled = true;
            };

            // Di chuyển 1 ngón & xoay 2 ngón bằng cảm ứng
            ManipulationStarting += (_, e) =>
            {
                if (IsInsideButton(e.OriginalSource as DependencyObject))
                {
                    e.Cancel();
                    return;
                }
                e.ManipulationContainer = Parent as UIElement ?? this;
                e.Mode = ManipulationModes.Translate | ManipulationModes.Rotate;
                e.Handled = true;
            };

            ManipulationDelta += (_, e) =>
            {
                double left = double.IsNaN(Canvas.GetLeft(this)) ? 0 : Canvas.GetLeft(this);
                double top = double.IsNaN(Canvas.GetTop(this)) ? 0 : Canvas.GetTop(this);
                Canvas.SetLeft(this, left + e.DeltaManipulation.Translation.X);
                Canvas.SetTop(this, top + e.DeltaManipulation.Translation.Y);
                if (Math.Abs(e.DeltaManipulation.Rotation) > 0.05)
                    Angle += e.DeltaManipulation.Rotation;
                e.Handled = true;
            };
        }

        private void AttachFreeRotateEvents()
        {
            _winMoveHandler = OnWindowFreeRotMouseMove;
            _winUpHandler = OnWindowFreeRotMouseUp;

            _btnFreeRot.AddHandler(MouseLeftButtonDownEvent, new MouseButtonEventHandler((_, e) =>
            {
                if (e.StylusDevice?.TabletDevice?.Type == TabletDeviceType.Touch) return;
                if (Parent is not Canvas parentCanvas) return;

                StopFreeRotateAll();
                BeginFreeRotate(e.GetPosition(parentCanvas));

                _freeRotWindow = Window.GetWindow(this);
                if (_freeRotWindow != null)
                {
                    _freeRotWindow.AddHandler(PreviewMouseMoveEvent, _winMoveHandler, true);
                    _freeRotWindow.AddHandler(PreviewMouseLeftButtonUpEvent, _winUpHandler, true);
                }
                e.Handled = true;
            }), true);

            _btnFreeRot.LostMouseCapture += (_, _) =>
            {
                if (_freeRotating && _freeRotTouchId == -1) StopFreeRotateAll();
            };

            _btnFreeRot.TouchDown += (_, e) =>
            {
                if (Parent is not Canvas parentCanvas) return;
                StopFreeRotateAll();
                _freeRotTouchId = e.TouchDevice.Id;
                BeginFreeRotate(e.GetTouchPoint(parentCanvas).Position);
                _btnFreeRot.CaptureTouch(e.TouchDevice);
                e.Handled = true;
            };
            _btnFreeRot.TouchMove += (_, e) =>
            {
                if (!_freeRotating || e.TouchDevice.Id != _freeRotTouchId || Parent is not Canvas parentCanvas) return;
                UpdateFreeRotate(e.GetTouchPoint(parentCanvas).Position);
                e.Handled = true;
            };
            _btnFreeRot.TouchUp += (_, e) =>
            {
                if (!_freeRotating || e.TouchDevice.Id != _freeRotTouchId) return;
                StopFreeRotateAll();
                e.Handled = true;
            };
            _btnFreeRot.LostTouchCapture += (_, e) =>
            {
                if (_freeRotating && e.TouchDevice.Id == _freeRotTouchId) StopFreeRotateAll();
            };
        }

        private void OnWindowFreeRotMouseMove(object sender, MouseEventArgs e)
        {
            if (!_freeRotating || _freeRotTouchId != -1) return;
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                StopFreeRotateAll();
                return;
            }
            if (Parent is not Canvas parentCanvas) return;
            UpdateFreeRotate(e.GetPosition(parentCanvas));
            e.Handled = true;
        }

        private void OnWindowFreeRotMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_freeRotating || _freeRotTouchId != -1) return;
            StopFreeRotateAll();
            e.Handled = true;
        }

        private void StopFreeRotateAll()
        {
            _freeRotating = false;
            _dragging = false;
            _freeRotTouchId = -1;

            if (_btnFreeRot.IsMouseCaptured) _btnFreeRot.ReleaseMouseCapture();
            if (IsMouseCaptured) ReleaseMouseCapture();

            if (_freeRotWindow != null)
            {
                if (_winMoveHandler != null) _freeRotWindow.RemoveHandler(PreviewMouseMoveEvent, _winMoveHandler);
                if (_winUpHandler != null) _freeRotWindow.RemoveHandler(PreviewMouseLeftButtonUpEvent, _winUpHandler);
                _freeRotWindow = null;
            }
        }

        private void BeginFreeRotate(Point pointerInParent)
        {
            double left = double.IsNaN(Canvas.GetLeft(this)) ? 0 : Canvas.GetLeft(this);
            double top = double.IsNaN(Canvas.GetTop(this)) ? 0 : Canvas.GetTop(this);
            double w = ActualWidth > 0 ? ActualWidth : Width;
            double h = ActualHeight > 0 ? ActualHeight : Height;

            _rulerCenterInParent = new Point(left + w * 0.5, top + h * 0.5);
            _freeRotBaseAngle = Angle;
            _freeRotStartPointerDeg = Math.Atan2(pointerInParent.Y - _rulerCenterInParent.Y, pointerInParent.X - _rulerCenterInParent.X) * 180.0 / Math.PI;
            _freeRotating = true;
        }

        private void UpdateFreeRotate(Point pointerInParent)
        {
            if (!_freeRotating) return;
            double curDeg = Math.Atan2(pointerInParent.Y - _rulerCenterInParent.Y, pointerInParent.X - _rulerCenterInParent.X) * 180.0 / Math.PI;
            double delta = curDeg - _freeRotStartPointerDeg;
            double target = _freeRotBaseAngle + delta;

            double normTarget = ((target % 360) + 360) % 360;
            foreach (double snap in new[] { 0.0, 45.0, 90.0, 135.0, 180.0, 225.0, 270.0, 315.0 })
            {
                if (Math.Abs(normTarget - snap) < 2.2)
                {
                    target = snap > 180 ? snap - 360 : snap;
                    break;
                }
            }

            Angle = target;
        }

        public void SetLanguage(bool isEnglish)
        {
            _btnRotLeft.ToolTip = isEnglish ? "Rotate -15° (or scroll mouse wheel)" : "Xoay -15° (hoặc lăn chuột trên thước)";
            _btnRotRight.ToolTip = isEnglish ? "Rotate +15° (or scroll mouse wheel)" : "Xoay +15° (hoặc lăn chuột trên thước)";
            _btnFreeRot.ToolTip = isEnglish ? "Drag to free-rotate 360° around ruler center" : "Kéo giữ để quay tự do 360° quanh tâm thước";
            _btnAngle.ToolTip = isEnglish ? "Quick snap angle: 0° / 45° / 90° / -45°" : "Nhảy nhanh góc: 0° / 45° / 90° / -45°";
            _btnClose.ToolTip = isEnglish ? "Hide ruler" : "Ẩn thước kẻ";
        }

        private static void StyleSmallBtn(Button b, string text, RoutedEventHandler click)
        {
            b.Content = text;
            b.Width = 28;
            b.Height = 24;
            b.Margin = new Thickness(2, 0, 2, 0);
            b.Padding = new Thickness(0);
            b.FontSize = 11.5;
            b.FontWeight = FontWeights.Bold;
            b.Background = new SolidColorBrush(Color.FromArgb(220, 255, 255, 255));
            b.Foreground = new SolidColorBrush(Color.FromRgb(15, 23, 42));
            b.BorderBrush = new SolidColorBrush(Color.FromRgb(148, 163, 184));
            b.BorderThickness = new Thickness(1);
            b.Cursor = Cursors.Hand;
            b.Click += click;
        }

        private static bool IsInsideButton(DependencyObject? d)
        {
            while (d != null)
            {
                if (d is Button) return true;
                d = VisualTreeHelper.GetParent(d);
            }
            return false;
        }

        private void OnBodyMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_freeRotating) return;
            if (e.StylusDevice?.TabletDevice?.Type == TabletDeviceType.Touch) return;
            if (IsInsideButton(e.OriginalSource as DependencyObject)) return;
            if (Parent is not Canvas parentCanvas) return;

            _dragging = true;
            _dragStartInParent = e.GetPosition(parentCanvas);
            _startLeft = double.IsNaN(Canvas.GetLeft(this)) ? 0 : Canvas.GetLeft(this);
            _startTop = double.IsNaN(Canvas.GetTop(this)) ? 0 : Canvas.GetTop(this);
            CaptureMouse();
            e.Handled = true;
        }

        private void OnBodyMouseMove(object sender, MouseEventArgs e)
        {
            if (_freeRotating || !_dragging || Parent is not Canvas parentCanvas) return;
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                _dragging = false;
                if (IsMouseCaptured) ReleaseMouseCapture();
                return;
            }
            var cur = e.GetPosition(parentCanvas);
            Canvas.SetLeft(this, _startLeft + (cur.X - _dragStartInParent.X));
            Canvas.SetTop(this, _startTop + (cur.Y - _dragStartInParent.Y));
            e.Handled = true;
        }

        private void OnBodyMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_dragging) return;
            _dragging = false;
            ReleaseMouseCapture();
            e.Handled = true;
        }

        public Stroke? TrySnapStrokeToEdge(Stroke stroke, InkCanvas targetCanvas)
        {
            if (Visibility != Visibility.Visible || stroke.StylusPoints.Count < 3) return null;

            Point topA = TranslatePoint(new Point(0, 0), targetCanvas);
            Point topB = TranslatePoint(new Point(RulerWidth, 0), targetCanvas);
            Point botA = TranslatePoint(new Point(0, RulerHeight), targetCanvas);
            Point botB = TranslatePoint(new Point(RulerWidth, RulerHeight), targetCanvas);

            var snappedTop = TryProjectAlongEdge(stroke, topA, topB);
            if (snappedTop != null) return snappedTop;

            return TryProjectAlongEdge(stroke, botA, botB);
        }

        private static Stroke? TryProjectAlongEdge(Stroke stroke, Point edgeA, Point edgeB)
        {
            Vector edgeVec = edgeB - edgeA;
            double edgeLen = edgeVec.Length;
            if (edgeLen < 20) return null;
            Vector dir = edgeVec / edgeLen;

            double maxPerp = 0;
            double minT = double.MaxValue, maxT = double.MinValue;

            foreach (var sp in stroke.StylusPoints)
            {
                Vector ap = (Point)sp - edgeA;
                double t = ap.X * dir.X + ap.Y * dir.Y;
                double perp = Math.Abs(ap.X * (-dir.Y) + ap.Y * dir.X);
                if (perp > maxPerp) maxPerp = perp;
                if (t < minT) minT = t;
                if (t > maxT) maxT = t;
            }

            if (maxPerp > 34 || maxT < -24 || minT > edgeLen + 24) return null;
            if (maxT - minT < 14) return null;

            double clampedStart = Math.Clamp(minT, 0, edgeLen);
            double clampedEnd = Math.Clamp(maxT, 0, edgeLen);
            if (Math.Abs(clampedEnd - clampedStart) < 12) return null;

            Point p1 = edgeA + dir * clampedStart;
            Point p2 = edgeA + dir * clampedEnd;
            return ShapeRecognitionService.BuildStraightLineStroke(p1, p2, stroke.DrawingAttributes);
        }
    }
}