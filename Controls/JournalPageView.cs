using System;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ChinphaJournal.Models;

namespace ChinphaJournal.Controls
{
    public class JournalPageView : Border
    {
        public const double HeaderHeight = 68.0;

        public PageData Data { get; }
        public JournalInkCanvas Canvas { get; }

        private bool _isEnglish = false;

        private readonly Grid _pageRoot = new();
        private readonly Grid _bgGrid = new();
        private readonly Border _headerBgBorder = new();
        private readonly Border _bodyBgBorder = new();
        private readonly Image _pdfBgImage = new() { Stretch = Stretch.Uniform, IsHitTestVisible = false, Visibility = Visibility.Collapsed };

        private readonly Grid _headerDisplayGrid = new();
        private readonly TextBlock _titleDisplay = new();
        private readonly TextBlock _dateText = new();
        private readonly TextBox _titleEditBox = new();
        private readonly Button _btnTypeTitle = new();

        public event Action<JournalPageView>? PageActivated;
        public event Action<JournalPageView>? ContentChanged;
        public event Action<JournalPageView, Point>? BarrelSelectStarted;

        public JournalPageView(PageData data, bool isEnglish = false)
        {
            Data = data;
            _isEnglish = isEnglish;

            HorizontalAlignment = HorizontalAlignment.Center;
            VerticalAlignment = VerticalAlignment.Top;
            Margin = new Thickness(0, 0, 0, 26);
            BorderBrush = new SolidColorBrush(Color.FromRgb(148, 163, 184));
            BorderThickness = new Thickness(1);
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 16, ShadowDepth = 2, Opacity = 0.16, Color = Colors.Black
            };

            RenderOptions.SetBitmapScalingMode(_pdfBgImage, BitmapScalingMode.HighQuality);

            RequestBringIntoView += (_, e) => e.Handled = true;

            _bgGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(HeaderHeight) });
            _bgGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _headerBgBorder.BorderThickness = new Thickness(0, 0, 0, 1);
            Grid.SetRow(_headerBgBorder, 0);
            Grid.SetRow(_bodyBgBorder, 1);
            _bgGrid.Children.Add(_headerBgBorder);
            _bgGrid.Children.Add(_bodyBgBorder);
            _bgGrid.IsHitTestVisible = false;
            _pageRoot.Children.Add(_bgGrid);

            _pageRoot.Children.Add(_pdfBgImage);

            _headerDisplayGrid.Height = HeaderHeight;
            _headerDisplayGrid.VerticalAlignment = VerticalAlignment.Top;
            _headerDisplayGrid.Margin = new Thickness(24, 0, 62, 0);
            _headerDisplayGrid.IsHitTestVisible = false;
            _headerDisplayGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _headerDisplayGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _titleDisplay.FontSize = 20;
            _titleDisplay.FontWeight = FontWeights.Bold;
            _titleDisplay.VerticalAlignment = VerticalAlignment.Center;
            _titleDisplay.TextTrimming = TextTrimming.CharacterEllipsis;
            Grid.SetColumn(_titleDisplay, 0);
            _headerDisplayGrid.Children.Add(_titleDisplay);

            _dateText.Text = data.CreatedAt.ToString("dd/MM/yyyy");
            _dateText.FontSize = 12;
            _dateText.Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184));
            _dateText.VerticalAlignment = VerticalAlignment.Center;
            _dateText.Margin = new Thickness(12, 0, 0, 0);
            Grid.SetColumn(_dateText, 1);
            _headerDisplayGrid.Children.Add(_dateText);
            _pageRoot.Children.Add(_headerDisplayGrid);

            Canvas = new JournalInkCanvas { Background = Brushes.Transparent };
            Canvas.Strokes.StrokesChanged += (_, e) =>
            {
                bool touchesHeader = false;
                foreach (var s in e.Added)
                    if (s.GetBounds().Top < HeaderHeight - 4) { touchesHeader = true; break; }
                if (!touchesHeader)
                    foreach (var s in e.Removed)
                        if (s.GetBounds().Top < HeaderHeight - 4) { touchesHeader = true; break; }

                if (touchesHeader || string.IsNullOrWhiteSpace(Data.PageTitle))
                    UpdateTitleVisual();
            };
            Canvas.RequestBringIntoView += (_, e) => e.Handled = true;
            Canvas.PreviewStylusDown += (_, _) => { CommitTitleEdit(); PageActivated?.Invoke(this); };
            Canvas.PreviewMouseLeftButtonDown += (_, _) => { CommitTitleEdit(); PageActivated?.Invoke(this); };
            Canvas.BarrelSelectStarted += pt => { CommitTitleEdit(); PageActivated?.Invoke(this); BarrelSelectStarted?.Invoke(this, pt); };
            _pageRoot.Children.Add(Canvas);

            _titleEditBox.Height = 40;
            _titleEditBox.VerticalAlignment = VerticalAlignment.Top;
            _titleEditBox.Margin = new Thickness(24, 14, 150, 0);
            _titleEditBox.FontSize = 20;
            _titleEditBox.FontWeight = FontWeights.Bold;
            _titleEditBox.BorderThickness = new Thickness(0, 0, 0, 2);
            _titleEditBox.BorderBrush = new SolidColorBrush(Color.FromRgb(37, 99, 235));
            _titleEditBox.VerticalContentAlignment = VerticalAlignment.Center;
            _titleEditBox.Visibility = Visibility.Collapsed;
            _titleEditBox.KeyDown += (_, e) => { if (e.Key == Key.Enter || e.Key == Key.Escape) { CommitTitleEdit(); e.Handled = true; } };
            _titleEditBox.LostFocus += (_, _) => CommitTitleEdit();
            _pageRoot.Children.Add(_titleEditBox);

            _btnTypeTitle.Content = "⌨️";
            _btnTypeTitle.Width = 32;
            _btnTypeTitle.Height = 30;
            _btnTypeTitle.HorizontalAlignment = HorizontalAlignment.Right;
            _btnTypeTitle.VerticalAlignment = VerticalAlignment.Top;
            _btnTypeTitle.Margin = new Thickness(0, 19, 18, 0);
            _btnTypeTitle.Background = new SolidColorBrush(Color.FromArgb(24, 100, 116, 139));
            _btnTypeTitle.BorderThickness = new Thickness(0);
            _btnTypeTitle.Cursor = Cursors.Hand;
            _btnTypeTitle.Click += (_, e) => { e.Handled = true; PageActivated?.Invoke(this); StartTitleEdit(); };
            _pageRoot.Children.Add(_btnTypeTitle);

            Child = _pageRoot;
            SetLanguage(isEnglish);
            ApplyAppearance();
            LoadContentFromData(hitTestElements: false);
        }

        public void SetLanguage(bool isEnglish)
        {
            _isEnglish = isEnglish;
            _btnTypeTitle.ToolTip = isEnglish ? "Type page title with keyboard" : "Nhập tiêu đề trang bằng bàn phím";
            UpdateTitleVisual();
        }

        public bool IsBlankAndEmpty() =>
            Canvas.Strokes.Count == 0 && Canvas.Children.Count == 0
            && string.IsNullOrWhiteSpace(Data.BackgroundImageBase64)
            && string.IsNullOrWhiteSpace(Data.PageTitle);

        private void StartTitleEdit()
        {
            _titleEditBox.Text = Data.PageTitle ?? "";
            _titleDisplay.Visibility = Visibility.Collapsed;
            _titleEditBox.Visibility = Visibility.Visible;
            _titleEditBox.Focus();
            _titleEditBox.SelectAll();
        }

        public void CommitTitleEdit()
        {
            if (_titleEditBox.Visibility != Visibility.Visible) return;
            string newTitle = _titleEditBox.Text.Trim();
            _titleEditBox.Visibility = Visibility.Collapsed;
            _titleDisplay.Visibility = Visibility.Visible;

            if (newTitle != (Data.PageTitle ?? ""))
            {
                Data.PageTitle = newTitle;
                UpdateTitleVisual();
                ContentChanged?.Invoke(this);
            }
            else UpdateTitleVisual();
        }

        private bool HasInkInHeader()
        {
            foreach (var s in Canvas.Strokes)
                if (s.GetBounds().Top < HeaderHeight - 4) return true;
            return false;
        }

        private void UpdateTitleVisual(bool hidePlaceholder = false)
        {
            bool hasPdfBg = !string.IsNullOrWhiteSpace(Data.BackgroundImageBase64);
            bool dark = !hasPdfBg && Data.Tint == PaperTint.DarkBoard;
            _dateText.Visibility = hasPdfBg ? Visibility.Collapsed : Visibility.Visible;

            if (_titleEditBox.Visibility == Visibility.Visible) { _titleDisplay.Visibility = Visibility.Collapsed; return; }

            if (string.IsNullOrWhiteSpace(Data.PageTitle))
            {
                if (hidePlaceholder || hasPdfBg || HasInkInHeader())
                {
                    _titleDisplay.Text = "";
                    _titleDisplay.Visibility = Visibility.Collapsed;
                }
                else
                {
                    _titleDisplay.Text = _isEnglish
                        ? "Title (write directly or click ⌨️ to type)"
                        : "Tiêu đề (viết tay trực tiếp hoặc bấm ⌨️ để gõ)";
                    _titleDisplay.FontSize = 14;
                    _titleDisplay.FontWeight = FontWeights.Normal;
                    _titleDisplay.Foreground = new SolidColorBrush(dark ? Color.FromArgb(110, 161, 161, 170) : Color.FromArgb(120, 148, 163, 184));
                    _titleDisplay.Visibility = Visibility.Visible;
                }
            }
            else
            {
                _titleDisplay.Text = Data.PageTitle;
                _titleDisplay.FontSize = 20;
                _titleDisplay.FontWeight = FontWeights.Bold;
                _titleDisplay.Foreground = new SolidColorBrush(dark ? Color.FromRgb(244, 244, 245) : Color.FromRgb(17, 24, 39));
                _titleDisplay.Visibility = Visibility.Visible;
            }
        }

        public void ApplyAppearance()
        {
            var (w, h) = Data.GetDimensions();
            _pageRoot.Width = w; _pageRoot.Height = h;
            Canvas.Width = w; Canvas.Height = h;

            if (!string.IsNullOrWhiteSpace(Data.BackgroundImageBase64))
            {
                try
                {
                    var bi = new BitmapImage();
                    using (var ms = new MemoryStream(Convert.FromBase64String(Data.BackgroundImageBase64)))
                    {
                        bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.StreamSource = ms; bi.EndInit(); bi.Freeze();
                    }
                    _pdfBgImage.Source = bi; _pdfBgImage.Visibility = Visibility.Visible;
                    RenderOptions.SetBitmapScalingMode(_pdfBgImage, BitmapScalingMode.HighQuality);
                    _headerBgBorder.Background = Brushes.White; _headerBgBorder.BorderThickness = new Thickness(0);
                    _bodyBgBorder.Background = Brushes.White;
                    _titleEditBox.Background = Brushes.White;
                    _titleEditBox.Foreground = new SolidColorBrush(Color.FromRgb(17, 24, 39));
                    _titleEditBox.CaretBrush = _titleEditBox.Foreground;
                    UpdateTitleVisual();
                    return;
                }
                catch { }
            }

            _pdfBgImage.Source = null; _pdfBgImage.Visibility = Visibility.Collapsed;
            _headerBgBorder.BorderThickness = new Thickness(0, 0, 0, 1);

            Color bg = Data.Tint switch { PaperTint.Cream => Color.FromRgb(253, 249, 236), PaperTint.DarkBoard => Color.FromRgb(28, 30, 36), _ => Colors.White };
            Color lineColor = Data.Tint == PaperTint.DarkBoard ? Color.FromRgb(56, 60, 72) : Color.FromRgb(210, 224, 238);

            _headerBgBorder.Background = new SolidColorBrush(bg);
            _headerBgBorder.BorderBrush = new SolidColorBrush(Data.Tint == PaperTint.DarkBoard ? Color.FromRgb(64, 68, 82) : Color.FromRgb(220, 228, 238));
            _titleEditBox.Background = new SolidColorBrush(bg);
            _titleEditBox.Foreground = new SolidColorBrush(Data.Tint == PaperTint.DarkBoard ? Color.FromRgb(244, 244, 245) : Color.FromRgb(17, 24, 39));
            _titleEditBox.CaretBrush = _titleEditBox.Foreground;
            UpdateTitleVisual();

            if (Data.Template == PaperTemplate.Blank) { _bodyBgBorder.Background = new SolidColorBrush(bg); return; }

            if (Data.Template == PaperTemplate.Cornell)
            {
                double bodyH = Math.Max(100, h - HeaderHeight);
                var cg = new DrawingGroup();
                cg.Children.Add(new GeometryDrawing(new SolidColorBrush(bg), null, new RectangleGeometry(new Rect(0, 0, w, bodyH))));
                var linePen = new Pen(new SolidColorBrush(lineColor), 1);
                var marginPen = new Pen(new SolidColorBrush(Color.FromRgb(239, 128, 128)), 1.5);
                for (double y = 32; y < bodyH - 120; y += 32)
                    cg.Children.Add(new GeometryDrawing(null, linePen, new LineGeometry(new Point(0, y), new Point(w, y))));
                cg.Children.Add(new GeometryDrawing(null, marginPen, new LineGeometry(new Point(220, 0), new Point(220, bodyH - 120))));
                cg.Children.Add(new GeometryDrawing(null, marginPen, new LineGeometry(new Point(0, bodyH - 120), new Point(w, bodyH - 120))));
                _bodyBgBorder.Background = new DrawingBrush(cg) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top };
                return;
            }

            double step = Data.Template == PaperTemplate.RuledNarrow ? 24 : 32;
            var group = new DrawingGroup();
            group.Children.Add(new GeometryDrawing(new SolidColorBrush(bg), null, new RectangleGeometry(new Rect(0, 0, step, step))));
            var pen = new Pen(new SolidColorBrush(lineColor), 1);

            if (Data.Template == PaperTemplate.RuledMedium || Data.Template == PaperTemplate.RuledNarrow)
                group.Children.Add(new GeometryDrawing(null, pen, new LineGeometry(new Point(0, step - 0.5), new Point(step, step - 0.5))));
            else if (Data.Template == PaperTemplate.Grid)
            {
                group.Children.Add(new GeometryDrawing(null, pen, new LineGeometry(new Point(0, step - 0.5), new Point(step, step - 0.5))));
                group.Children.Add(new GeometryDrawing(null, pen, new LineGeometry(new Point(step - 0.5, 0), new Point(step - 0.5, step))));
            }
            else if (Data.Template == PaperTemplate.Dotted)
                group.Children.Add(new GeometryDrawing(new SolidColorBrush(lineColor), null, new EllipseGeometry(new Point(step / 2, step / 2), 1.4, 1.4)));

            _bodyBgBorder.Background = new DrawingBrush(group) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, step, step), ViewportUnits = BrushMappingMode.Absolute };
        }

        public void SetElementsHitTestable(bool enabled) { foreach (UIElement child in Canvas.Children) child.IsHitTestVisible = enabled; }
        public void ClearSelection() => Canvas.Select(new StrokeCollection(), Array.Empty<UIElement>());

        public void LoadContentFromData(bool hitTestElements)
        {
            Canvas.Strokes.Clear();
            Canvas.Children.Clear();

            if (!string.IsNullOrEmpty(Data.StrokesBase64))
            {
                try { using var ms = new MemoryStream(Convert.FromBase64String(Data.StrokesBase64)); Canvas.Strokes.Add(new StrokeCollection(ms)); }
                catch { }
            }

            foreach (var item in Data.Elements)
            {
                var el = BuildElementFromData(item, hitTestElements);
                if (el != null)
                {
                    InkCanvas.SetLeft(el, item.Left);
                    InkCanvas.SetTop(el, item.Top);
                    Canvas.Children.Add(el);
                }
            }
            UpdateTitleVisual();
        }

        public void SaveContentToData()
        {
            CommitTitleEdit();
            using (var ms = new MemoryStream()) { Canvas.Strokes.Save(ms); Data.StrokesBase64 = Convert.ToBase64String(ms.ToArray()); }

            Data.Elements.Clear();
            foreach (UIElement child in Canvas.Children)
            {
                double left = double.IsNaN(InkCanvas.GetLeft(child)) ? 0 : InkCanvas.GetLeft(child);
                double top = double.IsNaN(InkCanvas.GetTop(child)) ? 0 : InkCanvas.GetTop(child);
                double rot = (child is FrameworkElement fe && fe.RenderTransform is RotateTransform rt) ? rt.Angle : 0;

                if (child is Image img && img.Source is BitmapSource bs)
                {
                    Data.Elements.Add(new PageElementData
                    {
                        Kind = "IMAGE", Payload = BitmapSourceToPngBase64(bs), Left = left, Top = top,
                        Width = double.IsNaN(img.Width) ? img.ActualWidth : img.Width,
                        Height = double.IsNaN(img.Height) ? img.ActualHeight : img.Height,
                        Rotation = rot
                    });
                }
                else if (child is Border b && b.Tag is string tag)
                {
                    string kind = tag.StartsWith("RTF:") ? "RTF" : (tag.StartsWith("TAPE:") ? "TAPE" : "TXT");
                    string payload = tag.IndexOf(':') >= 0 ? tag[(tag.IndexOf(':') + 1)..] : "";
                    Data.Elements.Add(new PageElementData
                    {
                        Kind = kind, Payload = payload, Left = left, Top = top,
                        Width = double.IsNaN(b.Width) ? b.ActualWidth : b.Width,
                        Height = double.IsNaN(b.Height) ? b.ActualHeight : b.Height,
                        Rotation = rot
                    });
                }
            }
        }

        public BitmapSource RenderThumbnail(int targetWidth = 148)
        {
            var (w, h) = Data.GetDimensions();
            int pxW = Math.Max(40, targetWidth);
            int pxH = Math.Max(40, (int)Math.Round(pxW * h / Math.Max(1.0, w)));
            return RenderPageCore(pxW, pxH, 96.0, hideChrome: true, drawToLogicalSize: false);
        }

        public BitmapSource RenderForExport(double dpi = 144.0)
        {
            ClearSelection();
            var (w, h) = Data.GetDimensions();
            int pxW = Math.Max(1, (int)Math.Round(w * dpi / 96.0));
            int pxH = Math.Max(1, (int)Math.Round(h * dpi / 96.0));
            return RenderPageCore(pxW, pxH, dpi, hideChrome: true, drawToLogicalSize: true);
        }

        private BitmapSource RenderPageCore(int pxW, int pxH, double dpi, bool hideChrome, bool drawToLogicalSize)
        {
            CommitTitleEdit();
            var (w, h) = Data.GetDimensions();
            var prevBtnVis = _btnTypeTitle.Visibility;
            if (hideChrome) { _btnTypeTitle.Visibility = Visibility.Collapsed; UpdateTitleVisual(hidePlaceholder: true); }

            try
            {
                if (_pageRoot.ActualWidth <= 0 || _pageRoot.ActualHeight <= 0)
                {
                    var sz = new Size(w, h); _pageRoot.Measure(sz); _pageRoot.Arrange(new Rect(sz));
                }
                _pageRoot.UpdateLayout();

                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    var vb = new VisualBrush(_pageRoot) { Stretch = Stretch.Fill };
                    dc.DrawRectangle(vb, null, drawToLogicalSize ? new Rect(0, 0, w, h) : new Rect(0, 0, pxW, pxH));
                }

                var rtb = new RenderTargetBitmap(pxW, pxH, dpi, dpi, PixelFormats.Pbgra32);
                rtb.Render(dv); rtb.Freeze();
                return rtb;
            }
            finally
            {
                if (hideChrome) { _btnTypeTitle.Visibility = prevBtnVis; UpdateTitleVisual(hidePlaceholder: false); _pageRoot.UpdateLayout(); }
            }
        }

        public static UIElement? BuildElementFromData(PageElementData item, bool hitTest)
        {
            FrameworkElement? el = null;
            if (item.Kind == "IMAGE" && !string.IsNullOrEmpty(item.Payload))
            {
                try
                {
                    var bi = new BitmapImage();
                    using (var ms = new MemoryStream(Convert.FromBase64String(item.Payload)))
                    {
                        bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.StreamSource = ms; bi.EndInit(); bi.Freeze();
                    }
                    var imgEl = new Image { Source = bi, Width = Math.Max(40, item.Width), Height = Math.Max(40, item.Height), Stretch = Stretch.Uniform, IsHitTestVisible = hitTest };
                    RenderOptions.SetBitmapScalingMode(imgEl, BitmapScalingMode.HighQuality);
                    el = imgEl;
                }
                catch { return null; }
            }
            else if (item.Kind == "RTF") el = CreateWordBorder(item.Payload, Math.Max(160, item.Width), hitTest);
            else if (item.Kind == "TXT") el = CreateTextBorder(item.Payload, Math.Max(140, item.Width), hitTest);
            else if (item.Kind == "TAPE") el = CreateTapeBorder(Math.Max(80, item.Width), Math.Max(28, item.Height), hitTest);

            if (el != null && Math.Abs(item.Rotation) > 0.01)
            {
                el.RenderTransformOrigin = new Point(0.5, 0.5);
                el.RenderTransform = new RotateTransform(item.Rotation);
            }
            return el;
        }

        public static Border CreateWordBorder(string rtf, double width, bool hitTest)
        {
            var rtb = new RichTextBox { Background = Brushes.Transparent, BorderThickness = new Thickness(0), IsReadOnly = true, IsHitTestVisible = false, Padding = new Thickness(4) };
            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(rtf)))
                new TextRange(rtb.Document.ContentStart, rtb.Document.ContentEnd).Load(ms, DataFormats.Rtf);
            return new Border
            {
                Child = rtb, Tag = "RTF:" + rtf, Width = width,
                Background = new SolidColorBrush(Color.FromArgb(14, 37, 99, 235)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(60, 148, 163, 184)),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), IsHitTestVisible = hitTest
            };
        }

        public static Border CreateTextBorder(string text, double width, bool hitTest)
        {
            var tb = new TextBlock { Text = text, FontSize = 16, Foreground = new SolidColorBrush(Color.FromRgb(24, 24, 27)), TextWrapping = TextWrapping.Wrap, Padding = new Thickness(6), IsHitTestVisible = false };
            return new Border
            {
                Child = tb, Tag = "TXT:" + text, Width = width,
                Background = new SolidColorBrush(Color.FromArgb(16, 37, 99, 235)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(70, 148, 163, 184)),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
                IsHitTestVisible = hitTest
            };
        }

        public static Border CreateTapeBorder(double width, double height, bool hitTest)
        {
            var lbl = new TextBlock
            {
                Text = "👁️",
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(120, 53, 15)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            return new Border
            {
                Child = lbl,
                Tag = "TAPE:HIDDEN",
                Width = width,
                Height = height,
                CornerRadius = new CornerRadius(5),
                Background = new SolidColorBrush(Color.FromRgb(251, 191, 36)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(217, 119, 6)),
                BorderThickness = new Thickness(1.5),
                Opacity = 0.96,
                IsHitTestVisible = hitTest
            };
        }

        public static bool ToggleTapeReveal(Border tape)
        {
            if (tape.Tag is not string tag || !tag.StartsWith("TAPE:")) return false;
            bool revealed = tag == "TAPE:REVEALED";
            if (revealed)
            {
                tape.Tag = "TAPE:HIDDEN";
                tape.Opacity = 0.96;
            }
            else
            {
                tape.Tag = "TAPE:REVEALED";
                tape.Opacity = 0.16;
            }
            return true;
        }

        private static string BitmapSourceToPngBase64(BitmapSource src)
        {
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(src));
            using var ms = new MemoryStream(); encoder.Save(ms);
            return Convert.ToBase64String(ms.ToArray());
        }
    }
}