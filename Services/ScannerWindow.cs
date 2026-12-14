using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Devices.Enumeration;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;
using Windows.Security.Cryptography;
using Windows.Storage.Streams;
using Drawing = System.Drawing;
using Shapes = System.Windows.Shapes;

namespace ChinphaJournal.Services
{
    public sealed class ScannerWindow : Window
    {
        private enum Stage { Camera, CropCorners, FilterPreview }

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        private Stage _stage;
        private Drawing.Bitmap? _rawBmp;
        private Drawing.Bitmap? _warpedBmp;
        private Drawing.Bitmap? _filteredBmp;
        private Point[] _normCorners = DocumentScannerService.DefaultFullCorners();
        private ScanFilterMode _mode = ScanFilterMode.DocumentScan;

        // Windows Camera (MediaCapture)
        private List<DeviceInformation> _cameras = new();
        private MediaCapture? _mediaCapture;
        private MediaFrameReader? _frameReader;
        private int _processingFrame = 0;
        private readonly object _frameLock = new();
        private BitmapSource? _latestPreviewSource;

        // UI controls
        private readonly TextBlock _titleText = new() { FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
        private readonly ComboBox _cameraCombo = new() { Width = 220, Height = 30, Margin = new Thickness(12, 0, 0, 0), Visibility = Visibility.Collapsed };
        private readonly Grid _stageHost = new() { Background = new SolidColorBrush(Color.FromRgb(18, 18, 22)) };
        private readonly Image _displayImage = new() { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        private readonly Canvas _cornerCanvas = new() { Visibility = Visibility.Collapsed };
        private readonly Shapes.Polygon _quadPoly = new()
        {
            Stroke = new SolidColorBrush(Color.FromRgb(56, 189, 248)),
            StrokeThickness = 2.5,
            Fill = new SolidColorBrush(Color.FromArgb(35, 56, 189, 248)),
            IsHitTestVisible = false
        };
        private readonly Border[] _handles = new Border[4];
        private int _draggingCorner = -1;
        private readonly TextBlock _cameraInfoText = new()
        {
            Text = "Đang khởi động Camera Windows...",
            Foreground = Brushes.LightGray,
            FontSize = 14,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };

        private readonly StackPanel _bottomBar = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        private Button[] _modeButtons = Array.Empty<Button>();

        public BitmapSource? ResultImage { get; private set; }

        public ScannerWindow(Drawing.Bitmap? existingImage = null)
        {
            Title = "ChinphaJournal - Camera & Quét tài liệu";
            Width = 980;
            Height = 700;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(Color.FromRgb(20, 20, 24));

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Top bar
            var topBar = new Border { Background = new SolidColorBrush(Color.FromRgb(28, 28, 34)), Padding = new Thickness(16, 10, 16, 10) };
            var topStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            topStack.Children.Add(_titleText);
            topStack.Children.Add(_cameraCombo);
            topBar.Child = topStack;
            Grid.SetRow(topBar, 0);
            root.Children.Add(topBar);

            // Stage area
            _stageHost.Children.Add(_displayImage);
            _stageHost.Children.Add(_cameraInfoText);
            _cornerCanvas.Children.Add(_quadPoly);
            for (int i = 0; i < 4; i++)
            {
                int idx = i;
                var dot = new Shapes.Ellipse
                {
                    Width = 16,
                    Height = 16,
                    Fill = Brushes.White,
                    Stroke = new SolidColorBrush(Color.FromRgb(37, 99, 235)),
                    StrokeThickness = 3,
                    IsHitTestVisible = false
                };
                var handle = new Border
                {
                    Width = 34,
                    Height = 34,
                    Background = Brushes.Transparent,
                    Child = dot,
                    Cursor = Cursors.Hand
                };
                handle.MouseLeftButtonDown += (_, e) =>
                {
                    _draggingCorner = idx;
                    handle.CaptureMouse();
                    e.Handled = true;
                };
                handle.MouseMove += (_, e) =>
                {
                    if (_draggingCorner != idx) return;
                    UpdateCornerFromCanvasPoint(idx, e.GetPosition(_cornerCanvas));
                    e.Handled = true;
                };
                handle.MouseLeftButtonUp += (_, e) =>
                {
                    if (_draggingCorner != idx) return;
                    _draggingCorner = -1;
                    handle.ReleaseMouseCapture();
                    e.Handled = true;
                };
                _handles[i] = handle;
                _cornerCanvas.Children.Add(handle);
            }
            _stageHost.Children.Add(_cornerCanvas);
            _stageHost.SizeChanged += (_, _) => { if (_stage == Stage.CropCorners) UpdateCornerVisuals(); };
            Grid.SetRow(_stageHost, 1);
            root.Children.Add(_stageHost);

            // Bottom bar
            var bottomBorder = new Border { Background = new SolidColorBrush(Color.FromRgb(28, 28, 34)), Padding = new Thickness(12, 12, 12, 12), Child = _bottomBar };
            Grid.SetRow(bottomBorder, 2);
            root.Children.Add(bottomBorder);

            Content = root;

            _cameraCombo.SelectionChanged += async (_, _) =>
            {
                if (_stage == Stage.Camera && _cameraCombo.SelectedIndex >= 0 && _cameraCombo.SelectedIndex < _cameras.Count)
                    await StartCameraAsync(_cameras[_cameraCombo.SelectedIndex].Id);
            };

            Loaded += async (_, _) =>
            {
                if (existingImage != null)
                {
                    _rawBmp = new Drawing.Bitmap(existingImage);
                    EnterCropStage(autoDetect: true);
                }
                else
                {
                    await EnterCameraStageAsync();
                }
            };

            Closed += async (_, _) =>
            {
                await StopCameraAsync();
                _rawBmp?.Dispose();
                _warpedBmp?.Dispose();
                _filteredBmp?.Dispose();
            };
        }

        private static Button MakeBtn(string text, string bgHex, RoutedEventHandler onClick)
        {
            var b = new Button
            {
                Content = text,
                Height = 36,
                Padding = new Thickness(14, 0, 14, 0),
                Margin = new Thickness(5, 0, 5, 0),
                Background = (Brush)new BrushConverter().ConvertFromString(bgHex)!,
                Foreground = Brushes.White,
                FontWeight = FontWeights.SemiBold,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand
            };
            b.Click += onClick;
            return b;
        }

        // ==================== GIAI ĐOẠN 1: CAMERA WINDOWS ====================
        private async Task EnterCameraStageAsync()
        {
            _stage = Stage.Camera;
            _titleText.Text = "📷 Camera Windows";
            _cornerCanvas.Visibility = Visibility.Collapsed;
            _cameraCombo.Visibility = Visibility.Visible;
            _cameraInfoText.Visibility = Visibility.Visible;
            _displayImage.Source = null;

            _bottomBar.Children.Clear();
            _bottomBar.Children.Add(MakeBtn("📸 Chụp ảnh", "#2563EB", async (_, _) => await CapturePhotoAsync()));
            _bottomBar.Children.Add(MakeBtn("📁 Hoặc chọn ảnh từ máy", "#3F3F46", async (_, _) => await PickFileInsteadAsync()));
            _bottomBar.Children.Add(MakeBtn("Đóng", "#7F1D1D", (_, _) => { DialogResult = false; Close(); }));

            try
            {
                var found = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
                _cameras = found.ToList();
                _cameraCombo.Items.Clear();
                foreach (var c in _cameras) _cameraCombo.Items.Add(c.Name);

                if (_cameras.Count == 0)
                {
                    _cameraInfoText.Text = "Không tìm thấy Camera nào trên máy. Bạn có thể bấm 'Chọn ảnh từ máy'.";
                    return;
                }

                // Ưu tiên camera sau trên Tablet nếu có
                int backIdx = _cameras.FindIndex(c => c.EnclosureLocation?.Panel == Windows.Devices.Enumeration.Panel.Back);
                _cameraCombo.SelectedIndex = backIdx >= 0 ? backIdx : 0;
            }
            catch (Exception ex)
            {
                _cameraInfoText.Text = "Không khởi tạo được Camera: " + ex.Message;
            }
        }

        private async Task StartCameraAsync(string deviceId)
        {
            await StopCameraAsync();
            _cameraInfoText.Text = "Đang mở camera...";
            _cameraInfoText.Visibility = Visibility.Visible;

            try
            {
                _mediaCapture = new MediaCapture();
                await _mediaCapture.InitializeAsync(new MediaCaptureInitializationSettings
                {
                    VideoDeviceId = deviceId,
                    StreamingCaptureMode = StreamingCaptureMode.Video,
                    MemoryPreference = MediaCaptureMemoryPreference.Cpu
                });

                var source = _mediaCapture.FrameSources.Values.FirstOrDefault(s =>
                    s.Info.SourceKind == MediaFrameSourceKind.Color &&
                    (s.Info.MediaStreamType == MediaStreamType.VideoPreview || s.Info.MediaStreamType == MediaStreamType.VideoRecord))
                    ?? _mediaCapture.FrameSources.Values.FirstOrDefault();

                if (source == null)
                {
                    _cameraInfoText.Text = "Camera này không hỗ trợ luồng xem trước.";
                    return;
                }

                _frameReader = await _mediaCapture.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Bgra8);
                _frameReader.FrameArrived += FrameReader_FrameArrived;
                var status = await _frameReader.StartAsync();
                if (status == MediaFrameReaderStartStatus.Success)
                    _cameraInfoText.Visibility = Visibility.Collapsed;
                else
                    _cameraInfoText.Text = $"Không bật được luồng camera ({status}). Kiểm tra quyền Camera trong Windows Settings.";
            }
            catch (Exception ex)
            {
                _cameraInfoText.Text = "Lỗi mở Camera (kiểm tra quyền Camera của Windows): " + ex.Message;
            }
        }

        private void FrameReader_FrameArrived(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
        {
            if (Interlocked.CompareExchange(ref _processingFrame, 1, 0) != 0) return;
            try
            {
                using var frame = sender.TryAcquireLatestFrame();
                var sb = frame?.VideoMediaFrame?.SoftwareBitmap;
                if (sb == null) return;

                SoftwareBitmap? bgra = null;
                try
                {
                    bgra = (sb.BitmapPixelFormat == BitmapPixelFormat.Bgra8 && sb.BitmapAlphaMode == BitmapAlphaMode.Premultiplied)
                        ? sb
                        : SoftwareBitmap.Convert(sb, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);

                    int w = bgra.PixelWidth, h = bgra.PixelHeight;
                    uint len = (uint)(w * h * 4);
                    var winBuf = new Windows.Storage.Streams.Buffer(len) { Length = len };
                    bgra.CopyToBuffer(winBuf);
                    CryptographicBuffer.CopyToByteArray(winBuf, out byte[] pixels);

                    var bs = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
                    bs.Freeze();
                    lock (_frameLock) { _latestPreviewSource = bs; }

                    Dispatcher.BeginInvoke(() =>
                    {
                        if (_stage == Stage.Camera)
                        {
                            _displayImage.Source = bs;
                            _cameraInfoText.Visibility = Visibility.Collapsed;
                        }
                    }, DispatcherPriority.Render);
                }
                finally
                {
                    if (bgra != null && !ReferenceEquals(bgra, sb)) bgra.Dispose();
                }
            }
            catch { }
            finally { Interlocked.Exchange(ref _processingFrame, 0); }
        }

        private async Task StopCameraAsync()
        {
            try
            {
                if (_frameReader != null)
                {
                    _frameReader.FrameArrived -= FrameReader_FrameArrived;
                    await _frameReader.StopAsync();
                    _frameReader.Dispose();
                    _frameReader = null;
                }
            }
            catch { }
            try { _mediaCapture?.Dispose(); _mediaCapture = null; } catch { }
        }

        private async Task CapturePhotoAsync()
        {
            BitmapSource? fallbackPreview;
            lock (_frameLock) { fallbackPreview = _latestPreviewSource; }

            Drawing.Bitmap? captured = null;
            if (_mediaCapture != null)
            {
                try
                {
                    using var ras = new InMemoryRandomAccessStream();
                    await _mediaCapture.CapturePhotoToStreamAsync(ImageEncodingProperties.CreateJpeg(), ras);
                    ras.Seek(0);
                    uint size = (uint)ras.Size;
                    var reader = new DataReader(ras.GetInputStreamAt(0));
                    await reader.LoadAsync(size);
                    byte[] bytes = new byte[size];
                    reader.ReadBytes(bytes);
                    using var ms = new MemoryStream(bytes);
                    using var tmp = new Drawing.Bitmap(ms);
                    captured = new Drawing.Bitmap(tmp);
                }
                catch { }
            }

            if (captured == null && fallbackPreview != null)
                captured = BitmapSourceToBitmap(fallbackPreview);

            if (captured == null)
            {
                MessageBox.Show("Chưa nhận được hình từ camera!");
                return;
            }

            await StopCameraAsync();
            _rawBmp?.Dispose();
            _rawBmp = captured;
            EnterCropStage(autoDetect: true);
        }

        private async Task PickFileInsteadAsync()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Ảnh (*.jpg;*.jpeg;*.png;*.bmp)|*.jpg;*.jpeg;*.png;*.bmp" };
            if (dlg.ShowDialog() != true) return;
            await StopCameraAsync();
            _rawBmp?.Dispose();
            _rawBmp = new Drawing.Bitmap(dlg.FileName);
            EnterCropStage(autoDetect: true);
        }

        // ==================== GIAI ĐOẠN 2: TỰ BẮT & KÉO CHỈNH 4 GÓC GIẤY ====================
        private void EnterCropStage(bool autoDetect)
        {
            if (_rawBmp == null) return;
            _stage = Stage.CropCorners;
            _titleText.Text = "📐 Căn 4 góc tài liệu (Kéo 4 chấm tròn để chỉnh nếu cần)";
            _cameraCombo.Visibility = Visibility.Collapsed;
            _cameraInfoText.Visibility = Visibility.Collapsed;

            _displayImage.Source = BitmapToBitmapSource(_rawBmp);
            if (autoDetect) _normCorners = DocumentScannerService.DetectDocumentCorners(_rawBmp);
            _cornerCanvas.Visibility = Visibility.Visible;

            _bottomBar.Children.Clear();
            _bottomBar.Children.Add(MakeBtn("📷 Chụp lại", "#3F3F46", async (_, _) => await EnterCameraStageAsync()));
            _bottomBar.Children.Add(MakeBtn("🎯 Tự bắt 4 góc", "#0F766E", (_, _) =>
            {
                _normCorners = DocumentScannerService.DetectDocumentCorners(_rawBmp);
                UpdateCornerVisuals();
            }));
            _bottomBar.Children.Add(MakeBtn("⬜ Toàn ảnh", "#3F3F46", (_, _) =>
            {
                _normCorners = DocumentScannerService.DefaultFullCorners();
                UpdateCornerVisuals();
            }));
            _bottomBar.Children.Add(MakeBtn("Tiếp tục chọn chế độ lọc →", "#2563EB", (_, _) => EnterFilterStage()));

            Dispatcher.BeginInvoke(UpdateCornerVisuals, DispatcherPriority.Loaded);
        }

        private Rect GetDisplayedImageRect()
        {
            if (_rawBmp == null || _stageHost.ActualWidth <= 0 || _stageHost.ActualHeight <= 0)
                return new Rect(0, 0, 1, 1);

            double scale = Math.Min(_stageHost.ActualWidth / _rawBmp.Width, _stageHost.ActualHeight / _rawBmp.Height);
            double w = _rawBmp.Width * scale;
            double h = _rawBmp.Height * scale;
            return new Rect((_stageHost.ActualWidth - w) / 2.0, (_stageHost.ActualHeight - h) / 2.0, w, h);
        }

        private void UpdateCornerVisuals()
        {
            var r = GetDisplayedImageRect();
            var pts = new PointCollection();
            for (int i = 0; i < 4; i++)
            {
                double x = r.X + _normCorners[i].X * r.Width;
                double y = r.Y + _normCorners[i].Y * r.Height;
                pts.Add(new Point(x, y));
                Canvas.SetLeft(_handles[i], x - _handles[i].Width / 2.0);
                Canvas.SetTop(_handles[i], y - _handles[i].Height / 2.0);
            }
            _quadPoly.Points = pts;
        }

        private void UpdateCornerFromCanvasPoint(int idx, Point pt)
        {
            var r = GetDisplayedImageRect();
            if (r.Width <= 1 || r.Height <= 1) return;
            double nx = Math.Clamp((pt.X - r.X) / r.Width, 0.0, 1.0);
            double ny = Math.Clamp((pt.Y - r.Y) / r.Height, 0.0, 1.0);
            _normCorners[idx] = new Point(nx, ny);
            UpdateCornerVisuals();
        }

        // ==================== GIAI ĐOẠN 3: CHỌN 4 CHẾ ĐỘ LỌC KIỂU XIAOMI & CHÈN ====================
        private void EnterFilterStage()
        {
            if (_rawBmp == null) return;
            _stage = Stage.FilterPreview;
            _titleText.Text = "✨ Chọn chế độ xử lý tài liệu";
            _cornerCanvas.Visibility = Visibility.Collapsed;

            _warpedBmp?.Dispose();
            _warpedBmp = DocumentScannerService.WarpPerspective(_rawBmp, _normCorners);

            _bottomBar.Children.Clear();
            _bottomBar.Children.Add(MakeBtn("← Chỉnh 4 góc", "#3F3F46", (_, _) => EnterCropStage(autoDetect: false)));

            var bOrig = MakeBtn("🖼️ Không quét", "#3F3F46", (_, _) => ApplyFilterPreview(ScanFilterMode.Original));
            var bSharp = MakeBtn("🔍 Chỉ làm nét", "#3F3F46", (_, _) => ApplyFilterPreview(ScanFilterMode.Sharpen));
            var bScan = MakeBtn("📄 Quét tài liệu", "#2563EB", (_, _) => ApplyFilterPreview(ScanFilterMode.DocumentScan));
            var bBw = MakeBtn("🏁 Đen trắng", "#3F3F46", (_, _) => ApplyFilterPreview(ScanFilterMode.BlackAndWhite));
            _modeButtons = new[] { bOrig, bSharp, bScan, bBw };
            foreach (var mb in _modeButtons) _bottomBar.Children.Add(mb);

            _bottomBar.Children.Add(MakeBtn("✅ Chèn vào trang", "#16A34A", (_, _) =>
            {
                if (_filteredBmp != null)
                {
                    ResultImage = BitmapToBitmapSource(_filteredBmp);
                    DialogResult = true;
                    Close();
                }
            }));

            ApplyFilterPreview(_mode);
        }

        private void ApplyFilterPreview(ScanFilterMode mode)
        {
            if (_warpedBmp == null) return;
            _mode = mode;
            for (int i = 0; i < _modeButtons.Length; i++)
            {
                _modeButtons[i].Background = new SolidColorBrush(i == (int)mode
                    ? Color.FromRgb(37, 99, 235)
                    : Color.FromRgb(63, 63, 70));
            }

            _filteredBmp?.Dispose();
            _filteredBmp = DocumentScannerService.ApplyFilter(_warpedBmp, mode);
            _displayImage.Source = BitmapToBitmapSource(_filteredBmp);
        }

        private static BitmapSource BitmapToBitmapSource(Drawing.Bitmap bmp)
        {
            IntPtr hBitmap = bmp.GetHbitmap();
            try
            {
                var src = Imaging.CreateBitmapSourceFromHBitmap(hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
            finally { DeleteObject(hBitmap); }
        }

        private static Drawing.Bitmap BitmapSourceToBitmap(BitmapSource src)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(src));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            ms.Position = 0;
            using var tmp = new Drawing.Bitmap(ms);
            return new Drawing.Bitmap(tmp);
        }
    }
}