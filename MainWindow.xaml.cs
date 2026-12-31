using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ChinphaJournal.Controls;
using ChinphaJournal.Models;
using ChinphaJournal.Services;
using Drawing = System.Drawing;
using DrawingImaging = System.Drawing.Imaging;
using Shapes = System.Windows.Shapes;
using WinForms = System.Windows.Forms;

namespace ChinphaJournal
{
    public partial class MainWindow : Window
    {
        private enum ActiveMode { PenSlot, Eraser, Select, Laser }
        private enum InputModalKind { None, InsertTextBox, SaveStamp }

        private class UndoEntry
        {
            public required JournalPageView TargetPage { get; init; }
            public List<Stroke> AddedStrokes { get; } = new();
            public List<Stroke> RemovedStrokes { get; } = new();
            public List<UIElement> AddedElements { get; } = new();
            public List<UIElement> RemovedElements { get; } = new();
        }

        private class SidebarThumbItem
        {
            public required Border Card { get; init; }
            public required Image ThumbImage { get; init; }
            public required TextBlock Label { get; init; }
        }

        private static readonly string ConfigDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ChinphaJournal");
        private static readonly string ConfigPath = Path.Combine(ConfigDir, "journal_config.json");

        private JournalConfig _config = new();
        private List<NotebookData> _notebooks = new();
        private NotebookData? _currentNotebook;
        private NotebookData? _editingNotebook;
        private string _dialogCoverColor = "#2563EB";
        private string? _dialogCoverImageBase64 = null;
        private string _dialogDefaultName = "Sổ tay 1";

        private readonly DispatcherTimer _holdSnapTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };
        private JournalPageView? _holdSnapPage;
        private StylusPointCollection? _holdSnapPoints;
        private Point _holdSnapAnchor;
        private Stroke? _holdSnapPreviewStroke;

        private readonly List<JournalPageView> _pageViews = new();
        private readonly List<SidebarThumbItem> _thumbItems = new();
        private int _currentPageIndex = 0;
        private JournalPageView? _selectedPage;

        private ActiveMode _activeMode = ActiveMode.PenSlot;
        private int _editingSlotIndex = 0;
        private bool _updatingUi = false;
        private InputModalKind _inputModalKind = InputModalKind.None;

        private bool _isFocusMode = false;
        private bool _sidebarBeforeFocus = true;

        private ActiveMode _modeBeforeBarrel = ActiveMode.PenSlot;
        private bool _barrelLassoActive = false;
        private Point _downPoint;
        private bool _autoExitSelectAfterPlacement = false;

        private UIElement? _copiedElementTemplate = null;
        private StrokeCollection? _copiedStrokesTemplate = null;

        private readonly Stack<UndoEntry> _undoStack = new();
        private readonly Stack<UndoEntry> _redoStack = new();
        private bool _suppressUndo = false;
        private readonly DispatcherTimer _autoSaveTimer = new() { Interval = TimeSpan.FromSeconds(4) };
        private readonly DispatcherTimer _thumbTimer = new() { Interval = TimeSpan.FromMilliseconds(800) };
        private readonly DispatcherTimer _scrollBgTimer = new() { Interval = TimeSpan.FromMilliseconds(70) };
        private readonly HashSet<JournalPageView> _dirtyThumbPages = new();
        private bool _isDirty = false;

        // Theo dõi nhiều file Word (.doc/.docx) để tự reload khi lưu
        private readonly Dictionary<string, FileSystemWatcher> _docxWatchers = new(StringComparer.OrdinalIgnoreCase);
        private readonly DispatcherTimer _docxReloadTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
        private readonly HashSet<string> _pendingDocxPaths = new(StringComparer.OrdinalIgnoreCase);
        private bool _isReloadingDocx = false;
        private bool _isImportingDoc = false;
        private DateTime _lastAddPageTap = DateTime.MinValue;
        private bool _sidebarDragDown = false;
        private bool _sidebarDragging = false;
        private int _sidebarDragStylusId = -1;
        private Point _sidebarDragStart;
        private double _sidebarStartOffset;
        private DateTime _sidebarLastDragEnd = DateTime.MinValue;

        private int _smartTouchId = -1;
        private Point _smartTouchStart;
        private DateTime _smartTouchStartTime;
        private JournalPageView? _smartTouchPage;
        private bool _smartTouchOnAddCard = false;

        private bool _isFreeRotating = false;
        private int _rotTouchId = -1;
        private Point _rotCenterCanvas;
        private double _rotStartPointerAngle;
        private double _rotLastAppliedAngle;
        private double _rotSliderLastVal;

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        public MainWindow()
        {
            InitializeComponent();
            WireShortcutsAndTooltips();
            ApplyWindowIcon();
            AttachSidebarTouchAndStylusScroll();

            _scrollBgTimer.Tick += (_, _) =>
            {
                _scrollBgTimer.Stop();
                UpdateVisibleBackgroundWindow();
            };

            SidebarScroll.ScrollChanged += (_, _) =>
            {
                if (EditorView.Visibility != Visibility.Visible || PageSidebarBorder.Visibility != Visibility.Visible) return;
                RefreshVisibleThumbnailsByViewport();
            };

            LoadConfig();

            ChkScratchOut.Checked += (_, _) => { _config.EnableScratchOut = true; SaveConfig(); };
            ChkScratchOut.Unchecked += (_, _) => { _config.EnableScratchOut = false; SaveConfig(); };
            ChkMouseDraw.Checked += (_, _) => { _config.AllowMouseDraw = true; ApplyMouseDrawAll(); SaveConfig(); };
            ChkMouseDraw.Unchecked += (_, _) => { _config.AllowMouseDraw = false; ApplyMouseDrawAll(); SaveConfig(); };
            FloatingRuler.CloseRequested += () => ToggleRuler(false);

            _autoSaveTimer.Tick += (_, _) =>
            {
                if (_isDirty && _currentNotebook != null) SaveCurrentNotebookToDisk();
            };
            _autoSaveTimer.Start();
            _holdSnapTimer.Tick += (_, _) => OnHoldSnapTick();
            _ = CheckGitHubUpdateAsync();

            _thumbTimer.Tick += (_, _) =>
            {
                _thumbTimer.Stop();
                FlushDirtyThumbnails();
            };

            _docxReloadTimer.Tick += async (_, _) =>
            {
                _docxReloadTimer.Stop();
                await ReloadPendingDocxAsync();
            };

            Activated += async (_, _) =>
            {
                if (_pendingDocxPaths.Count > 0)
                {
                    _docxReloadTimer.Stop();
                    await ReloadPendingDocxAsync();
                }
            };

            Closed += (_, _) =>
            {
                DisposeAllDocxWatchers();
                SaveConfig();
                if (_isDirty && _currentNotebook != null) SaveCurrentNotebookToDisk();
            };

            SyncSettingsControls();
            ApplyTheme(_config.DarkMode);
            ApplyLanguage(_config.Language);
            ApplyDockPosition(_config.DockAtBottom);
            ApplySidebarVisibility(_config.ShowSidebar, save: false);
            RefreshHomeNotebooks();
        }

        private bool? ShowJournalConfirm(string title, string message, string yesText, string? noText = null, bool danger = false)
        {
            bool? result = null;
            var win = new Window
            {
                Title = title,
                Width = 420,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false
            };

            var root = new Border
            {
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(20),
                Background = (Brush)Resources["BgCard"],
                BorderBrush = (Brush)Resources["BorderSubtle"],
                BorderThickness = new Thickness(1.2),
                Margin = new Thickness(10)
            };
            root.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Opacity = 0.25, Color = Colors.Black };

            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.Bold, Foreground = (Brush)Resources["FgPrimary"], Margin = new Thickness(0, 0, 0, 8) });
            sp.Children.Add(new TextBlock { Text = message, FontSize = 13.5, TextWrapping = TextWrapping.Wrap, Foreground = (Brush)Resources["FgSecondary"], Margin = new Thickness(0, 0, 0, 18) });

            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            Button MakeBtn(string text, bool primary, Action onClick)
            {
                var b = new Button
                {
                    Content = text, Height = 34, MinWidth = 84, Padding = new Thickness(14, 0, 14, 0),
                    Margin = new Thickness(8, 0, 0, 0), Cursor = Cursors.Hand, FontWeight = FontWeights.SemiBold,
                    Background = primary ? new SolidColorBrush(danger ? Color.FromRgb(220, 38, 38) : Color.FromRgb(37, 99, 235)) : (Brush)Resources["BgSubtle"],
                    Foreground = primary ? Brushes.White : (Brush)Resources["FgPrimary"],
                    BorderThickness = new Thickness(0)
                };
                b.Click += (_, _) => { onClick(); win.Close(); };
                return b;
            }

            if (noText != null)
                btns.Children.Add(MakeBtn(noText, false, () => result = false));
            btns.Children.Add(MakeBtn(IsEn ? "Cancel" : "Hủy", false, () => result = null));
            btns.Children.Add(MakeBtn(yesText, true, () => result = true));

            sp.Children.Add(btns);
            root.Child = sp;
            win.Content = root;
            win.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) win.DragMove(); };
            win.ShowDialog();
            return result;
        }

        private async void BtnChangeWorkspace_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog
            {
                Title = IsEn ? "Choose ChinphaJournal storage folder" : "Chọn thư mục lưu sổ tay ChinphaJournal",
                InitialDirectory = Directory.Exists(NotebookStore.RootFolder) ? NotebookStore.RootFolder : ""
            };
            if (dlg.ShowDialog() != true) return;
            if (string.Equals(Path.GetFullPath(dlg.FolderName), Path.GetFullPath(NotebookStore.RootFolder), StringComparison.OrdinalIgnoreCase)) return;

            if (_isDirty && _currentNotebook != null) SaveCurrentNotebookToDisk();
            var ask = ShowJournalConfirm(
                IsEn ? "Change Storage Folder" : "Đổi thư mục lưu sổ tay",
                IsEn ? "Move all existing notebooks (.cjn) to the new folder?" : "Chuyển toàn bộ sổ tay (.cjn) hiện có sang thư mục mới không?",
                IsEn ? "Move all" : "Chuyển luôn",
                IsEn ? "Keep in place" : "Giữ nguyên");
            if (ask == null) return;

            bool moveFiles = ask.Value;
            var (moved, failed) = await MoveWorkspaceSafelyAsync(dlg.FolderName, moveFiles);
            _config.StorageFolder = dlg.FolderName;
            SaveConfig();
            RefreshHomeNotebooks();
            StatusLabel.Text = moveFiles
                ? $"📁 Đã chuyển {moved} sổ tay sang: {dlg.FolderName}" + (failed > 0 ? $" (lỗi {failed})" : "")
                : $"📁 Đã đổi nơi lưu sổ tay: {dlg.FolderName}";
        }

        private string GetInitialFileFolder()
        {
            if (!string.IsNullOrWhiteSpace(_config.LastFileFolder) && Directory.Exists(_config.LastFileFolder))
                return _config.LastFileFolder;
            return Directory.Exists(NotebookStore.RootFolder) ? NotebookStore.RootFolder : "";
        }

        private void RememberFileFolder(string filePath)
        {
            string? dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
            {
                _config.LastFileFolder = dir;
                SaveConfig();
            }
        }

        private void ApplyWindowIcon()
        {
            try
            {
                var uri = new Uri("pack://application:,,,/ChinphaJournal.ico", UriKind.Absolute);
                Icon = BitmapFrame.Create(uri, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            }
            catch { }
        }

        private JournalPageView? ActivePage => (_currentPageIndex >= 0 && _currentPageIndex < _pageViews.Count) ? _pageViews[_currentPageIndex] : null;
        private bool IsEn => _config.Language == "en";

        // ==================== CẤU HÌNH, GIAO DIỆN & NGÔN NGỮ ====================
        private void LoadConfig()
        {
            try
            {
                string legacyPath = Path.Combine(AppContext.BaseDirectory, "journal_config.json");
                string sourcePath = File.Exists(ConfigPath) ? ConfigPath : (File.Exists(legacyPath) ? legacyPath : "");

                if (!string.IsNullOrEmpty(sourcePath))
                {
                    var loaded = JsonSerializer.Deserialize<JournalConfig>(File.ReadAllText(sourcePath));
                    if (loaded != null && loaded.Pens.Count > 0)
                    {
                        _config = loaded;
                        _config.Stamps ??= new List<SavedStamp>();
                        _config.ActivePenIndex = Math.Clamp(_config.ActivePenIndex, 0, _config.Pens.Count - 1);
                    }
                }

                if (!string.IsNullOrWhiteSpace(_config.StorageFolder) && Directory.Exists(_config.StorageFolder))
                    NotebookStore.SetRootFolder(_config.StorageFolder);
            }
            catch { _config = new JournalConfig(); }

            JournalPageView.CurrentDecodePixelWidth = GetPresetDecodeWidth();
        }

        private void SaveConfig()
        {
            try
            {
                Directory.CreateDirectory(ConfigDir);
                File.WriteAllText(ConfigPath, JsonSerializer.Serialize(_config, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }

        private int GetPresetDecodeWidth() => _config.GraphicsPresetIndex switch
        {
            0 => 1280,
            1 => 1600,
            2 => 2000,
            _ => 0
        };

        private void ApplyGraphicsPresetToOpenPages()
        {
            JournalPageView.CurrentDecodePixelWidth = GetPresetDecodeWidth();
            foreach (var pv in _pageViews)
                pv.UnloadBackground();
            UpdateVisibleBackgroundWindow();
        }

        private void GraphicsQuality_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingUi || !IsLoaded) return;
            _config.GraphicsPresetIndex = Math.Clamp(CmbGraphicsQuality.SelectedIndex, 0, 3);
            SaveConfig();
            ApplyGraphicsPresetToOpenPages();
        }

        private void SyncSettingsControls()
        {
            _updatingUi = true;
            CmbTheme.SelectedIndex = _config.DarkMode ? 1 : 0;
            CmbLanguage.SelectedIndex = IsEn ? 1 : 0;
            CmbDockPos.SelectedIndex = _config.DockAtBottom ? 1 : 0;
            if (CmbGraphicsQuality != null) CmbGraphicsQuality.SelectedIndex = Math.Clamp(_config.GraphicsPresetIndex, 0, 3);
            ChkScratchOut.IsChecked = _config.EnableScratchOut;
            ChkMouseDraw.IsChecked = _config.AllowMouseDraw;

            if (ActivePage != null)
            {
                CmbPaperTemplate.SelectedIndex = (int)ActivePage.Data.Template;
                CmbPaperSize.SelectedIndex = (int)ActivePage.Data.SizePreset;
                CmbPaperTint.SelectedIndex = (int)ActivePage.Data.Tint;
            }
            _updatingUi = false;
        }

        private void ApplyTheme(bool isDark)
        {
            Resources["BgWindow"] = new SolidColorBrush(isDark ? Color.FromRgb(20, 20, 24) : Color.FromRgb(243, 244, 246));
            Resources["BgBar"] = new SolidColorBrush(isDark ? Color.FromRgb(28, 28, 34) : Color.FromRgb(255, 255, 255));
            Resources["BgCard"] = new SolidColorBrush(isDark ? Color.FromRgb(32, 32, 39) : Color.FromRgb(255, 255, 255));
            Resources["BgSubtle"] = new SolidColorBrush(isDark ? Color.FromRgb(50, 50, 60) : Color.FromRgb(229, 231, 235));
            Resources["BgViewport"] = new SolidColorBrush(isDark ? Color.FromRgb(18, 18, 22) : Color.FromRgb(229, 231, 235));
            Resources["FgPrimary"] = new SolidColorBrush(isDark ? Color.FromRgb(244, 244, 245) : Color.FromRgb(17, 24, 39));
            Resources["FgSecondary"] = new SolidColorBrush(isDark ? Color.FromRgb(161, 161, 170) : Color.FromRgb(107, 114, 128));
            Resources["BorderSubtle"] = new SolidColorBrush(isDark ? Color.FromRgb(56, 56, 66) : Color.FromRgb(209, 213, 219));
            RebuildPenSlotsBar();
            if (HomeView.Visibility == Visibility.Visible) RenderNotebookCards(TxtSearchNotebook.Text);
            if (EditorView.Visibility == Visibility.Visible) UpdateSidebarHighlight();
        }

        private void ApplyLanguage(string lang)
        {
            SyncLocalizedTooltips();
            bool en = lang == "en";
            BtnNewNotebook.Content = en ? "＋ New Journal" : "＋ Sổ tay mới";
            LblSearchHint.Text = en ? "Search journals..." : "Tìm kiếm sổ tay...";
            CmbSortRecentItem.Content = en ? "Last modified" : "Mới sửa nhất";
            CmbSortNameItem.Content = en ? "Name A → Z" : "Tên A → Z";

            int curSort = CmbSortNotebooks.SelectedIndex;
            _updatingUi = true;
            CmbSortNotebooks.SelectedIndex = -1;
            CmbSortNotebooks.SelectedIndex = Math.Max(0, curSort);
            _updatingUi = false;

            HomeSubtitleLabel.Text = en ? "Your recent journals" : "Sổ tay gần đây của bạn";
            EmptyHomeText.Text = en ? "No journals yet. Click '+ New Journal' to start writing!" : "Chưa có sổ tay nào. Bấm '+ Sổ tay mới' để bắt đầu viết nhé!";
            BtnBackHome.Content = en ? "← Journals" : "← Sổ tay";
            BtnImportDoc.Content = en ? "📥 PDF/Word" : "📥 PDF/Word";
            BtnEditDocx.Content = en ? "📝 Edit Word" : "📝 Sửa Word";
            LblWordPopupTitle.Text = en ? "📝 Choose Word file to edit" : "📝 Chọn file Word cần sửa";
            BtnCamera.Content = en ? "📷 Camera" : "📷 Camera";
            BtnScanFile.Content = en ? "📄 Scan Img" : "📄 Quét ảnh";
            BtnSnip.Content = en ? "✂️ Snip" : "✂️ Chụp MH";
            BtnPaste.Content = en ? "📋 Paste" : "📋 Dán";
            BtnExportPdf.Content = en ? "📕 PDF" : "📕 PDF";
            BtnPrint.Content = en ? "🖨️ Print" : "🖨️ In";
            BtnExitFocusFloating.Content = en ? "✕ Exit Focus (F11)" : "✕ Thoát tập trung (F11)";

            BtnAddText.ToolTip = en ? "Insert Text Box (T)" : "Thêm hộp gõ chữ (T)";
            BtnAddTape.ToolTip = en ? "Insert Answer Mask Tape (tap to peek)" : "Thêm băng dán che đáp án (chạm để lật mở)";
            BtnStamps.ToolTip = en ? "Saved Signatures & Stamps" : "Chữ ký & Mẫu nét vẽ đã lưu";

            LblEraserModeTitle.Text = en ? "Eraser Mode" : "Chế độ tẩy";
            BtnEraseStroke.Content = en ? "🧹 Erase stroke" : "🧹 Tẩy nguyên nét";
            BtnErasePoint.Content = en ? "✂️ Erase partial" : "✂️ Tẩy từng phần";
            BtnEraseHighlighter.Content = en ? "🖍️ Highlighter only" : "🖍️ Chỉ tẩy bút nhớ";

            LblShapeModeTitle.Text = en ? "Shape Recognition" : "Chế độ nắn hình";
            BtnShapeOff.Content = en ? "✕ Off (Freehand)" : "✕ Tắt nắn hình (viết tự do)";
            BtnShapeCommon.Content = en ? "⬜ Common shapes (Circle, Rect, Triangle...)" : "⬜ Hình phổ thông (Tròn, Vuông, Tam giác...)";
            BtnShapePolygons.Content = en ? "⬡ Polygons (Pentagon, Hexagon)" : "⬡ Đa giác (Ngũ giác, Lục giác)";
            BtnShapeAll.Content = en ? "✨ All shapes (Common + Polygons)" : "✨ Tất cả hình (Phổ thông + Đa giác)";

            LblStampPopupTitle.Text = en ? "✍️ Saved Signatures & Stamps" : "✍️ Chữ ký & Mẫu đã lưu";
            LblStampEmpty.Text = en ? "No stamps yet. Select strokes and click '💾 Save Stamp'!" : "Chưa có mẫu nào. Hãy chọn nét vẽ rồi bấm '💾 Lưu mẫu' trên thanh nổi!";

            SidebarTitleLabel.Text = en ? "Page Previews" : "Xem trước trang";
            BtnAddPage.Content = en ? "＋ Add Page" : "＋ Thêm trang mới";
            LblAddPageCard.Text = en ? "Click here to add a new page" : "Nhấn vào đây để thêm trang mới";

            BtnSelRotateMenu.Content = en ? "⟳ Rotate" : "⟳ Xoay";
            BtnSelCopy.Content = en ? "📋 Copy" : "📋 Sao chép";
            BtnSelSaveStamp.Content = en ? "💾 Save Stamp" : "💾 Lưu mẫu";
            LblRotatePopupTitle.Text = en ? "Free Rotate & Presets" : "Xoay tự do & Góc phổ biến";
            FreeRotateHandle.ToolTip = en ? "Drag to rotate freely (360°)" : "Kéo để xoay tự do 360°";
            BtnSelScan.Content = en ? "✨ Crop/Scan" : "✨ Căn & Lọc";
            BtnSelDup.Content = en ? "📄 Duplicate" : "📄 Nhân bản";
            BtnSelDel.Content = en ? "🗑️ Delete" : "🗑️ Xóa";

            BtnTypeInk.Content = en ? "✒️ Ink" : "✒️ Mực";
            BtnTypePencil.Content = en ? "✏️ Pencil" : "✏️ Chì";
            BtnTypeHigh.Content = en ? "🖍️ Highl." : "🖍️ Nhớ";
            BtnDeletePenSlot.Content = en ? "Remove" : "Xóa ô";
            LblCustomColor.Text = en ? "Custom color:" : "Dải màu tự chọn:";
            LblStrokeSize.Text = en ? "Stroke width:" : "Cỡ nét:";

            LblDialogName.Text = en ? "Journal name:" : "Tên sổ tay:";
            LblDialogColor.Text = en ? "Spine / cover color:" : "Màu gáy / bìa:";
            BtnDialogPickImage.Content = en ? "🖼️ Pick Cover Photo" : "🖼️ Chọn ảnh làm bìa";
            BtnDialogClearImage.Content = en ? "✕ Remove Photo" : "✕ Bỏ ảnh bìa";
            BtnDialogCancel.Content = en ? "Cancel" : "Hủy";
            BtnInputModalCancel.Content = en ? "Cancel" : "Hủy";

            LblSettingsTitle.Text = en ? "⚙️ ChinphaJournal Settings" : "⚙️ Cài đặt ChinphaJournal";
            LblUiSection.Text = en ? "APPEARANCE & LANGUAGE" : "GIAO DIỆN & NGÔN NGỮ";
            LblTheme.Text = en ? "Theme:" : "Chế độ màu:";
            LblLanguage.Text = en ? "Language:" : "Ngôn ngữ:";
            LblDockPos.Text = en ? "Pen toolbar position:" : "Vị trí thanh bút:";
            LblPaperSection.Text = en ? "CURRENT PAGE" : "TRANG GIẤY HIỆN TẠI";
            LblPaperTemplate.Text = en ? "Paper style:" : "Kiểu dòng kẻ:";
            LblPaperSize.Text = en ? "Page size:" : "Kích thước trang:";
            LblPaperTint.Text = en ? "Paper color:" : "Màu giấy:";
            LblWriteSection.Text = en ? "WRITING OPTIONS" : "THAO TÁC VIẾT";
            ChkScratchOut.Content = en ? "Scratch-out gesture to erase" : "Gạch zíc-zắc qua nét cũ để xóa nhanh";
            ChkMouseDraw.Content = en ? "Allow mouse left-click drawing" : "Cho phép dùng chuột trái để vẽ";
            BtnCloseSettings.Content = en ? "Close & Save" : "Đóng & Lưu";

            LblAboutSection.Text = en ? "ABOUT & CONTACT" : "GIỚI THIỆU & LIÊN HỆ";
            LblAboutApp.Text = en ? "ChinphaJournal • Digital Notebook & Ink Canvas" : "ChinphaJournal • Ứng dụng ghi chú & bảng viết tương tác";
            var ver = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
            string verStr = ver != null ? $"v{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}" : "v1.1.6";
            if (LblAboutVersion != null)
                LblAboutVersion.Text = en ? $"Version: {verStr}" : $"Phiên bản: {verStr}";
            LblAboutAuthor.Text = en ? "Author: Chảo Chỉn Phà" : "Tác giả: Chảo Chỉn Phà";
            LblAboutContact.Text = en ? "Contact: 📩 chinpha.ai@gmail.com" : "Liên hệ: 📩 chinpha.ai@gmail.com";

            void SetComboItems(ComboBox cb, params string[] labels)
            {
                int sel = cb.SelectedIndex;
                _updatingUi = true;
                for (int i = 0; i < labels.Length && i < cb.Items.Count; i++)
                    if (cb.Items[i] is ComboBoxItem cbi) cbi.Content = labels[i];
                cb.SelectedIndex = -1;
                cb.SelectedIndex = Math.Max(0, sel);
                _updatingUi = false;
            }

            SetComboItems(CmbTheme, en ? "Light (Journal Style)" : "Sáng (Chuẩn Journal)", en ? "Dark Mode" : "Tối (Dark Mode)");
            SetComboItems(CmbDockPos, en ? "Top" : "Phía trên", en ? "Bottom" : "Phía dưới");
            SetComboItems(CmbGraphicsQuality, en ? "Low (Low RAM)" : "Siêu nhẹ (Tiết kiệm RAM)", en ? "Balanced" : "Cân bằng", en ? "High (Crisp)" : "Cao (Nét)", en ? "Ultra (Original)" : "Siêu cao (Gốc)");
            if (LblGraphicsQuality != null) LblGraphicsQuality.Text = en ? "Graphics preset:" : "Mức đồ họa:";
            SetComboItems(CmbPaperTemplate,
                en ? "Medium Ruled (8mm)" : "Kẻ ngang vừa (8mm)",
                en ? "Narrow Ruled (7mm)" : "Kẻ ngang hẹp (7mm)",
                en ? "Square Grid (5mm)"  : "Ô ly vuông (5mm)",
                en ? "Dot Grid (5mm)"     : "Chấm bi (5mm)",
                en ? "Cornell Notes"      : "Ghi chú Cornell",
                en ? "Blank"              : "Giấy trắng trơn",
                en ? "Wide Ruled (10mm)"  : "Kẻ ngang rộng (10mm)",
                en ? "Large Grid (7mm)"   : "Ô ly vuông to (7mm)");
            SetComboItems(CmbPaperSize,
                en ? "A4 Portrait"        : "A4 Dọc (210×297mm)",
                en ? "A4 Landscape"       : "A4 Ngang (297×210mm)",
                en ? "16:9 Presentation"  : "16:9 Thuyết trình",
                en ? "Long Scroll"        : "Cuộn dài",
                en ? "B5 Notebook"        : "B5 Vở ghi (176×250mm)",
                en ? "A5 Compact"         : "A5 Sổ tay (148×210mm)",
                en ? "A3 Large"           : "A3 Khổ lớn (297×420mm)");
            SetComboItems(CmbPaperTint,
                en ? "Pure White" : "Trắng tinh", en ? "Warm Cream" : "Vàng kem dịu mắt", en ? "Dark Board" : "Bảng đen (Dark)");

            FloatingRuler.SetLanguage(en);
            UpdateSnipButtonToolTip();
            foreach (var pv in _pageViews) pv.SetLanguage(en);
            UpdateEditDocxButtonVisibility();
            if (HomeView.Visibility == Visibility.Visible) RenderNotebookCards(TxtSearchNotebook.Text);
        }

        private void ApplyDockPosition(bool atBottom)
        {
            PenDockBorder.VerticalAlignment = atBottom ? VerticalAlignment.Bottom : VerticalAlignment.Top;
            PagesOuterStack.Margin = atBottom ? new Thickness(28, 14, 28, 84) : new Thickness(28, 66, 28, 36);
        }

        private void ApplySidebarVisibility(bool show, bool save = true)
        {
            if (save) _config.ShowSidebar = show;
            PageSidebarBorder.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            BtnShowSidebarFloating.Visibility = (!show && !_isFocusMode) ? Visibility.Visible : Visibility.Collapsed;
            BtnToggleSidebar.Background = show ? new SolidColorBrush(Color.FromArgb(36, 37, 99, 235)) : Brushes.Transparent;

            if (show && EditorView.Visibility == Visibility.Visible)
                _ = Dispatcher.BeginInvoke(() => { RefreshAllThumbnails(); ScrollSidebarToPage(_currentPageIndex); }, DispatcherPriority.Loaded);

            if (save) SaveConfig();
        }

        private void BtnFocusMode_Click(object sender, RoutedEventArgs e) => SetFocusMode(!_isFocusMode);

        private void SetFocusMode(bool enable)
        {
            if (_isFocusMode == enable) return;
            _isFocusMode = enable;
            if (enable)
            {
                _sidebarBeforeFocus = PageSidebarBorder.Visibility == Visibility.Visible;
                MainTopBar.Visibility = Visibility.Collapsed;
                StatusBarBorder.Visibility = Visibility.Collapsed;
                PageSidebarBorder.Visibility = Visibility.Collapsed;
                BtnShowSidebarFloating.Visibility = Visibility.Collapsed;
                BtnExitFocusFloating.Visibility = Visibility.Visible;
            }
            else
            {
                MainTopBar.Visibility = Visibility.Visible;
                StatusBarBorder.Visibility = Visibility.Visible;
                BtnExitFocusFloating.Visibility = Visibility.Collapsed;
                ApplySidebarVisibility(_sidebarBeforeFocus, save: false);
            }
        }

        private void ApplyMouseDrawAll() { foreach (var pv in _pageViews) pv.Canvas.AllowMouseDraw = _config.AllowMouseDraw; }
        private void BtnOpenSettings_Click(object sender, RoutedEventArgs e) { SyncSettingsControls(); SettingsOverlay.Visibility = Visibility.Visible; }
        private void BtnCloseSettings_Click(object sender, RoutedEventArgs e) { SettingsOverlay.Visibility = Visibility.Collapsed; SaveConfig(); }

        private void SettingsUi_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingUi || !IsLoaded) return;
            _config.DarkMode = CmbTheme.SelectedIndex == 1;
            _config.Language = CmbLanguage.SelectedIndex == 1 ? "en" : "vi";
            _config.DockAtBottom = CmbDockPos.SelectedIndex == 1;
            ApplyTheme(_config.DarkMode);
            ApplyLanguage(_config.Language);
            ApplyDockPosition(_config.DockAtBottom);
            SaveConfig();
        }

        private void PaperOption_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingUi || !IsLoaded || ActivePage == null) return;
            var pv = ActivePage;
            pv.Data.Template = (PaperTemplate)Math.Max(0, CmbPaperTemplate.SelectedIndex);
            pv.Data.SizePreset = (PaperSizePreset)Math.Max(0, CmbPaperSize.SelectedIndex);
            pv.Data.Tint = (PaperTint)Math.Max(0, CmbPaperTint.SelectedIndex);
            pv.ApplyAppearance();
            SyncAddPageCardWidth();
            _isDirty = true;
            ScheduleThumbnailRefresh(pv);
        }

        // ==================== GIAO DIỆN ĐẦU (QUẢN LÝ SỔ TAY) ====================
        private void RefreshHomeNotebooks() { _notebooks = NotebookStore.LoadAllNotebooks(); RenderNotebookCards(TxtSearchNotebook.Text); }
        private void TxtSearchNotebook_TextChanged(object sender, TextChangedEventArgs e) { LblSearchHint.Visibility = string.IsNullOrWhiteSpace(TxtSearchNotebook.Text) ? Visibility.Visible : Visibility.Collapsed; RenderNotebookCards(TxtSearchNotebook.Text); }
        private void CmbSortNotebooks_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (IsLoaded && !_updatingUi) RenderNotebookCards(TxtSearchNotebook.Text); }
        private void BtnOpenStorageFolder_Click(object sender, RoutedEventArgs e) { try { Process.Start(new ProcessStartInfo("explorer.exe", NotebookStore.RootFolder) { UseShellExecute = true }); } catch { } }

        private void RenderNotebookCards(string? filter)
        {
            NotebooksPanel.Children.Clear();
            IEnumerable<NotebookData> query = string.IsNullOrWhiteSpace(filter) ? _notebooks : _notebooks.Where(n => n.Title.Contains(filter, StringComparison.OrdinalIgnoreCase));
            query = CmbSortNotebooks?.SelectedIndex == 1
                ? query.OrderByDescending(n => n.IsPinned).ThenBy(n => n.Title, StringComparer.CurrentCultureIgnoreCase)
                : query.OrderByDescending(n => n.IsPinned).ThenByDescending(n => n.UpdatedAt);

            var items = query.ToList();
            EmptyHomeText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            foreach (var nb in items)
            {
                var coverImg = Base64ToBitmapImage(nb.CoverImageBase64);
                bool hasCoverImg = coverImg != null;

                var card = new Border
                {
                    Width = 232, Height = 256, Margin = new Thickness(0, 0, 18, 18), CornerRadius = new CornerRadius(12),
                    Background = (Brush)Resources["BgCard"],
                    BorderBrush = nb.IsPinned ? new SolidColorBrush(Color.FromRgb(37, 99, 235)) : (Brush)Resources["BorderSubtle"],
                    BorderThickness = new Thickness(nb.IsPinned ? 1.5 : 1), Cursor = Cursors.Hand
                };
                card.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 12, ShadowDepth = 2, Opacity = 0.1, Color = Colors.Black };

                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var spine = new Border { Background = new SolidColorBrush(ParseHexColor(nb.CoverColor)), CornerRadius = new CornerRadius(11, 0, 0, 11) };
                Grid.SetColumn(spine, 0); grid.Children.Add(spine);

                var coverHost = new Border { CornerRadius = new CornerRadius(0, 11, 11, 0) };
                if (hasCoverImg) coverHost.Background = new ImageBrush(coverImg) { Stretch = Stretch.UniformToFill };
                Grid.SetColumn(coverHost, 1);

                var overlayBorder = new Border { CornerRadius = new CornerRadius(0, 11, 11, 0), Padding = new Thickness(12, 12, 10, 10) };
                if (hasCoverImg)
                {
                    overlayBorder.Background = new LinearGradientBrush(
                        new GradientStopCollection
                        {
                            new GradientStop(Color.FromArgb(195, 10, 12, 18), 0.0),
                            new GradientStop(Color.FromArgb(65, 10, 12, 18), 0.48),
                            new GradientStop(Color.FromArgb(205, 10, 12, 18), 1.0)
                        }, new Point(0.5, 0), new Point(0.5, 1));
                }

                var body = new Grid();
                body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                var titleBlock = new TextBlock
                {
                    Text = (nb.IsPinned ? "📌 " : "") + nb.Title, FontSize = 15.5, FontWeight = FontWeights.Bold,
                    Foreground = hasCoverImg ? Brushes.White : (Brush)Resources["FgPrimary"],
                    TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis
                };
                Grid.SetRow(titleBlock, 0); body.Children.Add(titleBlock);

                string unit = IsEn ? (nb.Pages.Count == 1 ? "page" : "pages") : "trang";
                var infoBlock = new TextBlock
                {
                    Text = $"{nb.Pages.Count} {unit} • {nb.UpdatedAt:dd/MM HH:mm}", FontSize = 11,
                    Foreground = hasCoverImg ? new SolidColorBrush(Color.FromRgb(229, 231, 235)) : (Brush)Resources["FgSecondary"],
                    Margin = new Thickness(0, 6, 0, 8)
                };
                Grid.SetRow(infoBlock, 1); body.Children.Add(infoBlock);

                var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
                Button MakeCardBtn(string icon, string tip, Action act)
                {
                    var b = new Button { Content = icon, Style = (Style)Resources["IconBtn"], Foreground = hasCoverImg ? Brushes.White : (Brush)Resources["FgPrimary"], Width = 30, Height = 28, Padding = new Thickness(0), FontSize = 12, ToolTip = tip };
                    b.Click += (_, e) => { e.Handled = true; act(); };
                    return b;
                }

                actions.Children.Add(MakeCardBtn(nb.IsPinned ? "📍" : "📌", IsEn ? (nb.IsPinned ? "Unpin" : "Pin to top") : (nb.IsPinned ? "Bỏ ghim" : "Ghim lên đầu"), () =>
                {
                    nb.IsPinned = !nb.IsPinned;
                    NotebookStore.UpdateMetadata(nb);
                    RefreshHomeNotebooks();
                }));
                actions.Children.Add(MakeCardBtn("🎨", IsEn ? "Customize title & cover" : "Đổi tên, chọn màu & ảnh bìa", () => OpenNotebookDialog(nb)));
                actions.Children.Add(MakeCardBtn("📄", IsEn ? "Duplicate journal" : "Nhân bản sổ tay", () =>
                {
                    NotebookStore.Duplicate(NotebookStore.LoadFullNotebook(nb.Id) ?? nb, IsEn);
                    RefreshHomeNotebooks();
                }));
                actions.Children.Add(MakeCardBtn("🗑️", IsEn ? "Delete journal" : "Xóa sổ tay", () =>
                {
                    if (ShowJournalConfirm(IsEn ? "Delete Journal" : "Xóa sổ tay", IsEn ? $"Delete journal '{nb.Title}'?" : $"Xóa vĩnh viễn sổ tay '{nb.Title}'?", IsEn ? "Delete" : "Xóa", danger: true) == true)
                    {
                        NotebookStore.Delete(nb.Id);
                        RefreshHomeNotebooks();
                    }
                }));

                var actionsWrap = new Border
                {
                    Child = actions, HorizontalAlignment = HorizontalAlignment.Right, CornerRadius = new CornerRadius(8),
                    Padding = hasCoverImg ? new Thickness(4, 2, 4, 2) : new Thickness(0),
                    Background = hasCoverImg ? new SolidColorBrush(Color.FromArgb(140, 15, 23, 42)) : Brushes.Transparent
                };
                Grid.SetRow(actionsWrap, 2); body.Children.Add(actionsWrap);

                overlayBorder.Child = body; coverHost.Child = overlayBorder; grid.Children.Add(coverHost);
                card.Child = grid; card.MouseLeftButtonUp += (_, _) => OpenNotebook(nb);
                NotebooksPanel.Children.Add(card);
            }
        }

        private void BtnNewNotebook_Click(object sender, RoutedEventArgs e) => OpenNotebookDialog(null);

        private void OpenNotebookDialog(NotebookData? existing)
        {
            _editingNotebook = existing;
            _dialogDefaultName = IsEn ? $"Journal {_notebooks.Count + 1}" : $"Sổ tay {_notebooks.Count + 1}";

            _updatingUi = true;
            if (existing == null)
            {
                DialogHeaderTitle.Text = IsEn ? "✨ New Journal" : "✨ Tạo sổ tay mới";
                BtnDialogConfirm.Content = IsEn ? "Create & Open" : "Tạo & Mở sổ";
                TxtDialogName.Text = "";
                LblDialogNameHint.Text = IsEn ? $"Leave blank for \"{_dialogDefaultName}\"" : $"Để trống sẽ tự đặt tên mặc định \"{_dialogDefaultName}\"";
                _dialogCoverColor = NotebookStore.CoverPalette[_notebooks.Count % NotebookStore.CoverPalette.Length];
                _dialogCoverImageBase64 = null;
            }
            else
            {
                DialogHeaderTitle.Text = IsEn ? "🎨 Customize Journal" : "🎨 Tùy chỉnh tên & bìa sổ tay";
                BtnDialogConfirm.Content = IsEn ? "Save Changes" : "Lưu thay đổi";
                TxtDialogName.Text = existing.Title;
                LblDialogNameHint.Text = IsEn ? "Edit title, cover color, or cover photo" : "Đổi tên, chọn màu gáy hoặc chèn ảnh bìa";
                _dialogCoverColor = existing.CoverColor;
                _dialogCoverImageBase64 = existing.CoverImageBase64;
            }

            RgbToHsl(ParseHexColor(_dialogCoverColor), out double h, out _, out double l);
            DialogHueSlider.Value = h;
            DialogLightSlider.Value = Math.Clamp(l, DialogLightSlider.Minimum, DialogLightSlider.Maximum);
            _updatingUi = false;

            UpdateDialogPreview();
            NotebookDialogOverlay.Visibility = Visibility.Visible;
            TxtDialogName.Focus(); TxtDialogName.SelectAll();
        }

        private void UpdateDialogPreview()
        {
            DialogPreviewSpine.Background = new SolidColorBrush(ParseHexColor(_dialogCoverColor));
            string typed = TxtDialogName.Text.Trim();
            DialogPreviewTitle.Text = string.IsNullOrEmpty(typed) ? (_editingNotebook?.Title ?? _dialogDefaultName) : typed;

            var img = Base64ToBitmapImage(_dialogCoverImageBase64);
            if (img != null)
            {
                DialogPreviewImageBg.Background = new ImageBrush(img) { Stretch = Stretch.UniformToFill };
                DialogPreviewOverlay.Background = new SolidColorBrush(Color.FromArgb(140, 10, 12, 18));
                DialogPreviewTitle.Foreground = Brushes.White;
                BtnDialogClearImage.Visibility = Visibility.Visible;
            }
            else
            {
                DialogPreviewImageBg.Background = (Brush)Resources["BgWindow"];
                DialogPreviewOverlay.Background = Brushes.Transparent;
                DialogPreviewTitle.Foreground = (Brush)Resources["FgPrimary"];
                BtnDialogClearImage.Visibility = Visibility.Collapsed;
            }
        }

        private void TxtDialogName_TextChanged(object sender, TextChangedEventArgs e) { if (IsLoaded && NotebookDialogOverlay.Visibility == Visibility.Visible) UpdateDialogPreview(); }
        private void TxtDialogName_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) CommitNotebookDialog(); else if (e.Key == Key.Escape) NotebookDialogOverlay.Visibility = Visibility.Collapsed; }

        private void BtnDialogPresetColor_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.Tag is not string hex) return;
            _dialogCoverColor = hex;
            _updatingUi = true;
            RgbToHsl(ParseHexColor(hex), out double h, out _, out double l);
            DialogHueSlider.Value = h; DialogLightSlider.Value = Math.Clamp(l, DialogLightSlider.Minimum, DialogLightSlider.Maximum);
            _updatingUi = false;
            UpdateDialogPreview();
        }

        private void DialogColorSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_updatingUi || !IsLoaded) return;
            var c = HslToRgb(DialogHueSlider.Value, 0.82, DialogLightSlider.Value);
            _dialogCoverColor = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            UpdateDialogPreview();
        }

        private void BtnDialogPickImage_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = IsEn ? "Choose Cover Image" : "Chọn ảnh làm bìa sổ tay",
                InitialDirectory = GetInitialFileFolder(),
                Filter = "Images (*.jpg;*.jpeg;*.png;*.bmp;*.webp)|*.jpg;*.jpeg;*.png;*.bmp;*.webp"
            };
            if (dlg.ShowDialog() != true) return;
            RememberFileFolder(dlg.FileName);
            try { _dialogCoverImageBase64 = CompressCoverImageToBase64(dlg.FileName); UpdateDialogPreview(); }
            catch (Exception ex) { MessageBox.Show((IsEn ? "Cannot load image: " : "Không đọc được ảnh bìa: ") + ex.Message); }
        }

        private void BtnDialogClearImage_Click(object sender, RoutedEventArgs e) { _dialogCoverImageBase64 = null; UpdateDialogPreview(); }
        private void BtnDialogCancel_Click(object sender, RoutedEventArgs e) { NotebookDialogOverlay.Visibility = Visibility.Collapsed; _editingNotebook = null; }
        private void BtnDialogConfirm_Click(object sender, RoutedEventArgs e) => CommitNotebookDialog();

        private void CommitNotebookDialog()
        {
            string title = TxtDialogName.Text.Trim();
            NotebookDialogOverlay.Visibility = Visibility.Collapsed;
            if (_editingNotebook == null)
            {
                var nb = NotebookStore.CreateNew(string.IsNullOrEmpty(title) ? _dialogDefaultName : title, _notebooks.Count, _dialogCoverColor, _dialogCoverImageBase64);
                OpenNotebook(nb);
            }
            else
            {
                if (!string.IsNullOrEmpty(title)) _editingNotebook.Title = title;
                _editingNotebook.CoverColor = _dialogCoverColor;
                _editingNotebook.CoverImageBase64 = _dialogCoverImageBase64;
                NotebookStore.UpdateMetadata(_editingNotebook);
                _editingNotebook = null;
                RefreshHomeNotebooks();
            }
        }

        // ==================== MỞ SỔ TAY & CUỘN DỌC LIÊN TỤC ====================
        private void OpenNotebook(NotebookData nb)
        {
            SetFocusMode(false);
            DisposeAllDocxWatchers();
            _pendingDocxPaths.Clear();

            _currentNotebook = NotebookStore.LoadFullNotebook(nb.Id) ?? nb;
            nb = _currentNotebook;
            _currentPageIndex = 0;
            _selectedPage = null;
            _undoStack.Clear(); _redoStack.Clear(); _dirtyThumbPages.Clear();

            TxtNotebookTitle.Text = nb.Title;
            HomeView.Visibility = Visibility.Collapsed;
            EditorView.Visibility = Visibility.Visible;

            RebuildAllPageViews();
            RebuildPenSlotsBar();
            ActivatePenSlot(_config.ActivePenIndex);
            ApplySidebarVisibility(_config.ShowSidebar, save: false);
            UpdateEditDocxButtonVisibility();
            PaperScroll.ScrollToTop();
            StatusLabel.Text = IsEn ? $"Opened '{nb.Title}' ({nb.Pages.Count} pages)" : $"Đã mở '{nb.Title}' ({nb.Pages.Count} trang)";
        }

        private void RebuildAllPageViews()
        {
            foreach (var pv in _pageViews) pv.UnloadBackground();
            PagesHostPanel.Children.Clear(); _pageViews.Clear();
            if (_currentNotebook == null) return;
            foreach (var pageData in _currentNotebook.Pages)
            {
                var pv = CreateAndWirePageView(pageData);
                _pageViews.Add(pv); PagesHostPanel.Children.Add(pv);
            }
            SyncAddPageCardWidth();
            UpdateVisibleBackgroundWindow();
            RebuildThumbnailSidebar();
            UpdateEditDocxButtonVisibility();
            if (_config.ShowSidebar) _ = Dispatcher.BeginInvoke(RefreshAllThumbnails, DispatcherPriority.Loaded);
        }

        private JournalPageView CreateAndWirePageView(PageData data)
        {
            var pv = new JournalPageView(data, IsEn);
            pv.Canvas.AllowMouseDraw = _config.AllowMouseDraw;
            ApplyCurrentToolToPage(pv);

            pv.PageActivated += page =>
            {
                int idx = _pageViews.IndexOf(page);
                if (idx >= 0 && idx != _currentPageIndex)
                {
                    _currentPageIndex = idx;
                    UpdateSidebarHighlight();
                    ScrollSidebarToPage(idx);
                    SyncSettingsControls();
                    UpdateEditDocxButtonVisibility();
                }
            };
            pv.ContentChanged += page => { _isDirty = true; UpdateSidebarLabelForPage(page); ScheduleThumbnailRefresh(page); };
            pv.BarrelSelectStarted += (page, pt) =>
            {
                if (_activeMode != ActiveMode.Select) _modeBeforeBarrel = _activeMode;
                _downPoint = pt; _barrelLassoActive = true; ClearOtherSelections(page); EnterSelectMode(fromBarrel: true);
            };

            pv.Canvas.Strokes.StrokesChanged += (_, e) => OnPageStrokesChanged(pv, e);
            pv.Canvas.StrokeCollected += (_, e) => OnPageStrokeCollected(pv, e);
            pv.Canvas.PreviewStylusDown += (_, e) => OnPagePreviewStylusDown(pv, e);
            pv.Canvas.PreviewStylusUp += (_, e) => OnPagePreviewStylusUp(pv, e);
            pv.Canvas.PreviewMouseLeftButtonDown += (_, e) => OnPagePreviewMouseDown(pv, e);
            pv.Canvas.PreviewMouseLeftButtonUp += (_, e) => OnPagePreviewMouseUp(pv, e);
            pv.Canvas.PreviewStylusMove += (_, e) => OnHoldSnapMove(pv, e.GetPosition(pv.Canvas), e.GetStylusPoints(pv.Canvas));
            pv.Canvas.PreviewMouseMove += (_, e) =>
            {
                if (e.LeftButton == MouseButtonState.Pressed && e.StylusDevice == null && _config.AllowMouseDraw)
                    OnHoldSnapMove(pv, e.GetPosition(pv.Canvas), null);
            };
            pv.Canvas.SelectionChanged += (_, _) => OnPageSelectionChanged(pv);
            pv.Canvas.SelectionMoved += (_, _) => { _isDirty = true; ScheduleThumbnailRefresh(pv); UpdateFloatingSelectionBar(); };
            pv.Canvas.SelectionResized += (_, _) => { _isDirty = true; ScheduleThumbnailRefresh(pv); UpdateFloatingSelectionBar(); };
            AttachPointerActionsToPage(pv);
            return pv;
        }

        private void SyncAddPageCardWidth() { if (_pageViews.Count > 0) AddPageFrameCard.Width = _pageViews[^1].Data.GetDimensions().w; }

        private void BeginHoldSnapTracking(JournalPageView pv, Point pt, StylusPointCollection? initialPts)
        {
            ClearHoldSnapPreview();
            if (_activeMode != ActiveMode.PenSlot) return;
            if (_config.Pens[_config.ActivePenIndex].Kind == PenKind.Highlighter) return;
            if (pv.Canvas.EditingMode != InkCanvasEditingMode.Ink) return;

            _holdSnapPage = pv;
            _holdSnapPoints = new StylusPointCollection();
            if (initialPts != null && initialPts.Count > 0)
            {
                foreach (var sp in initialPts)
                    _holdSnapPoints.Add(new StylusPoint(sp.X, sp.Y, sp.PressureFactor));
            }
            else
            {
                _holdSnapPoints.Add(new StylusPoint(pt.X, pt.Y));
            }

            _holdSnapAnchor = pt;
            _holdSnapTimer.Stop();
            _holdSnapTimer.Start();
        }

        private void OnHoldSnapMove(JournalPageView pv, Point pt, StylusPointCollection? livePts)
        {
            if (_holdSnapPage != pv || _holdSnapPoints == null) return;
            if (_activeMode != ActiveMode.PenSlot || pv.Canvas.EditingMode != InkCanvasEditingMode.Ink) return;

            if (livePts != null && livePts.Count > 0)
            {
                foreach (var sp in livePts)
                    _holdSnapPoints.Add(new StylusPoint(sp.X, sp.Y, sp.PressureFactor));
            }
            else
            {
                _holdSnapPoints.Add(new StylusPoint(pt.X, pt.Y));
            }

            if ((pt - _holdSnapAnchor).Length > 8.0)
            {
                ClearHoldSnapPreview();
                _holdSnapAnchor = pt;
                _holdSnapTimer.Stop();
                _holdSnapTimer.Start();
            }
        }

        private void OnHoldSnapTick()
        {
            _holdSnapTimer.Stop();
            if (_holdSnapPage == null || _holdSnapPoints == null || _holdSnapPoints.Count < 8) return;
            if (_holdSnapPreviewStroke != null) return;

            var mode = _config.ShapeMode != ShapeSnapMode.Off ? _config.ShapeMode : ShapeSnapMode.AllShapes;
            var probe = new Stroke(_holdSnapPoints.Clone(), _holdSnapPage.Canvas.DefaultDrawingAttributes.Clone());
            var snapped = ShapeRecognitionService.TryRecognize(probe, mode);
            if (snapped == null) return;

            _holdSnapPreviewStroke = snapped;
            _suppressUndo = true;
            _holdSnapPage.Canvas.Strokes.Add(snapped);
            _suppressUndo = false;
            StatusLabel.Text = IsEn ? "📐 Shape snapped — lift pen to keep." : "📐 Đã nắn hình — nhấc bút để chốt.";
        }

        private void ClearHoldSnapPreview()
        {
            if (_holdSnapPreviewStroke != null && _holdSnapPage != null)
            {
                _suppressUndo = true;
                _holdSnapPage.Canvas.Strokes.Remove(_holdSnapPreviewStroke);
                _suppressUndo = false;
            }
            _holdSnapPreviewStroke = null;
        }

        private async Task CheckGitHubUpdateAsync()
        {
            try
            {
                if (!System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable())
                    return;

                var info = await GitHubUpdateService.CheckLatestReleaseAsync("chaopha", "ChinphaJournal");
                if (info == null || !info.HasUpdate || string.IsNullOrWhiteSpace(info.AssetDownloadUrl))
                    return;

                var res = MessageBox.Show(
                    IsEn
                        ? $"New version {info.LatestVersion} is available. Download & install now?"
                        : $"Có bản cập nhật {info.LatestVersion}. Tải và cài đặt ngay không?",
                    "ChinphaJournal Update",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information);

                if (res != MessageBoxResult.Yes) return;

                StatusLabel.Text = IsEn ? $"⬇️ Downloading {info.LatestVersion}..." : $"⬇️ Đang tải bản {info.LatestVersion}...";
                var file = await GitHubUpdateService.DownloadUpdateAsync(info);
                if (!string.IsNullOrWhiteSpace(file))
                {
                    GitHubUpdateService.LaunchInstaller(file);
                    Application.Current.Shutdown();
                }
            }
            catch { }
        }

        private void BtnBackHome_Click(object sender, RoutedEventArgs e)
        {
            SetFocusMode(false);
            DisposeAllDocxWatchers();
            _pendingDocxPaths.Clear();
            if (_isDirty && _currentNotebook != null) SaveCurrentNotebookToDisk();

            _scrollBgTimer.Stop();
            _thumbTimer.Stop();
            _holdSnapTimer.Stop();

            _currentNotebook = null;
            _selectedPage = null;
            _holdSnapPage = null;
            _holdSnapPoints = null;
            _holdSnapPreviewStroke = null;

            _undoStack.Clear();
            _redoStack.Clear();
            _dirtyThumbPages.Clear();
            _copiedElementTemplate = null;
            _copiedStrokesTemplate = null;

            foreach (var t in _thumbItems) t.ThumbImage.Source = null;
            foreach (var pv in _pageViews) pv.UnloadBackground();

            PagesHostPanel.Children.Clear();
            _pageViews.Clear();
            PagesListPanel.Children.Clear();
            _thumbItems.Clear();

            FloatingSelectionBar.Visibility = Visibility.Collapsed;
            FreeRotateHandle.Visibility = Visibility.Collapsed;
            EditorView.Visibility = Visibility.Collapsed;
            HomeView.Visibility = Visibility.Visible;
            RefreshHomeNotebooks();

            GC.Collect(2, GCCollectionMode.Optimized, false);
        }

        private void TxtNotebookTitle_LostFocus(object sender, RoutedEventArgs e) => CommitTitleChange();
        private void TxtNotebookTitle_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { CommitTitleChange(); Keyboard.ClearFocus(); } }

        private void CommitTitleChange()
        {
            if (_currentNotebook == null) return;
            string t = TxtNotebookTitle.Text.Trim();
            if (!string.IsNullOrEmpty(t) && t != _currentNotebook.Title) { _currentNotebook.Title = t; SaveCurrentNotebookToDisk(); }
        }

        private void SaveCurrentNotebookToDisk()
        {
            if (_currentNotebook == null) return;
            foreach (var pv in _pageViews) pv.SaveContentToData();
            NotebookStore.Save(_currentNotebook);
            _isDirty = false;
        }

        // ==================== SỬA FILE WORD TRỰC TIẾP & TỰ CẬP NHẬT TRANG ====================
        private List<string> GetImportedWordFilesInNotebook()
        {
            return _pageViews
                .Select(pv => pv.Data.SourceDocPath)
                .Where(p => !string.IsNullOrWhiteSpace(p)
                            && File.Exists(p)
                            && (p.EndsWith(".docx", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".doc", StringComparison.OrdinalIgnoreCase)))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Cast<string>()
                .ToList();
        }

        private void UpdateEditDocxButtonVisibility()
        {
            if (BtnEditDocx == null) return;
            var allWordFiles = GetImportedWordFilesInNotebook();
            if (allWordFiles.Count == 0)
            {
                BtnEditDocx.Visibility = Visibility.Collapsed;
                return;
            }

            BtnEditDocx.Visibility = Visibility.Visible;
            var activePath = ActivePage?.Data.SourceDocPath;
            if (!string.IsNullOrWhiteSpace(activePath)
                && File.Exists(activePath)
                && (activePath.EndsWith(".docx", StringComparison.OrdinalIgnoreCase) || activePath.EndsWith(".doc", StringComparison.OrdinalIgnoreCase)))
            {
                string name = Path.GetFileName(activePath);
                BtnEditDocx.ToolTip = IsEn
                    ? $"Edit '{name}' in Office (right-click to choose another Word file)"
                    : $"Mở sửa '{name}' bằng Office (chuột phải để chọn file Word khác)";
            }
            else
            {
                BtnEditDocx.ToolTip = IsEn
                    ? $"Choose from {allWordFiles.Count} imported Word file(s) to edit"
                    : $"Chọn 1 trong {allWordFiles.Count} file Word đã nhập để sửa";
            }
        }

        private void BtnEditDocx_Click(object sender, RoutedEventArgs e)
        {
            var activePath = ActivePage?.Data.SourceDocPath;
            if (!string.IsNullOrWhiteSpace(activePath)
                && File.Exists(activePath)
                && (activePath.EndsWith(".docx", StringComparison.OrdinalIgnoreCase) || activePath.EndsWith(".doc", StringComparison.OrdinalIgnoreCase)))
            {
                OpenWordFileForEditing(activePath);
                return;
            }

            var allFiles = GetImportedWordFilesInNotebook();
            if (allFiles.Count == 0)
            {
                MessageBox.Show(IsEn ? "No linked Word file found in this journal." : "Không tìm thấy file Word gốc nào trong sổ tay này.");
                return;
            }

            if (allFiles.Count == 1)
                OpenWordFileForEditing(allFiles[0]);
            else
                OpenWordFilesPopup(allFiles);
        }

        private void BtnEditDocx_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            var allFiles = GetImportedWordFilesInNotebook();
            if (allFiles.Count == 0) return;
            OpenWordFilesPopup(allFiles);
            e.Handled = true;
        }

        private void OpenWordFilesPopup(List<string> files)
        {
            WordFilesListPanel.Children.Clear();
            string? activePath = ActivePage?.Data.SourceDocPath;

            foreach (var path in files)
            {
                bool isCurrent = string.Equals(path, activePath, StringComparison.OrdinalIgnoreCase);
                string fileName = Path.GetFileName(path);
                int pageCount = _pageViews.Count(pv => string.Equals(pv.Data.SourceDocPath, path, StringComparison.OrdinalIgnoreCase));

                var btn = new Button
                {
                    Content = (isCurrent ? "● " : "📝 ") + $"{fileName} ({pageCount} {(IsEn ? "p" : "tr")})",
                    Height = 34,
                    Margin = new Thickness(0, 0, 0, 4),
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Padding = new Thickness(10, 0, 10, 0),
                    Style = (Style)Resources["IconBtn"],
                    Background = isCurrent ? new SolidColorBrush(Color.FromArgb(40, 37, 99, 235)) : (Brush)Resources["BgSubtle"],
                    ToolTip = path
                };
                btn.Click += (_, _) =>
                {
                    WordFilesPopup.IsOpen = false;
                    OpenWordFileForEditing(path);
                };
                WordFilesListPanel.Children.Add(btn);
            }

            WordFilesPopup.PlacementTarget = BtnEditDocx;
            WordFilesPopup.IsOpen = true;
        }

        private void OpenWordFileForEditing(string path)
        {
            if (!File.Exists(path))
            {
                MessageBox.Show(IsEn ? "Source Word file not found." : "Không tìm thấy file Word gốc.");
                return;
            }

            try
            {
                EnsureDocxWatcher(path);
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                StatusLabel.Text = IsEn
                    ? $"📝 Opened '{Path.GetFileName(path)}'. Save in Word (Ctrl+S) to auto-update pages."
                    : $"📝 Đã mở '{Path.GetFileName(path)}'. Bấm Ctrl+S trong Word để tự cập nhật nền trang.";
            }
            catch (Exception ex)
            {
                MessageBox.Show((IsEn ? "Cannot open Word file: " : "Không mở được file Word: ") + ex.Message);
            }
        }

        private void EnsureDocxWatcher(string filePath)
        {
            string? dir = Path.GetDirectoryName(filePath);
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
            if (_docxWatchers.ContainsKey(dir)) return;

            try
            {
                var watcher = new FileSystemWatcher(dir)
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                    IncludeSubdirectories = false,
                    EnableRaisingEvents = true
                };

                FileSystemEventHandler onChanged = (_, args) =>
                {
                    string ext = Path.GetExtension(args.FullPath).ToLowerInvariant();
                    if (ext is not (".docx" or ".doc")) return;
                    if (Path.GetFileName(args.FullPath).StartsWith("~$")) return;

                    Dispatcher.InvokeAsync(() =>
                    {
                        _pendingDocxPaths.Add(args.FullPath);
                        _docxReloadTimer.Stop();
                        _docxReloadTimer.Start();
                    });
                };

                watcher.Changed += onChanged;
                watcher.Created += onChanged;
                watcher.Renamed += (_, args) => onChanged(this, args);
                _docxWatchers[dir] = watcher;
            }
            catch { }
        }

        private async Task ReloadPendingDocxAsync()
        {
            if (_isReloadingDocx || _currentNotebook == null || _pendingDocxPaths.Count == 0) return;
            _isReloadingDocx = true;

            try
            {
                var paths = _pendingDocxPaths.ToList();
                _pendingDocxPaths.Clear();

                foreach (var path in paths)
                {
                    if (!File.Exists(path)) continue;

                    var matchedPages = _pageViews
                        .Where(pv => string.Equals(pv.Data.SourceDocPath, path, StringComparison.OrdinalIgnoreCase))
                        .OrderBy(pv => pv.Data.SourceDocPageIndex)
                        .ToList();
                    if (matchedPages.Count == 0) continue;

                    long ticks = File.GetLastWriteTimeUtc(path).Ticks;
                    if (matchedPages.All(pv => pv.Data.SourceDocLastWriteUtcTicks == ticks)) continue;

                    List<ImportedPdfPage>? pages = null;
                    for (int attempt = 0; attempt < 5; attempt++)
                    {
                        pages = await DocumentImportService.ImportWordAsPdfPagesAsync(path, maxPages: 0);
                        if (pages != null && pages.Count > 0) break;
                        await Task.Delay(500);
                    }
                    if (pages == null || pages.Count == 0) continue;

                    int maxExistingIdx = -1;
                    foreach (var pv in matchedPages)
                    {
                        int idx = pv.Data.SourceDocPageIndex;
                        if (idx > maxExistingIdx) maxExistingIdx = idx;

                        if (idx >= 0 && idx < pages.Count)
                        {
                            pv.Data.BackgroundImageBase64 = pages[idx].ImageBase64;
                            pv.Data.SizePreset = pages[idx].IsLandscape ? PaperSizePreset.A4Landscape : PaperSizePreset.A4Portrait;
                            pv.Data.Template = PaperTemplate.Blank;
                            pv.Data.SourceDocLastWriteUtcTicks = ticks;
                            pv.UnloadBackground();
                            pv.ApplyAppearance();
                            ScheduleThumbnailRefresh(pv);
                        }
                    }

                    int addedCount = 0;
                    if (pages.Count > maxExistingIdx + 1)
                    {
                        var lastMatchedPv = matchedPages[^1];
                        int insertPos = _pageViews.IndexOf(lastMatchedPv) + 1;
                        if (insertPos <= 0) insertPos = _pageViews.Count;

                        for (int newIdx = maxExistingIdx + 1; newIdx < pages.Count; newIdx++)
                        {
                            var pInfo = pages[newIdx];
                            var newData = new PageData
                            {
                                Template = PaperTemplate.Blank,
                                SizePreset = pInfo.IsLandscape ? PaperSizePreset.A4Landscape : PaperSizePreset.A4Portrait,
                                Tint = PaperTint.White,
                                BackgroundImageBase64 = pInfo.ImageBase64,
                                SourceDocPath = path,
                                SourceDocPageIndex = newIdx,
                                SourceDocLastWriteUtcTicks = ticks,
                                CreatedAt = DateTime.Now
                            };

                            _currentNotebook.Pages.Insert(insertPos, newData);
                            var pv = CreateAndWirePageView(newData);
                            _pageViews.Insert(insertPos, pv);
                            PagesHostPanel.Children.Insert(insertPos, pv);
                            insertPos++;
                            addedCount++;
                        }

                        SyncAddPageCardWidth();
                        RebuildThumbnailSidebar();
                        if (_config.ShowSidebar)
                            _ = Dispatcher.BeginInvoke(RefreshAllThumbnails, DispatcherPriority.Loaded);
                    }

                    _isDirty = true;
                    SaveCurrentNotebookToDisk();
                    UpdateEditDocxButtonVisibility();

                    string extra = addedCount > 0
                        ? (IsEn ? $", +{addedCount} new page(s)" : $", thêm +{addedCount} trang mới")
                        : "";
                    StatusLabel.Text = IsEn
                        ? $"🔄 Reloaded '{Path.GetFileName(path)}' (ink preserved{extra})."
                        : $"🔄 Đã cập nhật '{Path.GetFileName(path)}' (giữ nguyên nét viết{extra}).";
                }
            }
            finally
            {
                _isReloadingDocx = false;
            }
        }

        private void DisposeAllDocxWatchers()
        {
            foreach (var w in _docxWatchers.Values)
            {
                try { w.EnableRaisingEvents = false; w.Dispose(); } catch { }
            }
            _docxWatchers.Clear();
        }

        // ==================== HỘP CHỮ (T), BĂNG CHE ĐÁP ÁN (🩹) & MẪU / CHỮ KÝ (✍️) ====================
        private void BtnAddText_Click(object sender, RoutedEventArgs e)
        {
            if (ActivePage == null) return;
            _inputModalKind = InputModalKind.InsertTextBox;
            LblInputModalTitle.Text = IsEn ? "T  Insert Text Box" : "T  Chèn hộp văn bản";
            BtnInputModalOk.Content = IsEn ? "Insert" : "Chèn vào trang";
            TxtInputModal.Text = "";
            TxtInputModal.Height = 110;
            TxtInputModal.AcceptsReturn = true;
            InputModalOverlay.Visibility = Visibility.Visible;
            TxtInputModal.Focus();
        }

        private void BtnAddTape_Click(object sender, RoutedEventArgs e)
        {
            if (ActivePage == null) return;
            var tape = JournalPageView.CreateTapeBorder(220, 40, true);
            PlaceAndSelectElement(tape);
            StatusLabel.Text = IsEn
                ? "🩹 Tape added: resize/rotate over answers, then tap it to hide/reveal."
                : "🩹 Đã thêm băng che đáp án: kéo che chỗ cần ẩn, chạm vào băng để lật mở.";
        }

        private void BtnSelSaveStamp_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedPage == null || _selectedPage.Canvas.GetSelectedStrokes().Count == 0) return;
            _inputModalKind = InputModalKind.SaveStamp;
            LblInputModalTitle.Text = IsEn ? "💾 Save Signature / Stamp" : "💾 Lưu Chữ ký / Mẫu nét vẽ";
            BtnInputModalOk.Content = IsEn ? "Save" : "Lưu mẫu";
            TxtInputModal.Text = IsEn ? $"Stamp {_config.Stamps.Count + 1}" : $"Mẫu {_config.Stamps.Count + 1}";
            TxtInputModal.Height = 38;
            TxtInputModal.AcceptsReturn = false;
            InputModalOverlay.Visibility = Visibility.Visible;
            TxtInputModal.Focus(); TxtInputModal.SelectAll();
        }

        private void BtnInputModalCancel_Click(object sender, RoutedEventArgs e) { InputModalOverlay.Visibility = Visibility.Collapsed; _inputModalKind = InputModalKind.None; }
        private void BtnInputModalOk_Click(object sender, RoutedEventArgs e) => CommitInputModal();

        private void TxtInputModal_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) { InputModalOverlay.Visibility = Visibility.Collapsed; _inputModalKind = InputModalKind.None; }
            else if (e.Key == Key.Enter && (_inputModalKind == InputModalKind.SaveStamp || Keyboard.Modifiers == ModifierKeys.Control))
            { CommitInputModal(); e.Handled = true; }
        }

        private void CommitInputModal()
        {
            string val = TxtInputModal.Text.Trim();
            InputModalOverlay.Visibility = Visibility.Collapsed;
            var kind = _inputModalKind;
            _inputModalKind = InputModalKind.None;
            if (string.IsNullOrEmpty(val)) return;

            if (kind == InputModalKind.InsertTextBox && ActivePage != null)
            {
                PlaceAndSelectElement(JournalPageView.CreateTextBorder(val, 420, true));
                StatusLabel.Text = IsEn ? "T Text box inserted." : "T Đã chèn hộp văn bản.";
            }
            else if (kind == InputModalKind.SaveStamp && _selectedPage != null)
            {
                var sel = _selectedPage.Canvas.GetSelectedStrokes();
                if (sel.Count == 0) return;
                var b = sel.GetBounds();
                var normalized = new StrokeCollection();
                foreach (var s in sel)
                {
                    var clone = s.Clone();
                    var m = new Matrix(); m.Translate(-b.Left, -b.Top);
                    clone.Transform(m, false);
                    normalized.Add(clone);
                }
                using var ms = new MemoryStream();
                normalized.Save(ms);
                _config.Stamps.Add(new SavedStamp { Name = val, StrokesBase64 = Convert.ToBase64String(ms.ToArray()) });
                SaveConfig();
                StatusLabel.Text = IsEn ? $"💾 Saved stamp '{val}'." : $"💾 Đã lưu mẫu '{val}' vào thư viện ✍️.";
            }
        }

        private void BtnStamps_Click(object sender, RoutedEventArgs e)
        {
            RebuildStampsPopup();
            StampPopup.PlacementTarget = BtnStamps;
            StampPopup.Placement = _config.DockAtBottom ? System.Windows.Controls.Primitives.PlacementMode.Top : System.Windows.Controls.Primitives.PlacementMode.Bottom;
            StampPopup.IsOpen = true;
        }

        private void RebuildStampsPopup()
        {
            StampsListPanel.Children.Clear();
            LblStampEmpty.Visibility = _config.Stamps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            foreach (var st in _config.Stamps.ToList())
            {
                var row = new Grid { Margin = new Thickness(0, 0, 0, 4) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var btnUse = new Button
                {
                    Content = "✍️ " + st.Name,
                    Height = 32,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Padding = new Thickness(8, 0, 8, 0),
                    Style = (Style)Resources["IconBtn"],
                    Background = (Brush)Resources["BgSubtle"]
                };
                btnUse.Click += (_, _) => { StampPopup.IsOpen = false; InsertStampOnActivePage(st); };
                Grid.SetColumn(btnUse, 0);
                row.Children.Add(btnUse);

                var btnDel = new Button { Content = "✕", Width = 28, Height = 32, Padding = new Thickness(0), Margin = new Thickness(4, 0, 0, 0), Style = (Style)Resources["IconBtn"], FontSize = 11 };
                btnDel.Click += (_, _) => { _config.Stamps.Remove(st); SaveConfig(); RebuildStampsPopup(); };
                Grid.SetColumn(btnDel, 1);
                row.Children.Add(btnDel);

                StampsListPanel.Children.Add(row);
            }
        }

        private void InsertStampOnActivePage(SavedStamp st)
        {
            var pv = ActivePage;
            if (pv == null || string.IsNullOrEmpty(st.StrokesBase64)) return;
            try
            {
                using var ms = new MemoryStream(Convert.FromBase64String(st.StrokesBase64));
                var strokes = new StrokeCollection(ms);
                var vis = PaperScroll.TranslatePoint(new Point(120, 140), pv.Canvas);
                double dx = Math.Clamp(vis.X, 40, Math.Max(40, pv.Canvas.Width - 180));
                double dy = Math.Clamp(vis.Y, JournalPageView.HeaderHeight + 20, Math.Max(JournalPageView.HeaderHeight + 20, pv.Canvas.Height - 160));
                var m = new Matrix(); m.Translate(dx, dy);
                strokes.Transform(m, false);

                var entry = new UndoEntry { TargetPage = pv };
                _suppressUndo = true;
                foreach (var s in strokes) { pv.Canvas.Strokes.Add(s); entry.AddedStrokes.Add(s); }
                _suppressUndo = false;

                _undoStack.Push(entry); _redoStack.Clear(); _isDirty = true;
                if (_activeMode != ActiveMode.Select) _modeBeforeBarrel = _activeMode;
                _autoExitSelectAfterPlacement = true;
                ClearOtherSelections(pv);
                EnterSelectMode(false);
                pv.Canvas.Select(strokes);
                _selectedPage = pv;
                UpdateFloatingSelectionBar();
                ScheduleThumbnailRefresh(pv);
                StatusLabel.Text = IsEn ? $"✍️ Inserted stamp '{st.Name}'." : $"✍️ Đã chèn mẫu '{st.Name}'.";
            }
            catch { }
        }

        // ==================== NHẬP FILE PDF & WORD (.DOC/.DOCX) + KÉO THẢ ====================
        private async void BtnImportDoc_Click(object sender, RoutedEventArgs e)
        {
            if (_currentNotebook == null) return;
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = IsEn ? "Select PDF or Word (.doc/.docx) file" : "Chọn file PDF hoặc Word (.doc/.docx) cần nhập",
                InitialDirectory = GetInitialFileFolder(),
                Filter = "PDF / Word (*.pdf;*.doc;*.docx)|*.pdf;*.doc;*.docx|PDF (*.pdf)|*.pdf|Word (*.doc;*.docx)|*.doc;*.docx"
            };
            if (dlg.ShowDialog() != true) return;
            RememberFileFolder(dlg.FileName);
            await ImportDocumentFileAsync(dlg.FileName);
        }

        private void AppendImportedPdfPages(List<ImportedPdfPage> pdfPages, string statusSuccess, string? sourceDocPath = null)
        {
            if (_currentNotebook == null || pdfPages.Count == 0) return;

            long sourceTicks = (!string.IsNullOrWhiteSpace(sourceDocPath) && File.Exists(sourceDocPath))
                ? File.GetLastWriteTimeUtc(sourceDocPath).Ticks
                : 0;

            int firstInsertedIdx = _pageViews.Count;
            bool reusedFirstBlank = false;

            for (int i = 0; i < pdfPages.Count; i++)
            {
                var pInfo = pdfPages[i];
                var sizePreset = pInfo.IsLandscape ? PaperSizePreset.A4Landscape : PaperSizePreset.A4Portrait;

                if (i == 0 && _pageViews.Count == 1 && _pageViews[0].IsBlankAndEmpty())
                {
                    var pv0 = _pageViews[0];
                    pv0.Data.SizePreset = sizePreset; pv0.Data.Template = PaperTemplate.Blank;
                    pv0.Data.BackgroundImageBase64 = pInfo.ImageBase64; pv0.Data.PageTitle = "";
                    pv0.Data.SourceDocPath = sourceDocPath;
                    pv0.Data.SourceDocPageIndex = sourceDocPath != null ? i : -1;
                    pv0.Data.SourceDocLastWriteUtcTicks = sourceTicks;
                    pv0.ApplyAppearance();
                    firstInsertedIdx = 0; reusedFirstBlank = true;
                }
                else
                {
                    var newData = new PageData
                    {
                        Template = PaperTemplate.Blank,
                        SizePreset = sizePreset,
                        Tint = PaperTint.White,
                        BackgroundImageBase64 = pInfo.ImageBase64,
                        SourceDocPath = sourceDocPath,
                        SourceDocPageIndex = sourceDocPath != null ? i : -1,
                        SourceDocLastWriteUtcTicks = sourceTicks,
                        CreatedAt = DateTime.Now
                    };
                    _currentNotebook.Pages.Add(newData);
                    var pv = CreateAndWirePageView(newData);
                    _pageViews.Add(pv); PagesHostPanel.Children.Add(pv);
                }
            }

            if (!string.IsNullOrWhiteSpace(sourceDocPath)
                && (sourceDocPath.EndsWith(".docx", StringComparison.OrdinalIgnoreCase) || sourceDocPath.EndsWith(".doc", StringComparison.OrdinalIgnoreCase)))
                EnsureDocxWatcher(sourceDocPath);

            _currentPageIndex = reusedFirstBlank ? 0 : firstInsertedIdx;
            SyncAddPageCardWidth(); RebuildThumbnailSidebar(); SaveCurrentNotebookToDisk();
            UpdateEditDocxButtonVisibility();
            _ = Dispatcher.BeginInvoke(() => { if (_config.ShowSidebar) { RefreshAllThumbnails(); ScrollSidebarToPage(_currentPageIndex); } ScrollToPage(_currentPageIndex); }, DispatcherPriority.Loaded);
            StatusLabel.Text = statusSuccess;
        }

        private async Task ImportDocumentFileAsync(string filePath)
        {
            if (_isImportingDoc || _currentNotebook == null || !File.Exists(filePath)) return;
            _isImportingDoc = true;

            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            string docName = Path.GetFileNameWithoutExtension(filePath);

            var progress = new Progress<(int current, int total)>(p =>
            {
                StatusLabel.Text = IsEn
                    ? $"⏳ Importing '{docName}': page {p.current}/{p.total}..."
                    : $"⏳ Đang nhập '{docName}': trang {p.current}/{p.total}...";
            });

            try
            {
                if (ext == ".pdf")
                {
                    StatusLabel.Text = IsEn ? $"⏳ Importing PDF '{docName}'..." : $"⏳ Đang nhập các trang PDF '{docName}'...";
                    var pdfPages = await DocumentImportService.ImportPdfCrispAsync(filePath, maxPages: 0, targetDpi: 240, progress: progress);
                    if (pdfPages.Count == 0) { StatusLabel.Text = IsEn ? "PDF has no pages." : "File PDF không có trang nào."; return; }

                    AppendImportedPdfPages(pdfPages,
                        IsEn ? $"📥 Imported {pdfPages.Count} PDF pages from '{docName}'." : $"📥 Đã nhập {pdfPages.Count} trang PDF '{docName}' làm nền viết!",
                        sourceDocPath: filePath);
                }
                else if (ext == ".docx" || ext == ".doc")
                {
                    StatusLabel.Text = IsEn ? $"⏳ Converting Word '{docName}' (preserving formulas)..." : $"⏳ Đang chuyển Word '{docName}' sang trang viết (giữ nguyên công thức)...";
                    var wordPdfPages = await DocumentImportService.ImportWordAsPdfPagesAsync(filePath, maxPages: 0, progress: progress);
                    if (wordPdfPages != null && wordPdfPages.Count > 0)
                    {
                        AppendImportedPdfPages(wordPdfPages,
                            IsEn ? $"📥 Imported {wordPdfPages.Count} Word pages from '{docName}'." : $"📥 Đã nhập {wordPdfPages.Count} trang Word '{docName}' (giữ nguyên công thức)!",
                            sourceDocPath: filePath);
                        return;
                    }

                    if (ext == ".doc")
                    {
                        MessageBox.Show(IsEn ? "Please install Microsoft Word or LibreOffice to import .doc files." : "Cần cài Microsoft Word hoặc LibreOffice để đọc file .doc cũ.");
                        return;
                    }

                    StatusLabel.Text = IsEn ? $"⏳ Reading Word file '{docName}'..." : $"⏳ Đang đọc file Word '{docName}'...";
                    var content = DocumentImportService.ImportDocx(filePath);
                    if (content.RtfChunks.Count == 0 && content.Images.Count == 0)
                    {
                        MessageBox.Show(IsEn ? "No text or images found in this Word file." : "Không tìm thấy văn bản hoặc ảnh trong file Word này.");
                        return;
                    }

                    int startIdx = _currentPageIndex;
                    if (ActivePage == null || !ActivePage.IsBlankAndEmpty())
                    {
                        var ts = ActivePage?.Data ?? new PageData();
                        var nd = new PageData { PageTitle = docName, Template = ts.Template, SizePreset = ts.SizePreset, Tint = ts.Tint, CreatedAt = DateTime.Now };
                        _currentNotebook.Pages.Add(nd);
                        var pv = CreateAndWirePageView(nd);
                        _pageViews.Add(pv); PagesHostPanel.Children.Add(pv);
                        startIdx = _pageViews.Count - 1;
                    }
                    else { ActivePage.Data.PageTitle = docName; ActivePage.ApplyAppearance(); }

                    for (int i = 0; i < content.RtfChunks.Count; i++)
                    {
                        JournalPageView targetPv;
                        if (i == 0) targetPv = _pageViews[startIdx];
                        else
                        {
                            var bd = _pageViews[startIdx].Data;
                            var nextData = new PageData { PageTitle = $"{docName} ({i + 1})", Template = bd.Template, SizePreset = bd.SizePreset, Tint = bd.Tint, CreatedAt = DateTime.Now };
                            _currentNotebook.Pages.Add(nextData);
                            targetPv = CreateAndWirePageView(nextData);
                            _pageViews.Add(targetPv); PagesHostPanel.Children.Add(targetPv);
                        }

                        var wordBox = JournalPageView.CreateWordBorder(content.RtfChunks[i], Math.Max(480, targetPv.Canvas.Width - 96), _activeMode == ActiveMode.Select);
                        InkCanvas.SetLeft(wordBox, 48); InkCanvas.SetTop(wordBox, JournalPageView.HeaderHeight + 16);
                        targetPv.Canvas.Children.Add(wordBox);
                    }

                    if (content.Images.Count > 0)
                    {
                        var imgPage = _pageViews[^1];
                        double y = JournalPageView.HeaderHeight + (content.RtfChunks.Count > 0 ? 480 : 24);
                        foreach (var bmp in content.Images.Take(8))
                        {
                            double maxW = Math.Min(460, imgPage.Canvas.Width - 100);
                            double scale = bmp.PixelWidth > maxW ? maxW / bmp.PixelWidth : 1.0;
                            double h = Math.Max(60, bmp.PixelHeight * scale);
                            if (y + h > imgPage.Canvas.Height - 40)
                            {
                                var nd = new PageData { Template = imgPage.Data.Template, SizePreset = imgPage.Data.SizePreset, Tint = imgPage.Data.Tint };
                                _currentNotebook.Pages.Add(nd); imgPage = CreateAndWirePageView(nd);
                                _pageViews.Add(imgPage); PagesHostPanel.Children.Add(imgPage);
                                y = JournalPageView.HeaderHeight + 20;
                            }
                            var img = new Image { Source = bmp, Width = Math.Max(100, bmp.PixelWidth * scale), Height = h, Stretch = Stretch.Uniform, IsHitTestVisible = _activeMode == ActiveMode.Select };
                            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                            InkCanvas.SetLeft(img, 54); InkCanvas.SetTop(img, y); imgPage.Canvas.Children.Add(img);
                            y += h + 20;
                        }
                    }

                    _currentPageIndex = startIdx;
                    SyncAddPageCardWidth(); RebuildThumbnailSidebar(); SaveCurrentNotebookToDisk();
                    _ = Dispatcher.BeginInvoke(() => { if (_config.ShowSidebar) { RefreshAllThumbnails(); ScrollSidebarToPage(_currentPageIndex); } ScrollToPage(_currentPageIndex); }, DispatcherPriority.Loaded);
                    StatusLabel.Text = IsEn ? $"📥 Imported Word '{docName}'." : $"📥 Đã nhập file Word '{docName}'.";
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show((IsEn ? "Document import error: " : "Lỗi nhập tài liệu: ") + ex.Message);
            }
            finally
            {
                _isImportingDoc = false;
            }
        }

        private void Window_PreviewDragOver(object sender, DragEventArgs e)
        {
            if (EditorView.Visibility == Visibility.Visible && e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Copy;
                e.Handled = true;
            }
            else e.Effects = DragDropEffects.None;
        }

        private async void Window_Drop(object sender, DragEventArgs e)
        {
            if (EditorView.Visibility != Visibility.Visible || ActivePage == null) return;
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;

            string[] imgExts = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp" };
            int imgCount = 0;

            foreach (var file in files)
            {
                if (!File.Exists(file)) continue;
                string ext = Path.GetExtension(file).ToLowerInvariant();
                if (imgExts.Contains(ext))
                {
                    try
                    {
                        var bi = new BitmapImage();
                        bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.UriSource = new Uri(file); bi.EndInit(); bi.Freeze();
                        InsertImageOnPaper(bi, IsEn ? "🖼️ Dropped image inserted." : "🖼️ Đã thả ảnh vào trang.");
                        imgCount++;
                    }
                    catch { }
                }
                else if (ext == ".pdf" || ext == ".docx" || ext == ".doc")
                {
                    await ImportDocumentFileAsync(file);
                }
            }

            if (imgCount > 1)
                StatusLabel.Text = IsEn ? $"🖼️ Inserted {imgCount} dropped images." : $"🖼️ Đã thả {imgCount} ảnh vào trang.";
        }

        // ==================== ẨN/HIỆN TAB PREVIEW, THÊM TRANG & VUỐT THANH BÊN ====================
        private void BtnToggleSidebar_Click(object sender, RoutedEventArgs e) => ApplySidebarVisibility(PageSidebarBorder.Visibility != Visibility.Visible);
        private void BtnAddPage_Click(object sender, RoutedEventArgs e) => TriggerAddPageSafe();
        private void AddPageFrameCard_Click(object sender, RoutedEventArgs e) => TriggerAddPageSafe();

        private void TriggerAddPageSafe()
        {
            if ((DateTime.UtcNow - _lastAddPageTap).TotalMilliseconds < 320) return;
            _lastAddPageTap = DateTime.UtcNow;
            AppendNewPageAndScroll();
        }

        private void AttachSidebarTouchAndStylusScroll()
        {
            SidebarScroll.PreviewStylusDown += (_, e) =>
            {
                if (e.StylusDevice == null || IsInsideScrollBarOrButton(e.OriginalSource as DependencyObject)) return;
                _sidebarDragDown = true; _sidebarDragging = false; _sidebarDragStylusId = e.StylusDevice.Id;
                _sidebarDragStart = e.GetPosition(SidebarScroll); _sidebarStartOffset = SidebarScroll.VerticalOffset;
            };
            SidebarScroll.PreviewStylusMove += (_, e) =>
            {
                if (!_sidebarDragDown || e.StylusDevice == null || e.StylusDevice.Id != _sidebarDragStylusId) return;
                double dy = e.GetPosition(SidebarScroll).Y - _sidebarDragStart.Y;
                if (!_sidebarDragging && Math.Abs(dy) > 7) { _sidebarDragging = true; SidebarScroll.CaptureStylus(); }
                if (_sidebarDragging) { SidebarScroll.ScrollToVerticalOffset(Math.Max(0, _sidebarStartOffset - dy)); e.Handled = true; }
            };
            SidebarScroll.PreviewStylusUp += (_, e) =>
            {
                if (e.StylusDevice == null || e.StylusDevice.Id != _sidebarDragStylusId) return;
                _sidebarDragDown = false;
                if (_sidebarDragging) { SidebarScroll.ReleaseStylusCapture(); _sidebarDragging = false; _sidebarLastDragEnd = DateTime.UtcNow; e.Handled = true; }
            };
            SidebarScroll.LostStylusCapture += (_, _) => { _sidebarDragDown = false; _sidebarDragging = false; };
        }

        private static bool IsInsideScrollBarOrButton(DependencyObject? d) { while (d != null) { if (d is System.Windows.Controls.Primitives.ScrollBar || d is Button) return true; d = VisualTreeHelper.GetParent(d); } return false; }
        private static bool IsInsideInteractiveControl(DependencyObject? d) { while (d != null) { if (d is Button || d is TextBox || d is System.Windows.Controls.Primitives.ScrollBar) return true; d = VisualTreeHelper.GetParent(d); } return false; }
        private static T? FindVisualAncestor<T>(DependencyObject? d) where T : DependencyObject { while (d != null) { if (d is T match) return match; d = VisualTreeHelper.GetParent(d); } return null; }

        private void AppendNewPageAndScroll()
        {
            if (_currentNotebook == null) return;
            var ts = _pageViews.Count > 0 ? _pageViews[^1].Data : new PageData();
            var newData = new PageData { Template = ts.BackgroundImageBase64 != null ? PaperTemplate.RuledMedium : ts.Template, SizePreset = ts.SizePreset, Tint = ts.Tint, CreatedAt = DateTime.Now };
            _currentNotebook.Pages.Add(newData);
            var pv = CreateAndWirePageView(newData);
            _pageViews.Add(pv); PagesHostPanel.Children.Add(pv);
            SyncAddPageCardWidth();
            _currentPageIndex = _pageViews.Count - 1;
            RebuildThumbnailSidebar(); SaveCurrentNotebookToDisk();
            UpdateEditDocxButtonVisibility();
            _ = Dispatcher.BeginInvoke(() => { if (_config.ShowSidebar && !_isFocusMode) { RefreshAllThumbnails(); ScrollSidebarToPage(_currentPageIndex); } ScrollToPage(_currentPageIndex); }, DispatcherPriority.Loaded);
        }

        private void DeletePage(int idx)
        {
            if (_currentNotebook == null || _pageViews.Count <= 1 || idx < 0 || idx >= _pageViews.Count) return;

            var pv = _pageViews[idx];
            if (_selectedPage == pv)
            {
                _selectedPage = null;
                FloatingSelectionBar.Visibility = Visibility.Collapsed;
                FreeRotateHandle.Visibility = Visibility.Collapsed;
            }

            _dirtyThumbPages.Remove(pv);
            pv.UnloadBackground();
            _currentNotebook.Pages.RemoveAt(idx);
            _pageViews.RemoveAt(idx);
            PagesHostPanel.Children.RemoveAt(idx);

            if (idx < _thumbItems.Count)
            {
                _thumbItems[idx].ThumbImage.Source = null;
                _thumbItems.RemoveAt(idx);
                PagesListPanel.Children.RemoveAt(idx);
            }

            for (int i = idx; i < _thumbItems.Count; i++)
                _thumbItems[i].Label.Text = GetPageSidebarLabel(i, _pageViews[i].Data);

            _currentPageIndex = Math.Clamp(_currentPageIndex > idx ? _currentPageIndex - 1 : _currentPageIndex, 0, _pageViews.Count - 1);

            SyncAddPageCardWidth();
            UpdateSidebarHighlight();
            UpdateEditDocxButtonVisibility();
            _isDirty = true;
            if (_config.ShowSidebar) RefreshAllThumbnails();
            UpdateVisibleBackgroundWindow();
        }

        private void ScheduleViewportBackgroundSync()
        {
            _scrollBgTimer.Stop();
            _scrollBgTimer.Start();
        }

        private void UpdateVisibleBackgroundWindow()
        {
            if (_pageViews.Count == 0 || EditorView.Visibility != Visibility.Visible) return;

            int firstVis = _pageViews.Count - 1;
            int lastVis = 0;
            bool anyVis = false;
            double vpH = PaperScroll.ViewportHeight > 0 ? PaperScroll.ViewportHeight : 900;
            double scaleY = PageScale.ScaleY > 0.05 ? PageScale.ScaleY : 1.0;

            for (int i = 0; i < _pageViews.Count; i++)
            {
                var pv = _pageViews[i];
                if (!pv.IsLoaded) continue;
                double top = pv.TranslatePoint(new Point(0, 0), PaperScroll).Y;
                double h = (pv.ActualHeight > 0 ? pv.ActualHeight : pv.Data.GetDimensions().h) * scaleY;
                if (top + h >= -150 && top <= vpH + 150)
                {
                    if (i < firstVis) firstVis = i;
                    if (i > lastVis) lastVis = i;
                    anyVis = true;
                }
            }

            if (!anyVis)
            {
                firstVis = Math.Clamp(_currentPageIndex, 0, _pageViews.Count - 1);
                lastVis = firstVis;
            }

            int keepStart = Math.Max(0, firstVis - 1);
            int keepEnd = Math.Min(_pageViews.Count - 1, lastVis + 1);

            for (int i = 0; i < _pageViews.Count; i++)
            {
                var pv = _pageViews[i];
                if (string.IsNullOrWhiteSpace(pv.Data.BackgroundImageBase64)) continue;

                if (i >= keepStart && i <= keepEnd)
                    pv.LoadBackground();
                else
                    pv.UnloadBackground();
            }
        }

        private void RebuildThumbnailSidebar()
        {
            PagesListPanel.Children.Clear(); _thumbItems.Clear();
            for (int i = 0; i < _pageViews.Count; i++)
            {
                var pv = _pageViews[i];
                bool isActive = (i == _currentPageIndex);
                var card = new Border { Margin = new Thickness(0, 0, 0, 10), Padding = new Thickness(7), CornerRadius = new CornerRadius(9), Background = isActive ? new SolidColorBrush(Color.FromArgb(26, 37, 99, 235)) : (Brush)Resources["BgCard"], BorderBrush = isActive ? new SolidColorBrush(Color.FromRgb(37, 99, 235)) : (Brush)Resources["BorderSubtle"], BorderThickness = new Thickness(isActive ? 2 : 1), Cursor = Cursors.Hand };
                var stack = new StackPanel();
                var thumbImg = new Image { Stretch = Stretch.Uniform, MaxHeight = 195 };
                stack.Children.Add(new Border { Background = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromRgb(203, 213, 225)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), MinHeight = 96, Child = thumbImg });

                var footer = new Grid { Margin = new Thickness(0, 6, 0, 0) };
                footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var lbl = new TextBlock { Text = GetPageSidebarLabel(i, pv.Data), FontSize = 11.5, FontWeight = isActive ? FontWeights.Bold : FontWeights.SemiBold, Foreground = (Brush)Resources["FgPrimary"], VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                Grid.SetColumn(lbl, 0); footer.Children.Add(lbl);

                var btnDel = new Button { Content = "✕", Width = 22, Height = 22, Style = (Style)Resources["IconBtn"], Padding = new Thickness(0), FontSize = 10, ToolTip = IsEn ? "Delete page" : "Xóa trang này", Visibility = _pageViews.Count > 1 ? Visibility.Visible : Visibility.Collapsed };
                btnDel.Click += (_, e) =>
                {
                    e.Handled = true;
                    int curIdx = _pageViews.IndexOf(pv);
                    if (curIdx >= 0) DeletePage(curIdx);
                };
                Grid.SetColumn(btnDel, 1); footer.Children.Add(btnDel);

                stack.Children.Add(footer); card.Child = stack;
                card.MouseLeftButtonUp += (_, _) =>
                {
                    if ((DateTime.UtcNow - _sidebarLastDragEnd).TotalMilliseconds < 220) return;
                    int curIdx = _pageViews.IndexOf(pv);
                    if (curIdx < 0) return;
                    _currentPageIndex = curIdx; UpdateSidebarHighlight(); ScrollSidebarToPage(curIdx); SyncSettingsControls(); UpdateEditDocxButtonVisibility(); ScrollToPage(curIdx);
                };
                _thumbItems.Add(new SidebarThumbItem { Card = card, ThumbImage = thumbImg, Label = lbl });
                PagesListPanel.Children.Add(card);
            }
        }

        private string GetPageSidebarLabel(int idx, PageData data) => string.IsNullOrWhiteSpace(data.PageTitle) ? $"{(IsEn ? "Page" : "Trang")} {idx + 1}" : $"{idx + 1}. {data.PageTitle}";
        private void UpdateSidebarLabelForPage(JournalPageView pv) { int idx = _pageViews.IndexOf(pv); if (idx >= 0 && idx < _thumbItems.Count) _thumbItems[idx].Label.Text = GetPageSidebarLabel(idx, pv.Data); }

        private void UpdateSidebarHighlight()
        {
            for (int i = 0; i < _thumbItems.Count; i++)
            {
                bool active = (i == _currentPageIndex);
                _thumbItems[i].Card.Background = active ? new SolidColorBrush(Color.FromArgb(26, 37, 99, 235)) : (Brush)Resources["BgCard"];
                _thumbItems[i].Card.BorderBrush = active ? new SolidColorBrush(Color.FromRgb(37, 99, 235)) : (Brush)Resources["BorderSubtle"];
                _thumbItems[i].Card.BorderThickness = new Thickness(active ? 2 : 1);
                _thumbItems[i].Label.FontWeight = active ? FontWeights.Bold : FontWeights.SemiBold;
            }
        }

        private void ScrollSidebarToPage(int idx)
        {
            if (PageSidebarBorder.Visibility != Visibility.Visible || _sidebarDragging) return;
            if (idx < 0 || idx >= _thumbItems.Count) return;
            _thumbItems[idx].Card.BringIntoView();
        }

        private void ScrollToPage(int idx)
        {
            if (idx < 0 || idx >= _pageViews.Count) return;
            PagesOuterStack.UpdateLayout();
            var pt = _pageViews[idx].TranslatePoint(new Point(0, 0), PagesOuterStack);
            PaperScroll.ScrollToVerticalOffset(Math.Max(0, (pt.Y * PageScale.ScaleY) + PagesOuterStack.Margin.Top - (_config.DockAtBottom ? 14 : 64)));
            ScheduleViewportBackgroundSync();
        }

        private void ScheduleThumbnailRefresh(JournalPageView pv) { if (PageSidebarBorder.Visibility != Visibility.Visible) return; _dirtyThumbPages.Add(pv); _thumbTimer.Stop(); _thumbTimer.Start(); }
        private void FlushDirtyThumbnails() { if (PageSidebarBorder.Visibility != Visibility.Visible) { _dirtyThumbPages.Clear(); return; } foreach (var pv in _dirtyThumbPages.ToList()) { int idx = _pageViews.IndexOf(pv); if (idx >= 0 && idx < _thumbItems.Count) _thumbItems[idx].ThumbImage.Source = pv.RenderThumbnail(150); } _dirtyThumbPages.Clear(); }

        private void RefreshVisibleThumbnailsByViewport()
        {
            if (PageSidebarBorder.Visibility != Visibility.Visible || _thumbItems.Count == 0) return;

            double topEdge = SidebarScroll.VerticalOffset - 360;
            double bottomEdge = SidebarScroll.VerticalOffset + SidebarScroll.ViewportHeight + 360;

            for (int i = 0; i < _pageViews.Count && i < _thumbItems.Count; i++)
            {
                var card = _thumbItems[i].Card;
                if (!card.IsLoaded) continue;

                double cardTop = card.TranslatePoint(new Point(0, 0), PagesListPanel).Y;
                double cardBottom = cardTop + (card.ActualHeight > 0 ? card.ActualHeight : 230);

                bool inView = cardBottom >= topEdge && cardTop <= bottomEdge;
                if (inView)
                {
                    if (_thumbItems[i].ThumbImage.Source == null)
                        _thumbItems[i].ThumbImage.Source = _pageViews[i].RenderThumbnail(120);
                }
                else if (_thumbItems[i].ThumbImage.Source != null)
                {
                    _thumbItems[i].ThumbImage.Source = null;
                }
            }
        }

        private void RefreshAllThumbnails() => RefreshVisibleThumbnailsByViewport();

        // ==================== XUẤT PDF & IN ====================
        private List<BitmapSource> RenderAllPagesForExport(double dpi) => _pageViews.Select(pv => pv.RenderForExport(dpi)).ToList();

        private void BtnExportPdf_Click(object sender, RoutedEventArgs e)
        {
            if (_currentNotebook == null || _pageViews.Count == 0) return;
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = IsEn ? "Export Journal to PDF" : "Xuất sổ tay ra PDF",
                InitialDirectory = GetInitialFileFolder(),
                FileName = _currentNotebook.Title + ".pdf",
                Filter = "PDF Document (*.pdf)|*.pdf"
            };
            if (dlg.ShowDialog() != true) return;
            RememberFileFolder(dlg.FileName);
            try
            {
                ClearAllSelections();
                PdfAndPrintService.ExportJournalPagesToPdf(_pageViews, dlg.FileName);
                StatusLabel.Text = IsEn ? $"📕 Exported {_pageViews.Count} vector pages to PDF." : $"📕 Đã xuất {_pageViews.Count} trang PDF chuẩn Vector.";
            }
            catch (Exception ex) { MessageBox.Show((IsEn ? "PDF export error: " : "Lỗi xuất PDF: ") + ex.Message); }
        }

        private void BtnPrint_Click(object sender, RoutedEventArgs e)
        {
            if (_currentNotebook == null || _pageViews.Count == 0) return;
            try
            {
                if (PdfAndPrintService.ShowPrintPreviewAndPrint(RenderAllPagesForExport(144), _currentPageIndex, _currentNotebook.Title, this))
                    StatusLabel.Text = IsEn ? "🖨️ Print job sent." : "🖨️ Đã gửi lệnh in thành công.";
            }
            catch (Exception ex) { MessageBox.Show((IsEn ? "Print error: " : "Lỗi in tài liệu: ") + ex.Message); }
        }

        // ==================== THANH Ô BÚT, TẨY, NẮN HÌNH, THƯỚC & LASER ====================
        private void RebuildPenSlotsBar()
        {
            if (PenSlotsPanel == null) return;
            PenSlotsPanel.Children.Clear();
            for (int i = 0; i < _config.Pens.Count; i++)
            {
                int idx = i; var slot = _config.Pens[i];
                bool isSelected = (_activeMode == ActiveMode.PenSlot && _config.ActivePenIndex == i);
                string icon = slot.Kind switch { PenKind.Pencil => "✏️", PenKind.Highlighter => "🖍️", _ => "✒️" };

                var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                sp.Children.Add(new TextBlock { Text = icon, FontSize = 13, Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center });
                sp.Children.Add(new Shapes.Ellipse { Width = 13, Height = 13, Fill = new SolidColorBrush(ParseHexColor(slot.ColorHex)), Stroke = new SolidColorBrush(_config.DarkMode ? Color.FromRgb(161, 161, 170) : Color.FromRgb(148, 163, 184)), StrokeThickness = 1.2, VerticalAlignment = VerticalAlignment.Center });

                var btn = new Button
                {
                    Content = sp, Style = (Style)Resources["IconBtn"], Height = 34, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(0, 0, 4, 0),
                    Background = isSelected ? new SolidColorBrush(Color.FromArgb(40, 37, 99, 235)) : Brushes.Transparent,
                    BorderBrush = isSelected ? new SolidColorBrush(Color.FromRgb(37, 99, 235)) : Brushes.Transparent,
                    BorderThickness = new Thickness(isSelected ? 1.5 : 0)
                };
                btn.Click += (_, _) => { if (_activeMode == ActiveMode.PenSlot && _config.ActivePenIndex == idx) OpenPenConfigPopup(idx, btn); else ActivatePenSlot(idx); };
                btn.MouseRightButtonUp += (_, _) => { ActivatePenSlot(idx); OpenPenConfigPopup(idx, btn); };
                PenSlotsPanel.Children.Add(btn);
            }

            BtnAddPen.Visibility = _config.Pens.Count < 8 ? Visibility.Visible : Visibility.Collapsed;
            BtnEraser.Background = _activeMode == ActiveMode.Eraser ? new SolidColorBrush(Color.FromArgb(40, 37, 99, 235)) : Brushes.Transparent;
            BtnSelect.Background = _activeMode == ActiveMode.Select ? new SolidColorBrush(Color.FromArgb(40, 37, 99, 235)) : Brushes.Transparent;

            bool shapeOn = _config.ShapeMode != ShapeSnapMode.Off;
            BtnShapeSnap.Background = shapeOn ? new SolidColorBrush(Color.FromArgb(48, 16, 185, 129)) : Brushes.Transparent;
            BtnShapeSnap.BorderBrush = shapeOn ? new SolidColorBrush(Color.FromRgb(16, 185, 129)) : Brushes.Transparent;
            BtnShapeSnap.BorderThickness = new Thickness(shapeOn ? 1.5 : 0);

            bool rulerOn = FloatingRuler.Visibility == Visibility.Visible;
            BtnRuler.Background = rulerOn ? new SolidColorBrush(Color.FromArgb(48, 37, 99, 235)) : Brushes.Transparent;
            BtnRuler.BorderBrush = rulerOn ? new SolidColorBrush(Color.FromRgb(37, 99, 235)) : Brushes.Transparent;
            BtnRuler.BorderThickness = new Thickness(rulerOn ? 1.5 : 0);

            BtnLaser.Background = _activeMode == ActiveMode.Laser ? new SolidColorBrush(Color.FromArgb(48, 239, 68, 68)) : Brushes.Transparent;
            BtnLaser.BorderBrush = _activeMode == ActiveMode.Laser ? new SolidColorBrush(Color.FromRgb(239, 68, 68)) : Brushes.Transparent;
            BtnLaser.BorderThickness = new Thickness(_activeMode == ActiveMode.Laser ? 1.5 : 0);
        }

        private DrawingAttributes BuildDrawingAttributes(PenSlot slot)
        {
            var baseColor = ParseHexColor(slot.ColorHex);
            var da = new DrawingAttributes { FitToCurve = true };
            if (slot.Kind == PenKind.Highlighter) { da.IsHighlighter = true; da.IgnorePressure = true; da.StylusTip = StylusTip.Rectangle; da.Width = Math.Max(8, slot.Size * 0.75); da.Height = Math.Max(14, slot.Size * 1.35); da.Color = Color.FromArgb(135, baseColor.R, baseColor.G, baseColor.B); }
            else if (slot.Kind == PenKind.Pencil) { da.IsHighlighter = false; da.IgnorePressure = false; da.StylusTip = StylusTip.Ellipse; da.Width = slot.Size; da.Height = slot.Size; da.Color = Color.FromArgb(185, baseColor.R, baseColor.G, baseColor.B); }
            else { da.IsHighlighter = false; da.IgnorePressure = false; da.StylusTip = StylusTip.Ellipse; da.Width = slot.Size; da.Height = slot.Size; da.Color = baseColor; }
            return da;
        }

        private void ApplyCurrentToolToPage(JournalPageView pv)
        {
            if (_activeMode == ActiveMode.Select) { pv.SetElementsHitTestable(true); pv.Canvas.DesiredEditingMode = InkCanvasEditingMode.Select; pv.Canvas.EditingMode = InkCanvasEditingMode.Select; }
            else if (_activeMode == ActiveMode.Laser) { pv.SetElementsHitTestable(false); pv.Canvas.DefaultDrawingAttributes = new DrawingAttributes { Color = Color.FromRgb(239, 68, 68), Width = 5.5, Height = 5.5, FitToCurve = true, IgnorePressure = true }; pv.Canvas.DesiredEditingMode = InkCanvasEditingMode.Ink; pv.Canvas.EditingMode = InkCanvasEditingMode.Ink; }
            else if (_activeMode == ActiveMode.Eraser)
            {
                pv.SetElementsHitTestable(false);
                if (_config.EraserMode == EraserKind.ByPoint) { pv.Canvas.EraserShape = new EllipseStylusShape(14, 14); pv.Canvas.DesiredEditingMode = InkCanvasEditingMode.EraseByPoint; pv.Canvas.EditingMode = InkCanvasEditingMode.EraseByPoint; }
                else if (_config.EraserMode == EraserKind.HighlighterOnly) { pv.Canvas.DefaultDrawingAttributes = new DrawingAttributes { Color = Color.FromArgb(75, 250, 204, 21), Width = 14, Height = 14, FitToCurve = true, IgnorePressure = true }; pv.Canvas.DesiredEditingMode = InkCanvasEditingMode.Ink; pv.Canvas.EditingMode = InkCanvasEditingMode.Ink; }
                else { pv.Canvas.DesiredEditingMode = InkCanvasEditingMode.EraseByStroke; pv.Canvas.EditingMode = InkCanvasEditingMode.EraseByStroke; }
            }
            else { pv.SetElementsHitTestable(false); pv.Canvas.DefaultDrawingAttributes = BuildDrawingAttributes(_config.Pens[_config.ActivePenIndex]); pv.Canvas.DesiredEditingMode = InkCanvasEditingMode.Ink; pv.Canvas.EditingMode = InkCanvasEditingMode.Ink; }
        }

        private void ApplyCurrentToolToAllPages() { foreach (var pv in _pageViews) ApplyCurrentToolToPage(pv); }
        private void ClearAllSelections() { foreach (var pv in _pageViews) pv.ClearSelection(); _selectedPage = null; FloatingSelectionBar.Visibility = Visibility.Collapsed; FreeRotateHandle.Visibility = Visibility.Collapsed; }
        private void ClearOtherSelections(JournalPageView keep) { foreach (var pv in _pageViews) if (pv != keep) pv.ClearSelection(); }

        private void ActivatePenSlot(int index)
        {
            if (_config.Pens.Count == 0) return;
            _config.ActivePenIndex = Math.Clamp(index, 0, _config.Pens.Count - 1);
            _activeMode = ActiveMode.PenSlot; _barrelLassoActive = false; _autoExitSelectAfterPlacement = false;
            ZoomViewport.IsManipulationEnabled = true; ClearAllSelections(); ApplyCurrentToolToAllPages(); RebuildPenSlotsBar(); SaveConfig();
        }

        private void BtnAddPen_Click(object sender, RoutedEventArgs e) { if (_config.Pens.Count >= 8) return; _config.Pens.Add(new PenSlot { Kind = PenKind.InkPen, ColorHex = "#15803D", Size = 2.8 }); ActivatePenSlot(_config.Pens.Count - 1); }

        private void OpenPenConfigPopup(int slotIndex, Button anchor)
        {
            _editingSlotIndex = slotIndex; var slot = _config.Pens[slotIndex];
            _updatingUi = true;
            PopupTitle.Text = IsEn ? $"Pen #{slotIndex + 1}" : $"Bút #{slotIndex + 1}";
            BtnDeletePenSlot.Visibility = _config.Pens.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            UpdatePopupTypeButtons(slot.Kind);
            var c = ParseHexColor(slot.ColorHex); ColorPreviewBox.Background = new SolidColorBrush(c);
            RgbToHsl(c, out double h, out _, out double l);
            HueSlider.Value = h; LightSlider.Value = Math.Clamp(l, LightSlider.Minimum, LightSlider.Maximum);
            PopupSizeSlider.Value = Math.Clamp(slot.Size, PopupSizeSlider.Minimum, PopupSizeSlider.Maximum);
            PopupSizeLabel.Text = $"{slot.Size:0.0} px";
            _updatingUi = false;
            PenConfigPopup.PlacementTarget = anchor;
            PenConfigPopup.Placement = _config.DockAtBottom ? System.Windows.Controls.Primitives.PlacementMode.Top : System.Windows.Controls.Primitives.PlacementMode.Bottom;
            PenConfigPopup.IsOpen = true;
        }

        private void UpdatePopupTypeButtons(PenKind kind)
        {
            void StyleBtn(Button b, bool active) { b.Background = active ? new SolidColorBrush(Color.FromRgb(37, 99, 235)) : (Brush)Resources["BgSubtle"]; b.Foreground = active ? Brushes.White : (Brush)Resources["FgPrimary"]; }
            StyleBtn(BtnTypeInk, kind == PenKind.InkPen); StyleBtn(BtnTypePencil, kind == PenKind.Pencil); StyleBtn(BtnTypeHigh, kind == PenKind.Highlighter);
        }

        private void SetEditingPenKind(PenKind kind)
        {
            var slot = _config.Pens[_editingSlotIndex]; slot.Kind = kind;
            if (kind == PenKind.Highlighter && slot.Size < 10) slot.Size = 16; else if (kind != PenKind.Highlighter && slot.Size > 12) slot.Size = 2.8;
            _updatingUi = true; PopupSizeSlider.Value = slot.Size; PopupSizeLabel.Text = $"{slot.Size:0.0} px"; _updatingUi = false;
            UpdatePopupTypeButtons(kind); ApplyCurrentToolToAllPages(); RebuildPenSlotsBar(); SaveConfig();
        }

        private void BtnTypeInk_Click(object sender, RoutedEventArgs e) => SetEditingPenKind(PenKind.InkPen);
        private void BtnTypePencil_Click(object sender, RoutedEventArgs e) => SetEditingPenKind(PenKind.Pencil);
        private void BtnTypeHigh_Click(object sender, RoutedEventArgs e) => SetEditingPenKind(PenKind.Highlighter);

        private void BtnPresetColor_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.Tag is not string hex) return;
            _config.Pens[_editingSlotIndex].ColorHex = hex;
            var c = ParseHexColor(hex); ColorPreviewBox.Background = new SolidColorBrush(c);
            _updatingUi = true; RgbToHsl(c, out double h, out _, out double l); HueSlider.Value = h; LightSlider.Value = Math.Clamp(l, LightSlider.Minimum, LightSlider.Maximum); _updatingUi = false;
            ApplyCurrentToolToAllPages(); RebuildPenSlotsBar(); SaveConfig();
        }

        private void ColorSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_updatingUi || !IsLoaded) return;
            var c = HslToRgb(HueSlider.Value, 0.85, LightSlider.Value);
            _config.Pens[_editingSlotIndex].ColorHex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            ColorPreviewBox.Background = new SolidColorBrush(c);
            ApplyCurrentToolToAllPages(); RebuildPenSlotsBar(); SaveConfig();
        }

        private void PopupSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_updatingUi || !IsLoaded) return;
            double sz = Math.Round(e.NewValue, 1); _config.Pens[_editingSlotIndex].Size = sz; PopupSizeLabel.Text = $"{sz:0.0} px";
            ApplyCurrentToolToAllPages(); SaveConfig();
        }

        private void BtnDeletePenSlot_Click(object sender, RoutedEventArgs e) { if (_config.Pens.Count <= 1) return; _config.Pens.RemoveAt(_editingSlotIndex); PenConfigPopup.IsOpen = false; ActivatePenSlot(Math.Max(0, _editingSlotIndex - 1)); }

        private void BtnEraser_Click(object sender, RoutedEventArgs e) { if (_activeMode == ActiveMode.Eraser) { OpenEraserPopup(); return; } ActivateEraserMode(); }
        private void BtnEraser_MouseRightButtonUp(object sender, MouseButtonEventArgs e) { ActivateEraserMode(); OpenEraserPopup(); }

        private void ActivateEraserMode()
        {
            _activeMode = ActiveMode.Eraser; _barrelLassoActive = false; ZoomViewport.IsManipulationEnabled = true;
            ClearAllSelections(); ApplyCurrentToolToAllPages(); RebuildPenSlotsBar();
            string modeName = _config.EraserMode switch { EraserKind.ByPoint => IsEn ? "Partial eraser" : "Tẩy từng phần", EraserKind.HighlighterOnly => IsEn ? "Highlighter only" : "Chỉ tẩy bút nhớ", _ => IsEn ? "Stroke eraser" : "Tẩy nguyên nét" };
            StatusLabel.Text = IsEn ? $"🧹 Active: {modeName}" : $"🧹 Đang dùng: {modeName}";
        }

        private void OpenEraserPopup()
        {
            void StyleBtn(Button b, bool active) { b.Background = active ? new SolidColorBrush(Color.FromRgb(37, 99, 235)) : (Brush)Resources["BgSubtle"]; b.Foreground = active ? Brushes.White : (Brush)Resources["FgPrimary"]; }
            StyleBtn(BtnEraseStroke, _config.EraserMode == EraserKind.ByStroke); StyleBtn(BtnErasePoint, _config.EraserMode == EraserKind.ByPoint); StyleBtn(BtnEraseHighlighter, _config.EraserMode == EraserKind.HighlighterOnly);
            EraserConfigPopup.PlacementTarget = BtnEraser;
            EraserConfigPopup.Placement = _config.DockAtBottom ? System.Windows.Controls.Primitives.PlacementMode.Top : System.Windows.Controls.Primitives.PlacementMode.Bottom;
            EraserConfigPopup.IsOpen = true;
        }

        private void SetEraserKind(EraserKind kind) { _config.EraserMode = kind; SaveConfig(); EraserConfigPopup.IsOpen = false; ActivateEraserMode(); }
        private void BtnEraseStroke_Click(object sender, RoutedEventArgs e) => SetEraserKind(EraserKind.ByStroke);
        private void BtnErasePoint_Click(object sender, RoutedEventArgs e) => SetEraserKind(EraserKind.ByPoint);
        private void BtnEraseHighlighter_Click(object sender, RoutedEventArgs e) => SetEraserKind(EraserKind.HighlighterOnly);

        private void BtnShapeSnap_Click(object sender, RoutedEventArgs e) => OpenShapePopup();
        private void BtnShapeSnap_MouseRightButtonUp(object sender, MouseButtonEventArgs e) => OpenShapePopup();

        private void OpenShapePopup()
        {
            void StyleBtn(Button b, bool active) { b.Background = active ? new SolidColorBrush(Color.FromRgb(16, 185, 129)) : (Brush)Resources["BgSubtle"]; b.Foreground = active ? Brushes.White : (Brush)Resources["FgPrimary"]; }
            StyleBtn(BtnShapeOff, _config.ShapeMode == ShapeSnapMode.Off); StyleBtn(BtnShapeCommon, _config.ShapeMode == ShapeSnapMode.CommonOnly); StyleBtn(BtnShapePolygons, _config.ShapeMode == ShapeSnapMode.PolygonsOnly); StyleBtn(BtnShapeAll, _config.ShapeMode == ShapeSnapMode.AllShapes);
            ShapeConfigPopup.PlacementTarget = BtnShapeSnap;
            ShapeConfigPopup.Placement = _config.DockAtBottom ? System.Windows.Controls.Primitives.PlacementMode.Top : System.Windows.Controls.Primitives.PlacementMode.Bottom;
            ShapeConfigPopup.IsOpen = true;
        }

        private void SetShapeSnapMode(ShapeSnapMode mode)
        {
            _config.ShapeMode = mode; SaveConfig(); ShapeConfigPopup.IsOpen = false; RebuildPenSlotsBar();
            StatusLabel.Text = mode switch
            {
                ShapeSnapMode.CommonOnly => IsEn ? "📐 Shape snap: Common shapes" : "📐 Nắn hình: Chỉ hình phổ thông",
                ShapeSnapMode.PolygonsOnly => IsEn ? "⬡ Shape snap: Polygons only" : "⬡ Nắn hình: Chỉ đa giác (Ngũ giác, Lục giác)",
                ShapeSnapMode.AllShapes => IsEn ? "✨ Shape snap: All shapes" : "✨ Nắn hình: Tất cả hình",
                _ => IsEn ? "📐 Shape snap: Off" : "📐 Đã tắt nắn hình"
            };
        }

        private void BtnShapeOff_Click(object sender, RoutedEventArgs e) => SetShapeSnapMode(ShapeSnapMode.Off);
        private void BtnShapeCommon_Click(object sender, RoutedEventArgs e) => SetShapeSnapMode(ShapeSnapMode.CommonOnly);
        private void BtnShapePolygons_Click(object sender, RoutedEventArgs e) => SetShapeSnapMode(ShapeSnapMode.PolygonsOnly);
        private void BtnShapeAll_Click(object sender, RoutedEventArgs e) => SetShapeSnapMode(ShapeSnapMode.AllShapes);

        private void BtnRuler_Click(object sender, RoutedEventArgs e) => ToggleRuler(FloatingRuler.Visibility != Visibility.Visible);

        private void ToggleRuler(bool show)
        {
            FloatingRuler.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            RebuildPenSlotsBar();
            if (show && double.IsNaN(Canvas.GetLeft(FloatingRuler)))
            {
                Canvas.SetLeft(FloatingRuler, Math.Max(40, (OverlayCanvas.ActualWidth - JournalRuler.RulerWidth) * 0.5));
                Canvas.SetTop(FloatingRuler, Math.Max(120, (OverlayCanvas.ActualHeight - JournalRuler.RulerHeight) * 0.45));
            }
        }

        private void BtnSelect_Click(object sender, RoutedEventArgs e) => EnterSelectMode(false);

        private void BtnLaser_Click(object sender, RoutedEventArgs e)
        {
            _activeMode = ActiveMode.Laser; _barrelLassoActive = false; ZoomViewport.IsManipulationEnabled = true;
            ClearAllSelections(); ApplyCurrentToolToAllPages(); RebuildPenSlotsBar();
            StatusLabel.Text = IsEn ? "🔴 Laser pointer active." : "🔴 Đang bật Bút Laser thuyết trình.";
        }

        private void EnterSelectMode(bool fromBarrel) { _activeMode = ActiveMode.Select; _barrelLassoActive = fromBarrel; ZoomViewport.IsManipulationEnabled = false; ApplyCurrentToolToAllPages(); RebuildPenSlotsBar(); }

        // ==================== CHỌN, COPY/PASTE & XOAY TỰ DO 360° ĐỐI TƯỢNG ====================
        private void BtnSelCopy_Click(object sender, RoutedEventArgs e) => CopyCurrentSelection();

        private bool CopyCurrentSelection()
        {
            if (_selectedPage == null) return false;

            var selStrokes = _selectedPage.Canvas.GetSelectedStrokes();
            var selElements = _selectedPage.Canvas.GetSelectedElements();
            if (selStrokes.Count == 0 && selElements.Count == 0) return false;

            _copiedStrokesTemplate = null;
            _copiedElementTemplate = null;

            if (selElements.Count > 0)
            {
                var el = selElements.OfType<FrameworkElement>().FirstOrDefault();
                if (el != null)
                {
                    _copiedElementTemplate = CloneCanvasElement(el);
                    if (_copiedElementTemplate != null)
                    {
                        StatusLabel.Text = IsEn ? "📋 Copied selected object." : "📋 Đã sao chép đối tượng đang chọn.";
                        return true;
                    }
                }
            }

            if (selStrokes.Count > 0)
            {
                var b = selStrokes.GetBounds();
                var normalized = new StrokeCollection();
                foreach (var s in selStrokes)
                {
                    var clone = s.Clone();
                    var m = new Matrix();
                    m.Translate(-b.Left, -b.Top);
                    clone.Transform(m, false);
                    normalized.Add(clone);
                }
                _copiedStrokesTemplate = normalized;
                StatusLabel.Text = IsEn ? "📋 Copied selected strokes." : "📋 Đã sao chép nét vẽ đang chọn.";
                return true;
            }

            return false;
        }

        private bool TryPasteCopiedSelection()
        {
            var pv = ActivePage;
            if (pv == null) return false;

            if (_copiedElementTemplate != null)
            {
                var freshEl = CloneCanvasElement(_copiedElementTemplate);
                if (freshEl != null)
                {
                    PlaceAndSelectElement(freshEl);
                    StatusLabel.Text = IsEn ? "📋 Pasted copied object." : "📋 Đã dán đối tượng đã sao chép.";
                    return true;
                }
            }

            if (_copiedStrokesTemplate != null && _copiedStrokesTemplate.Count > 0)
            {
                var strokes = _copiedStrokesTemplate.Clone();
                var vis = PaperScroll.TranslatePoint(new Point(110, 130), pv.Canvas);
                double dx = Math.Clamp(vis.X, 40, Math.Max(40, pv.Canvas.Width - 180));
                double dy = Math.Clamp(vis.Y, JournalPageView.HeaderHeight + 20, Math.Max(JournalPageView.HeaderHeight + 20, pv.Canvas.Height - 160));
                var m = new Matrix();
                m.Translate(dx, dy);
                strokes.Transform(m, false);

                var entry = new UndoEntry { TargetPage = pv };
                _suppressUndo = true;
                foreach (var s in strokes)
                {
                    pv.Canvas.Strokes.Add(s);
                    entry.AddedStrokes.Add(s);
                }
                _suppressUndo = false;

                _undoStack.Push(entry);
                _redoStack.Clear();
                _isDirty = true;

                if (_activeMode != ActiveMode.Select) _modeBeforeBarrel = _activeMode;
                _autoExitSelectAfterPlacement = true;
                ClearOtherSelections(pv);
                EnterSelectMode(false);
                pv.Canvas.Select(strokes);
                _selectedPage = pv;
                UpdateFloatingSelectionBar();
                ScheduleThumbnailRefresh(pv);
                StatusLabel.Text = IsEn ? "📋 Pasted copied strokes." : "📋 Đã dán nét vẽ đã sao chép.";
                return true;
            }

            return false;
        }

        private void OnPagePreviewMouseDown(JournalPageView pv, MouseButtonEventArgs e)
        {
            if (e.StylusDevice != null) return;
            _downPoint = e.GetPosition(pv.Canvas);
            if (_autoExitSelectAfterPlacement)
            {
                var bounds = pv.Canvas.GetSelectionBounds();
                if (!bounds.IsEmpty) bounds.Inflate(22, 22);
                if (pv != _selectedPage || bounds.IsEmpty || !bounds.Contains(_downPoint))
                { _autoExitSelectAfterPlacement = false; RestorePreviousMode(); }
            }
            if (_config.AllowMouseDraw) BeginHoldSnapTracking(pv, _downPoint, null);
        }

        private void OnPagePreviewMouseUp(JournalPageView pv, MouseButtonEventArgs e)
        {
            if (e.StylusDevice != null) return;
            _holdSnapTimer.Stop();
            var upPt = e.GetPosition(pv.Canvas);
            if (_activeMode != ActiveMode.Select && (upPt - _downPoint).Length < 10)
            {
                if (FindElementAt(pv.Canvas, upPt) is Border tape && JournalPageView.ToggleTapeReveal(tape))
                { e.Handled = true; return; }
            }
            if (_activeMode == ActiveMode.Select) TryTapSelectAsync(pv, upPt, exitIfEmpty: false);
        }

        private void OnPagePreviewStylusDown(JournalPageView pv, StylusDownEventArgs e)
        {
            _downPoint = e.GetPosition(pv.Canvas);
            bool isTouch = e.StylusDevice?.TabletDevice?.Type == TabletDeviceType.Touch;
            bool isStylus = e.StylusDevice?.TabletDevice?.Type == TabletDeviceType.Stylus;
            bool barrelDown = isStylus && JournalInkCanvas.IsBarrelButtonDown(e.StylusDevice);

            if (!barrelDown && (_barrelLassoActive || _autoExitSelectAfterPlacement))
            {
                var bounds = pv.Canvas.GetSelectionBounds();
                if (!bounds.IsEmpty) bounds.Inflate(22, 22);
                if (pv != _selectedPage || bounds.IsEmpty || !bounds.Contains(_downPoint))
                {
                    _barrelLassoActive = false;
                    _autoExitSelectAfterPlacement = false;
                    RestorePreviousMode();
                    if (isTouch) pv.Canvas.EditingMode = InkCanvasEditingMode.None;
                }
            }

            if (isStylus && !barrelDown) BeginHoldSnapTracking(pv, _downPoint, e.GetStylusPoints(pv.Canvas));
        }

        private void OnPagePreviewStylusUp(JournalPageView pv, StylusEventArgs e)
        {
            _holdSnapTimer.Stop();
            if (_activeMode != ActiveMode.Select) return;
            TryTapSelectAsync(pv, e.GetPosition(pv.Canvas), exitIfEmpty: _barrelLassoActive);
        }

        private void TryTapSelectAsync(JournalPageView pv, Point upPt, bool exitIfEmpty)
        {
            if (_activeMode != ActiveMode.Select || (upPt - _downPoint).Length >= 14) return;

            _ = Dispatcher.BeginInvoke(() =>
            {
                if (_activeMode != ActiveMode.Select) return;
                if (pv.Canvas.GetSelectedStrokes().Count == 0 && pv.Canvas.GetSelectedElements().Count == 0)
                {
                    var hitEl = FindElementAt(pv.Canvas, upPt);
                    if (hitEl != null) { ClearOtherSelections(pv); pv.Canvas.Select(new[] { hitEl }); }
                    else
                    {
                        var hitStrokes = pv.Canvas.Strokes.HitTest(upPt, 8);
                        if (hitStrokes.Count > 0) { ClearOtherSelections(pv); pv.Canvas.Select(hitStrokes); }
                    }
                }

                if (pv.Canvas.GetSelectedStrokes().Count > 0 || pv.Canvas.GetSelectedElements().Count > 0) { _selectedPage = pv; UpdateFloatingSelectionBar(); }
                else if (exitIfEmpty) { _barrelLassoActive = false; RestorePreviousMode(); }
            }, DispatcherPriority.Background);
        }

        private static UIElement? FindElementAt(InkCanvas canvas, Point pt)
        {
            for (int i = canvas.Children.Count - 1; i >= 0; i--)
            {
                if (canvas.Children[i] is FrameworkElement fe)
                {
                    double left = double.IsNaN(InkCanvas.GetLeft(fe)) ? 0 : InkCanvas.GetLeft(fe);
                    double top = double.IsNaN(InkCanvas.GetTop(fe)) ? 0 : InkCanvas.GetTop(fe);
                    double w = fe.ActualWidth > 0 ? fe.ActualWidth : fe.Width;
                    double h = fe.ActualHeight > 0 ? fe.ActualHeight : fe.Height;
                    if (new Rect(left, top, w, h).Contains(pt)) return fe;
                }
            }
            return null;
        }

        private void RestorePreviousMode()
        {
            if (_modeBeforeBarrel == ActiveMode.Eraser) ActivateEraserMode();
            else if (_modeBeforeBarrel == ActiveMode.Laser) BtnLaser_Click(this, new RoutedEventArgs());
            else ActivatePenSlot(_config.ActivePenIndex);
        }

        private void OnPageSelectionChanged(JournalPageView pv)
        {
            if (pv.Canvas.GetSelectedStrokes().Count > 0 || pv.Canvas.GetSelectedElements().Count > 0) { ClearOtherSelections(pv); _selectedPage = pv; }
            else if (_selectedPage == pv) _selectedPage = null;
            UpdateFloatingSelectionBar();
        }

        private void UpdateFloatingSelectionBar()
        {
            if (_selectedPage == null) { FloatingSelectionBar.Visibility = Visibility.Collapsed; FreeRotateHandle.Visibility = Visibility.Collapsed; return; }
            var selStrokes = _selectedPage.Canvas.GetSelectedStrokes();
            var selElements = _selectedPage.Canvas.GetSelectedElements();
            if (selStrokes.Count == 0 && selElements.Count == 0) { FloatingSelectionBar.Visibility = Visibility.Collapsed; FreeRotateHandle.Visibility = Visibility.Collapsed; return; }

            var bounds = _selectedPage.Canvas.GetSelectionBounds();
            if (bounds.IsEmpty) { FloatingSelectionBar.Visibility = Visibility.Collapsed; FreeRotateHandle.Visibility = Visibility.Collapsed; return; }

            SelectionColorGroup.Visibility = selStrokes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            BtnSelSaveStamp.Visibility = selStrokes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            BtnSelScan.Visibility = selElements.OfType<Image>().Any() ? Visibility.Visible : Visibility.Collapsed;

            FloatingSelectionBar.Visibility = Visibility.Visible;
            FloatingSelectionBar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double barW = FloatingSelectionBar.DesiredSize.Width, barH = FloatingSelectionBar.DesiredSize.Height;

            var topLeft = _selectedPage.Canvas.TranslatePoint(new Point(bounds.Left, bounds.Top), OverlayCanvas);
            double x = Math.Clamp(topLeft.X, 10, Math.Max(10, OverlayCanvas.ActualWidth - barW - 10));
            double y = topLeft.Y - barH - 42;
            if (y < 60) y = topLeft.Y + (bounds.Height * PageScale.ScaleY) + 14;
            y = Math.Clamp(y, 10, Math.Max(10, OverlayCanvas.ActualHeight - barH - 10));

            Canvas.SetLeft(FloatingSelectionBar, x);
            Canvas.SetTop(FloatingSelectionBar, y);

            if (!_isFreeRotating)
            {
                FreeRotateHandle.Visibility = Visibility.Visible;
                FreeRotateHandle.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double centerX = topLeft.X + (bounds.Width * PageScale.ScaleX) * 0.5;
                Canvas.SetLeft(FreeRotateHandle, Math.Clamp(centerX - FreeRotateHandle.DesiredSize.Width * 0.5, 10, Math.Max(10, OverlayCanvas.ActualWidth - 40)));
                Canvas.SetTop(FreeRotateHandle, Math.Clamp(topLeft.Y - 36, 54, Math.Max(54, OverlayCanvas.ActualHeight - 40)));
            }
        }

        private void BtnSelRotateMenu_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedPage == null) return;
            _updatingUi = true; RotateAngleSlider.Value = 0; _rotSliderLastVal = 0; LblRotateSliderVal.Text = "0°"; _updatingUi = false;
            RotateConfigPopup.PlacementTarget = BtnSelRotateMenu; RotateConfigPopup.IsOpen = true;
        }

        private void RotateAngleSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_updatingUi || !IsLoaded || _selectedPage == null) return;
            double delta = e.NewValue - _rotSliderLastVal; _rotSliderLastVal = e.NewValue;
            LblRotateSliderVal.Text = $"{Math.Round(e.NewValue)}°";
            RotateCurrentSelection(delta, keepCenter: false);
        }

        private void BtnQuickRotate_Click(object sender, RoutedEventArgs e) { if (sender is Button b && b.Tag is string s && double.TryParse(s, out double deg)) RotateCurrentSelection(deg, keepCenter: false); }

        private void BtnRotReset0_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedPage == null) return;
            foreach (var el in _selectedPage.Canvas.GetSelectedElements().OfType<FrameworkElement>()) if (el.RenderTransform is RotateTransform rt) rt.Angle = 0;
            _updatingUi = true; RotateAngleSlider.Value = 0; _rotSliderLastVal = 0; LblRotateSliderVal.Text = "0°"; _updatingUi = false;
            _isDirty = true; ScheduleThumbnailRefresh(_selectedPage);
        }

        private void BeginFreeRotate(Point pointerInCanvas)
        {
            if (_selectedPage == null) return;
            var bounds = _selectedPage.Canvas.GetSelectionBounds(); if (bounds.IsEmpty) return;
            _isFreeRotating = true;
            _rotCenterCanvas = new Point(bounds.Left + bounds.Width * 0.5, bounds.Top + bounds.Height * 0.5);
            _rotStartPointerAngle = Math.Atan2(pointerInCanvas.Y - _rotCenterCanvas.Y, pointerInCanvas.X - _rotCenterCanvas.X) * 180.0 / Math.PI;
            _rotLastAppliedAngle = 0; LblFreeRotateAngle.Text = "0°"; LblFreeRotateAngle.Visibility = Visibility.Visible;
        }

        private void UpdateFreeRotate(Point pointerInCanvas)
        {
            if (!_isFreeRotating || _selectedPage == null) return;
            double curAngle = Math.Atan2(pointerInCanvas.Y - _rotCenterCanvas.Y, pointerInCanvas.X - _rotCenterCanvas.X) * 180.0 / Math.PI;
            double totalDeg = curAngle - _rotStartPointerAngle;
            while (totalDeg > 180) totalDeg -= 360; while (totalDeg < -180) totalDeg += 360;
            foreach (double snap in new[] { -180.0, -135.0, -90.0, -45.0, 0.0, 45.0, 90.0, 135.0, 180.0 })
                if (Math.Abs(totalDeg - snap) < 3.0) { totalDeg = snap; break; }
            double delta = totalDeg - _rotLastAppliedAngle;
            if (Math.Abs(delta) < 0.1) return;
            _rotLastAppliedAngle = totalDeg; LblFreeRotateAngle.Text = $"{Math.Round(totalDeg)}°";
            RotateCurrentSelection(delta, keepCenter: true);
        }

        private void EndFreeRotate() { if (!_isFreeRotating) return; _isFreeRotating = false; LblFreeRotateAngle.Visibility = Visibility.Collapsed; UpdateFloatingSelectionBar(); }

        private void FreeRotateHandle_MouseDown(object sender, MouseButtonEventArgs e) { if (e.StylusDevice?.TabletDevice?.Type == TabletDeviceType.Touch || _selectedPage == null) return; BeginFreeRotate(e.GetPosition(_selectedPage.Canvas)); FreeRotateHandle.CaptureMouse(); e.Handled = true; }
        private void FreeRotateHandle_MouseMove(object sender, MouseEventArgs e) { if (!_isFreeRotating || _selectedPage == null || _rotTouchId != -1) return; UpdateFreeRotate(e.GetPosition(_selectedPage.Canvas)); e.Handled = true; }
        private void FreeRotateHandle_MouseUp(object sender, MouseButtonEventArgs e) { if (!_isFreeRotating || _rotTouchId != -1) return; FreeRotateHandle.ReleaseMouseCapture(); EndFreeRotate(); e.Handled = true; }

        private void FreeRotateHandle_TouchDown(object sender, TouchEventArgs e) { if (_selectedPage == null) return; _rotTouchId = e.TouchDevice.Id; BeginFreeRotate(e.GetTouchPoint(_selectedPage.Canvas).Position); FreeRotateHandle.CaptureTouch(e.TouchDevice); e.Handled = true; }
        private void FreeRotateHandle_TouchMove(object sender, TouchEventArgs e) { if (!_isFreeRotating || _selectedPage == null || e.TouchDevice.Id != _rotTouchId) return; UpdateFreeRotate(e.GetTouchPoint(_selectedPage.Canvas).Position); e.Handled = true; }
        private void FreeRotateHandle_TouchUp(object sender, TouchEventArgs e) { if (!_isFreeRotating || e.TouchDevice.Id != _rotTouchId) return; _rotTouchId = -1; FreeRotateHandle.ReleaseTouchCapture(e.TouchDevice); EndFreeRotate(); e.Handled = true; }

        private void RotateCurrentSelection(double angleDeg, bool keepCenter)
        {
            if (_selectedPage == null) return;
            var bounds = _selectedPage.Canvas.GetSelectionBounds(); if (bounds.IsEmpty) return;
            double cx = keepCenter ? _rotCenterCanvas.X : bounds.Left + bounds.Width * 0.5;
            double cy = keepCenter ? _rotCenterCanvas.Y : bounds.Top + bounds.Height * 0.5;

            var strokes = _selectedPage.Canvas.GetSelectedStrokes();
            if (strokes.Count > 0) { var m = new Matrix(); m.RotateAt(angleDeg, cx, cy); strokes.Transform(m, false); }
            foreach (var el in _selectedPage.Canvas.GetSelectedElements().OfType<FrameworkElement>())
            {
                el.RenderTransformOrigin = new Point(0.5, 0.5);
                if (el.RenderTransform is RotateTransform rt) rt.Angle = (rt.Angle + angleDeg) % 360;
                else el.RenderTransform = new RotateTransform(angleDeg % 360);
            }
            _isDirty = true;
            if (!keepCenter) UpdateFloatingSelectionBar();
            ScheduleThumbnailRefresh(_selectedPage);
        }

        private void BtnSelectionRecolor_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedPage == null || sender is not Button btn || btn.Tag is not string hex) return;
            var newColor = ParseHexColor(hex);
            foreach (var s in _selectedPage.Canvas.GetSelectedStrokes())
                s.DrawingAttributes.Color = Color.FromArgb(s.DrawingAttributes.Color.A, newColor.R, newColor.G, newColor.B);
            _isDirty = true; ScheduleThumbnailRefresh(_selectedPage);
        }

        private void BtnSelDuplicate_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedPage == null) return;
            var pv = _selectedPage; var newStrokes = new StrokeCollection(); var newElements = new List<UIElement>(); var entry = new UndoEntry { TargetPage = pv };
            foreach (var s in pv.Canvas.GetSelectedStrokes()) { var clone = s.Clone(); var m = new Matrix(); m.Translate(24, 24); clone.Transform(m, false); newStrokes.Add(clone); entry.AddedStrokes.Add(clone); }
            foreach (var el in pv.Canvas.GetSelectedElements().ToList())
            {
                var cloneEl = CloneCanvasElement(el);
                if (cloneEl != null) { InkCanvas.SetLeft(cloneEl, InkCanvas.GetLeft(el) + 24); InkCanvas.SetTop(cloneEl, InkCanvas.GetTop(el) + 24); pv.Canvas.Children.Add(cloneEl); newElements.Add(cloneEl); entry.AddedElements.Add(cloneEl); }
            }
            _suppressUndo = true; foreach (var s in newStrokes) pv.Canvas.Strokes.Add(s); _suppressUndo = false;
            if (entry.AddedStrokes.Count > 0 || entry.AddedElements.Count > 0) { _undoStack.Push(entry); _redoStack.Clear(); _isDirty = true; pv.Canvas.Select(newStrokes, newElements); ScheduleThumbnailRefresh(pv); }
        }

        private void BtnSelDelete_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedPage == null) return;
            var pv = _selectedPage; var selStrokes = pv.Canvas.GetSelectedStrokes().ToList(); var selElements = pv.Canvas.GetSelectedElements().ToList();
            if (selStrokes.Count == 0 && selElements.Count == 0) return;
            var entry = new UndoEntry { TargetPage = pv };
            _suppressUndo = true;
            foreach (var s in selStrokes) { pv.Canvas.Strokes.Remove(s); entry.RemovedStrokes.Add(s); }
            foreach (var el in selElements) { pv.Canvas.Children.Remove(el); entry.RemovedElements.Add(el); }
            _suppressUndo = false;
            _undoStack.Push(entry); _redoStack.Clear(); _isDirty = true;
            FloatingSelectionBar.Visibility = Visibility.Collapsed; FreeRotateHandle.Visibility = Visibility.Collapsed;
            ScheduleThumbnailRefresh(pv);
        }

        private void BtnSelScan_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedPage == null) return;
            var img = _selectedPage.Canvas.GetSelectedElements().OfType<Image>().FirstOrDefault();
            if (img == null || img.Source is not BitmapSource src) return;
            using var raw = BitmapSourceToBitmap(src);
            var win = new ScannerWindow(raw) { Owner = this };
            if (win.ShowDialog() == true && win.ResultImage != null) { img.Source = win.ResultImage; _isDirty = true; ScheduleThumbnailRefresh(_selectedPage); StatusLabel.Text = IsEn ? "✨ Document corners aligned & filtered." : "✨ Đã căn 4 góc & lọc lại ảnh đang chọn."; }
        }

        private static UIElement? CloneCanvasElement(UIElement el)
        {
            FrameworkElement? clone = null;
            if (el is Image img && img.Source != null)
            {
                var cloneImg = new Image { Source = img.Source, Width = img.Width, Height = img.Height, Stretch = Stretch.Uniform, IsHitTestVisible = true };
                RenderOptions.SetBitmapScalingMode(cloneImg, BitmapScalingMode.HighQuality);
                clone = cloneImg;
            }
            else if (el is Border b && b.Tag is string tag)
            {
                if (tag.StartsWith("RTF:")) clone = JournalPageView.CreateWordBorder(tag[4..], b.Width, true);
                else if (tag.StartsWith("TXT:")) clone = JournalPageView.CreateTextBorder(tag[4..], b.Width, true);
                else if (tag.StartsWith("TAPE:")) clone = JournalPageView.CreateTapeBorder(b.Width, b.Height, true);
            }
            if (clone != null && el is FrameworkElement srcFe && srcFe.RenderTransform is RotateTransform rt) { clone.RenderTransformOrigin = new Point(0.5, 0.5); clone.RenderTransform = new RotateTransform(rt.Angle); }
            return clone;
        }

        private void StartLaserFade(JournalPageView pv, Stroke laserStroke)
        {
            int step = 0; const int holdSteps = 12, fadeSteps = 18;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            timer.Tick += (_, _) =>
            {
                step++; if (step <= holdSteps) return;
                int f = step - holdSteps;
                if (f >= fadeSteps || !pv.Canvas.Strokes.Contains(laserStroke)) { timer.Stop(); _suppressUndo = true; pv.Canvas.Strokes.Remove(laserStroke); _suppressUndo = false; return; }
                laserStroke.DrawingAttributes.Color = Color.FromArgb((byte)Math.Clamp(255 * (fadeSteps - f) / fadeSteps, 0, 255), 239, 68, 68);
            };
            timer.Start();
        }

        private void OnPageStrokeCollected(JournalPageView pv, InkCanvasStrokeCollectedEventArgs e)
        {
            _holdSnapTimer.Stop();
            if (_holdSnapPreviewStroke != null && _holdSnapPage == pv)
            {
                var snapped = _holdSnapPreviewStroke;
                _holdSnapPreviewStroke = null;
                _holdSnapPoints = null;
                _holdSnapPage = null;

                _suppressUndo = true;
                pv.Canvas.Strokes.Remove(e.Stroke);
                if (!pv.Canvas.Strokes.Contains(snapped)) pv.Canvas.Strokes.Add(snapped);
                _suppressUndo = false;

                if (_undoStack.Count > 0 && _undoStack.Peek().TargetPage == pv && _undoStack.Peek().AddedStrokes.Contains(e.Stroke))
                    _undoStack.Pop();
                var se = new UndoEntry { TargetPage = pv };
                se.AddedStrokes.Add(snapped);
                _undoStack.Push(se);
                _redoStack.Clear();
                _isDirty = true;
                ScheduleThumbnailRefresh(pv);
                return;
            }
            _holdSnapPoints = null;
            _holdSnapPage = null;

            if (_activeMode == ActiveMode.Laser) { StartLaserFade(pv, e.Stroke); return; }

            if (_activeMode == ActiveMode.Eraser && _config.EraserMode == EraserKind.HighlighterOnly)
            {
                var guide = e.Stroke; var bounds = guide.GetBounds(); bounds.Inflate(10, 10);
                var hitH = new List<Stroke>();
                foreach (var s in pv.Canvas.Strokes)
                {
                    if (s == guide || !s.DrawingAttributes.IsHighlighter || !s.GetBounds().IntersectsWith(bounds)) continue;
                    int step = Math.Max(1, guide.StylusPoints.Count / 30);
                    for (int i = 0; i < guide.StylusPoints.Count; i += step) if (s.HitTest((Point)guide.StylusPoints[i], 14)) { hitH.Add(s); break; }
                }
                _suppressUndo = true; pv.Canvas.Strokes.Remove(guide); foreach (var hs in hitH) pv.Canvas.Strokes.Remove(hs); _suppressUndo = false;
                if (hitH.Count > 0) { var entry = new UndoEntry { TargetPage = pv }; entry.RemovedStrokes.AddRange(hitH); _undoStack.Push(entry); _redoStack.Clear(); _isDirty = true; ScheduleThumbnailRefresh(pv); }
                return;
            }

            _isDirty = true; ScheduleThumbnailRefresh(pv);

            if (_config.EnableScratchOut && !(_activeMode == ActiveMode.PenSlot && _config.Pens[_config.ActivePenIndex].Kind == PenKind.Highlighter) && IsStrictScratchOut(e.Stroke))
            {
                var bounds = e.Stroke.GetBounds(); var hitS = new List<Stroke>();
                foreach (var s in pv.Canvas.Strokes)
                {
                    if (s == e.Stroke || !s.GetBounds().IntersectsWith(bounds)) continue;
                    int hits = 0, step = Math.Max(1, e.Stroke.StylusPoints.Count / 25);
                    for (int i = 0; i < e.Stroke.StylusPoints.Count; i += step) if (s.HitTest((Point)e.Stroke.StylusPoints[i], 8) && ++hits >= 2) break;
                    if (hits >= 2) hitS.Add(s);
                }
                if (hitS.Count > 0)
                {
                    _suppressUndo = true;
                    if (_undoStack.Count > 0 && _undoStack.Peek().TargetPage == pv && _undoStack.Peek().AddedStrokes.Contains(e.Stroke)) _undoStack.Pop();
                    pv.Canvas.Strokes.Remove(e.Stroke); foreach (var hs in hitS) pv.Canvas.Strokes.Remove(hs);
                    _suppressUndo = false;
                    var entry = new UndoEntry { TargetPage = pv }; entry.RemovedStrokes.AddRange(hitS); _undoStack.Push(entry); _redoStack.Clear(); ScheduleThumbnailRefresh(pv);
                    return;
                }
            }

            if (FloatingRuler.Visibility == Visibility.Visible && _activeMode == ActiveMode.PenSlot)
            {
                var rulerLine = FloatingRuler.TrySnapStrokeToEdge(e.Stroke, pv.Canvas);
                if (rulerLine != null)
                {
                    _suppressUndo = true; pv.Canvas.Strokes.Remove(e.Stroke); pv.Canvas.Strokes.Add(rulerLine); _suppressUndo = false;
                    var re = new UndoEntry { TargetPage = pv }; re.RemovedStrokes.Add(e.Stroke); re.AddedStrokes.Add(rulerLine); _undoStack.Push(re); _redoStack.Clear(); ScheduleThumbnailRefresh(pv);
                    return;
                }
            }

            if (_config.ShapeMode != ShapeSnapMode.Off && _activeMode == ActiveMode.PenSlot && _config.Pens[_config.ActivePenIndex].Kind != PenKind.Highlighter)
            {
                var snapped = ShapeRecognitionService.TryRecognize(e.Stroke, _config.ShapeMode);
                if (snapped != null)
                {
                    _suppressUndo = true; pv.Canvas.Strokes.Remove(e.Stroke); pv.Canvas.Strokes.Add(snapped); _suppressUndo = false;
                    var se = new UndoEntry { TargetPage = pv }; se.RemovedStrokes.Add(e.Stroke); se.AddedStrokes.Add(snapped); _undoStack.Push(se); _redoStack.Clear(); ScheduleThumbnailRefresh(pv);
                }
            }
        }

        private static bool IsStrictScratchOut(Stroke stroke)
        {
            var pts = stroke.StylusPoints; if (pts.Count < 14) return false;
            var b = stroke.GetBounds(); if (b.Width < 28 || b.Height < 6 || b.Height > 160 || b.Width < b.Height * 0.7) return false;
            int reversals = 0, lastDir = 0; double anchorX = pts[0].X, totalLen = 0;
            for (int i = 1; i < pts.Count; i++)
            {
                double dx = pts[i].X - pts[i - 1].X, dy = pts[i].Y - pts[i - 1].Y; totalLen += Math.Sqrt(dx * dx + dy * dy);
                double delta = pts[i].X - anchorX;
                if (Math.Abs(delta) > 14) { int dir = delta > 0 ? 1 : -1; if (lastDir != 0 && dir != lastDir) reversals++; lastDir = dir; anchorX = pts[i].X; }
            }
            return reversals >= 4 && totalLen >= b.Width * 3.2;
        }

        private void OnPageStrokesChanged(JournalPageView pv, StrokeCollectionChangedEventArgs e)
        {
            if (_suppressUndo || _activeMode == ActiveMode.Laser || (_activeMode == ActiveMode.Eraser && _config.EraserMode == EraserKind.HighlighterOnly)) return;
            var entry = new UndoEntry { TargetPage = pv }; entry.AddedStrokes.AddRange(e.Added); entry.RemovedStrokes.AddRange(e.Removed);
            if (entry.AddedStrokes.Count > 0 || entry.RemovedStrokes.Count > 0)
            {
                _undoStack.Push(entry);
                _redoStack.Clear();
                _isDirty = true;
                ScheduleThumbnailRefresh(pv);
            }
        }

        private void BtnUndo_Click(object sender, RoutedEventArgs e) => DoUndo();
        private void BtnRedo_Click(object sender, RoutedEventArgs e) => DoRedo();

        private void DoUndo()
        {
            if (_undoStack.Count == 0) return;
            var entry = _undoStack.Pop(); if (!_pageViews.Contains(entry.TargetPage)) return;
            var canvas = entry.TargetPage.Canvas;
            _suppressUndo = true;
            foreach (var s in entry.AddedStrokes) canvas.Strokes.Remove(s); foreach (var s in entry.RemovedStrokes) canvas.Strokes.Add(s);
            foreach (var el in entry.AddedElements) canvas.Children.Remove(el); foreach (var el in entry.RemovedElements) canvas.Children.Add(el);
            _suppressUndo = false;
            _redoStack.Push(entry); _isDirty = true; UpdateFloatingSelectionBar(); ScheduleThumbnailRefresh(entry.TargetPage);
        }

        private void DoRedo()
        {
            if (_redoStack.Count == 0) return;
            var entry = _redoStack.Pop(); if (!_pageViews.Contains(entry.TargetPage)) return;
            var canvas = entry.TargetPage.Canvas;
            _suppressUndo = true;
            foreach (var s in entry.RemovedStrokes) canvas.Strokes.Remove(s); foreach (var s in entry.AddedStrokes) canvas.Strokes.Add(s);
            foreach (var el in entry.RemovedElements) canvas.Children.Remove(el); foreach (var el in entry.AddedElements) canvas.Children.Add(el);
            _suppressUndo = false;
            _undoStack.Push(entry); _isDirty = true; UpdateFloatingSelectionBar(); ScheduleThumbnailRefresh(entry.TargetPage);
        }

        // ==================== CUỘN LIÊN TỤC, ZOOM & CHẠM THÔNG MINH ====================
        private void PaperScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (Math.Abs(e.HorizontalChange) > 1 || Math.Abs(e.VerticalChange) > 1)
                UpdateFloatingSelectionBar();

            if (_pageViews.Count == 0 || EditorView.Visibility != Visibility.Visible)
                return;

            if (Math.Abs(e.VerticalChange) > 1 || Math.Abs(e.ViewportHeightChange) > 1)
                ScheduleViewportBackgroundSync();

            if (_pageViews.Count <= 1 || Math.Abs(e.VerticalChange) < 4)
                return;

            double probeY = PaperScroll.ViewportHeight * 0.35;
            for (int i = 0; i < _pageViews.Count; i++)
            {
                var top = _pageViews[i].TranslatePoint(new Point(0, 0), PaperScroll).Y;
                double h = _pageViews[i].ActualHeight * PageScale.ScaleY;
                if (probeY >= top - 20 && probeY <= top + h + 20)
                {
                    if (_currentPageIndex != i)
                    {
                        _currentPageIndex = i;
                        UpdateSidebarHighlight();
                        ScrollSidebarToPage(i);
                        SyncSettingsControls();
                        UpdateEditDocxButtonVisibility();
                        RefreshVisibleThumbnailsByViewport();
                    }
                    break;
                }
            }
        }

        private void ZoomViewport_ManipulationStarting(object sender, ManipulationStartingEventArgs e)
        {
            if (IsInsideInteractiveControl(e.OriginalSource as DependencyObject)) { e.Cancel(); return; }
            e.ManipulationContainer = PaperScroll; e.Mode = ManipulationModes.Translate | ManipulationModes.Scale; e.Handled = true;
        }

        private void ZoomViewport_ManipulationDelta(object sender, ManipulationDeltaEventArgs e)
        {
            PaperScroll.ScrollToHorizontalOffset(PaperScroll.HorizontalOffset - e.DeltaManipulation.Translation.X);
            PaperScroll.ScrollToVerticalOffset(PaperScroll.VerticalOffset - e.DeltaManipulation.Translation.Y);
            if (Math.Abs(e.DeltaManipulation.Scale.X - 1.0) > 0.002) ApplyZoom(PageScale.ScaleX * e.DeltaManipulation.Scale.X, e.ManipulationOrigin);
            e.Handled = true;
        }

        private void ZoomViewport_PreviewTouchDown(object sender, TouchEventArgs e)
        {
            if (_smartTouchId != -1) { _smartTouchId = -1; return; }
            var src = e.OriginalSource as DependencyObject;
            if (FindVisualAncestor<Button>(src) == AddPageFrameCard)
            { _smartTouchId = e.TouchDevice.Id; _smartTouchStart = e.GetTouchPoint(PaperScroll).Position; _smartTouchStartTime = DateTime.UtcNow; _smartTouchOnAddCard = true; _smartTouchPage = null; return; }
            if (IsInsideInteractiveControl(src)) return;
            _smartTouchId = e.TouchDevice.Id; _smartTouchStart = e.GetTouchPoint(PaperScroll).Position; _smartTouchStartTime = DateTime.UtcNow; _smartTouchOnAddCard = false; _smartTouchPage = FindVisualAncestor<JournalPageView>(src);
        }

        private void ZoomViewport_PreviewTouchUp(object sender, TouchEventArgs e)
        {
            if (e.TouchDevice.Id != _smartTouchId) return;
            _smartTouchId = -1;
            var upPos = e.GetTouchPoint(PaperScroll).Position;
            if ((upPos - _smartTouchStart).Length >= 20 || (DateTime.UtcNow - _smartTouchStartTime).TotalMilliseconds >= 450) return;

            if (_smartTouchOnAddCard) { TriggerAddPageSafe(); e.Handled = true; return; }

            if (_smartTouchPage != null && _activeMode != ActiveMode.Select)
            {
                Point canvasPt = e.GetTouchPoint(_smartTouchPage.Canvas).Position;
                var hitEl = FindElementAt(_smartTouchPage.Canvas, canvasPt);
                if (hitEl is Border tape && JournalPageView.ToggleTapeReveal(tape)) { e.Handled = true; return; }
                if (hitEl != null)
                {
                    _modeBeforeBarrel = _activeMode; _autoExitSelectAfterPlacement = true;
                    ClearOtherSelections(_smartTouchPage); EnterSelectMode(fromBarrel: false);
                    _smartTouchPage.Canvas.Select(new[] { hitEl }); _selectedPage = _smartTouchPage;
                    UpdateFloatingSelectionBar(); e.Handled = true;
                }
            }
        }

        private void ZoomViewport_PreviewMouseWheel(object sender, MouseWheelEventArgs e) { if (Keyboard.Modifiers == ModifierKeys.Control) { ApplyZoom(PageScale.ScaleX * (e.Delta > 0 ? 1.12 : 0.89), e.GetPosition(PaperScroll)); e.Handled = true; } }

        private void ApplyZoom(double targetScale, Point origin)
        {
            double oldScale = PageScale.ScaleX, newScale = Math.Clamp(targetScale, 0.4, 3.5);
            if (Math.Abs(newScale - oldScale) < 0.001) return;
            double cx = (PaperScroll.HorizontalOffset + origin.X) / oldScale, cy = (PaperScroll.VerticalOffset + origin.Y) / oldScale;
            PageScale.ScaleX = PageScale.ScaleY = newScale; BtnZoomReset.Content = $"{Math.Round(newScale * 100)}%";
            PaperScroll.UpdateLayout();
            PaperScroll.ScrollToHorizontalOffset(Math.Max(0, cx * newScale - origin.X));
            PaperScroll.ScrollToVerticalOffset(Math.Max(0, cy * newScale - origin.Y));
            UpdateFloatingSelectionBar();
            if (ActivePage != null) _ = ActivePage.ApplyZoomPdfCrispAsync(newScale);
        }

        private void BtnZoomReset_Click(object sender, RoutedEventArgs e)
        {
            PageScale.ScaleX = PageScale.ScaleY = 1.0;
            BtnZoomReset.Content = "100%";
            if (ActivePage != null) _ = ActivePage.ApplyZoomPdfCrispAsync(1.0);
            UpdateFloatingSelectionBar();
        }

        // ==================== CAMERA, QUÉT 4 GÓC, CHỤP MÀN HÌNH & DÁN ====================
        private void BtnCamera_Click(object sender, RoutedEventArgs e)
        {
            if (ActivePage == null) return;
            var win = new ScannerWindow(existingImage: null) { Owner = this };
            if (win.ShowDialog() == true && win.ResultImage != null) InsertImageOnPaper(win.ResultImage, IsEn ? "📷 Camera photo inserted." : "📷 Đã chèn ảnh từ Camera.");
        }

        private void BtnScanFile_Click(object sender, RoutedEventArgs e)
        {
            if (ActivePage == null) return;
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = IsEn ? "Select image to scan" : "Chọn ảnh cần quét / chèn",
                InitialDirectory = GetInitialFileFolder(),
                Filter = "Images (*.jpg;*.jpeg;*.png;*.bmp)|*.jpg;*.jpeg;*.png;*.bmp"
            };
            if (dlg.ShowDialog() != true) return;
            RememberFileFolder(dlg.FileName);
            try { using var raw = new Drawing.Bitmap(dlg.FileName); var win = new ScannerWindow(raw) { Owner = this }; if (win.ShowDialog() == true && win.ResultImage != null) InsertImageOnPaper(win.ResultImage, IsEn ? "📄 Document scanned & inserted." : "📄 Đã căn 4 góc & chèn tài liệu."); }
            catch (Exception ex) { MessageBox.Show((IsEn ? "Error opening image: " : "Lỗi mở ảnh: ") + ex.Message); }
        }

        private async void BtnSnip_Click(object sender, RoutedEventArgs e)
        {
            if (_config.DefaultSnipMode == SnipMode.FullScreen)
                BtnSnipModeFull_Click(sender, e);
            else
                await StartScreenSnipAsync(hideWindow: _config.DefaultSnipMode == SnipMode.HideAndRegion);
        }

        private async void BtnSnipKeepOpen_Click(object sender, RoutedEventArgs e) => await StartScreenSnipAsync(hideWindow: false);

        private async Task StartScreenSnipAsync(bool hideWindow = true)
        {
            if (ActivePage == null) return;
            var prevState = WindowState;
            if (hideWindow)
            {
                Hide();
                await Task.Delay(220);
            }

            BitmapSource? cropped = null;
            try
            {
                var vs = WinForms.SystemInformation.VirtualScreen;
                using var fullBmp = new Drawing.Bitmap(vs.Width, vs.Height, DrawingImaging.PixelFormat.Format32bppArgb);
                using (var g = Drawing.Graphics.FromImage(fullBmp)) g.CopyFromScreen(vs.Left, vs.Top, 0, 0, vs.Size, Drawing.CopyPixelOperation.SourceCopy);
                var dpiSource = PresentationSource.FromVisual(this);
                double dpiX = dpiSource?.CompositionTarget?.TransformToDevice.M11 ?? 1.0, dpiY = dpiSource?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
                var snipWin = new SnipWindow(fullBmp, vs.Left / dpiX, vs.Top / dpiY, vs.Width / dpiX, vs.Height / dpiY);
                if (snipWin.ShowDialog() == true) cropped = snipWin.ResultImage;
            }
            catch (Exception ex) { MessageBox.Show((IsEn ? "Screen snip error: " : "Lỗi chụp màn hình: ") + ex.Message); }
            finally
            {
                if (hideWindow)
                {
                    Show();
                    WindowState = prevState;
                }
                Activate();
            }

            if (cropped != null) InsertImageOnPaper(cropped, IsEn ? "✂️ Screen snip inserted." : "✂️ Đã chèn ảnh chụp màn hình.");
        }

        private void BtnPaste_Click(object sender, RoutedEventArgs e)
        {
            if (!TryPasteCopiedSelection())
                PasteFromClipboard();
        }

        private void PasteFromClipboard()
        {
            if (ActivePage == null) return;
            try
            {
                var img = TryGetClipboardImage();
                if (img != null) { InsertImageOnPaper(img, IsEn ? "📋 Image pasted." : "📋 Đã dán ảnh."); return; }
                if (Clipboard.ContainsData(DataFormats.Rtf) && Clipboard.GetData(DataFormats.Rtf) is string rtf && !string.IsNullOrWhiteSpace(rtf))
                { PlaceAndSelectElement(JournalPageView.CreateWordBorder(rtf, 520, true)); StatusLabel.Text = IsEn ? "📋 Word content pasted." : "📋 Đã dán nội dung từ Word."; return; }
                if (Clipboard.ContainsText())
                {
                    string text = Clipboard.GetText();
                    if (!string.IsNullOrWhiteSpace(text)) { PlaceAndSelectElement(JournalPageView.CreateTextBorder(text, 480, true)); StatusLabel.Text = IsEn ? "📋 Text pasted." : "📋 Đã dán văn bản."; return; }
                }
                StatusLabel.Text = IsEn ? "Clipboard has no image or text." : "Clipboard không có ảnh hoặc chữ để dán.";
            }
            catch (Exception ex) { StatusLabel.Text = "Clipboard error: " + ex.Message; }
        }

        private static BitmapSource? TryGetClipboardImage()
        {
            if (Clipboard.ContainsFileDropList())
            {
                string[] exts = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp" };
                foreach (string? f in Clipboard.GetFileDropList())
                    if (f != null && exts.Contains(Path.GetExtension(f).ToLowerInvariant()) && File.Exists(f))
                    { var bi = new BitmapImage(); bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.UriSource = new Uri(f); bi.EndInit(); bi.Freeze(); return bi; }
            }
            if (Clipboard.ContainsData("PNG") && Clipboard.GetData("PNG") is MemoryStream pngMs)
            { pngMs.Position = 0; var bi = new BitmapImage(); bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.StreamSource = pngMs; bi.EndInit(); bi.Freeze(); return bi; }
            if (WinForms.Clipboard.ContainsImage())
            {
                using var wfImg = WinForms.Clipboard.GetImage();
                if (wfImg != null) { using var ms = new MemoryStream(); wfImg.Save(ms, DrawingImaging.ImageFormat.Png); ms.Position = 0; var bi = new BitmapImage(); bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.StreamSource = ms; bi.EndInit(); bi.Freeze(); return bi; }
            }
            if (Clipboard.ContainsImage()) { try { return Clipboard.GetImage(); } catch { } }
            return null;
        }

        private void InsertImageOnPaper(BitmapSource source, string statusMsg)
        {
            if (ActivePage == null) return;
            double maxW = Math.Min(520, ActivePage.Canvas.Width - 100);
            double scale = source.PixelWidth > maxW ? (maxW / source.PixelWidth) : 1.0;
            var imgEl = new Image { Source = source, Width = Math.Max(100, source.PixelWidth * scale), Height = Math.Max(60, source.PixelHeight * scale), Stretch = Stretch.Uniform, IsHitTestVisible = true };
            RenderOptions.SetBitmapScalingMode(imgEl, BitmapScalingMode.HighQuality);
            PlaceAndSelectElement(imgEl);
            StatusLabel.Text = statusMsg;
        }

        private void PlaceAndSelectElement(UIElement el)
        {
            var pv = ActivePage; if (pv == null) return;
            var vis = PaperScroll.TranslatePoint(new Point(80, 100), pv.Canvas);
            InkCanvas.SetLeft(el, Math.Clamp(vis.X, 32, Math.Max(32, pv.Canvas.Width - 220)));
            InkCanvas.SetTop(el, Math.Clamp(vis.Y, JournalPageView.HeaderHeight + 12, Math.Max(JournalPageView.HeaderHeight + 12, pv.Canvas.Height - 160)));
            pv.Canvas.Children.Add(el);

            var entry = new UndoEntry { TargetPage = pv }; entry.AddedElements.Add(el);
            _undoStack.Push(entry); _redoStack.Clear(); _isDirty = true;

            if (_activeMode != ActiveMode.Select) _modeBeforeBarrel = _activeMode;
            _autoExitSelectAfterPlacement = true; ClearOtherSelections(pv); EnterSelectMode(false);
            pv.Canvas.Select(new[] { el }); _selectedPage = pv;
            UpdateFloatingSelectionBar(); ScheduleThumbnailRefresh(pv);
        }

        // ==================== TIỆN ÍCH & PHÍM TẮT ====================
        private static Color ParseHexColor(string hex) { try { return (Color)ColorConverter.ConvertFromString(hex); } catch { return Color.FromRgb(24, 24, 27); } }

        private static Color HslToRgb(double h, double s, double l)
        {
            h = (h % 360 + 360) % 360;
            double c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs((h / 60.0) % 2 - 1)), m = l - c / 2;
            double r = 0, g = 0, b = 0;
            if (h < 60) { r = c; g = x; } else if (h < 120) { r = x; g = c; } else if (h < 180) { g = c; b = x; }
            else if (h < 240) { g = x; b = c; } else if (h < 300) { r = x; b = c; } else { r = c; b = x; }
            return Color.FromRgb((byte)Math.Clamp((r + m) * 255, 0, 255), (byte)Math.Clamp((g + m) * 255, 0, 255), (byte)Math.Clamp((b + m) * 255, 0, 255));
        }

        private static void RgbToHsl(Color color, out double h, out double s, out double l)
        {
            double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            l = (max + min) / 2.0; double d = max - min;
            if (d == 0) { h = 0; s = 0; return; }
            s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
            if (max == r) h = 60 * (((g - b) / d) % 6); else if (max == g) h = 60 * (((b - r) / d) + 2); else h = 60 * (((r - g) / d) + 4);
            if (h < 0) h += 360;
        }

        private static string CompressCoverImageToBase64(string filePath)
        {
            using var src = new Drawing.Bitmap(filePath);
            double ratio = Math.Min(1.0, 520.0 / Math.Max(src.Width, src.Height));
            int nw = Math.Max(1, (int)Math.Round(src.Width * ratio)), nh = Math.Max(1, (int)Math.Round(src.Height * ratio));
            using var resized = new Drawing.Bitmap(nw, nh, DrawingImaging.PixelFormat.Format24bppRgb);
            using (var g = Drawing.Graphics.FromImage(resized)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.DrawImage(src, 0, 0, nw, nh); }
            var jpegCodec = DrawingImaging.ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == DrawingImaging.ImageFormat.Jpeg.Guid);
            using var encParams = new DrawingImaging.EncoderParameters(1); encParams.Param[0] = new DrawingImaging.EncoderParameter(DrawingImaging.Encoder.Quality, 82L);
            using var ms = new MemoryStream(); resized.Save(ms, jpegCodec, encParams);
            return Convert.ToBase64String(ms.ToArray());
        }

        private static BitmapImage? Base64ToBitmapImage(string? base64)
        {
            if (string.IsNullOrWhiteSpace(base64)) return null;
            try { var bi = new BitmapImage(); using (var ms = new MemoryStream(Convert.FromBase64String(base64))) { bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.StreamSource = ms; bi.EndInit(); bi.Freeze(); } return bi; }
            catch { return null; }
        }

        private static BitmapSource BitmapToBitmapSource(Drawing.Bitmap bmp)
        {
            IntPtr hBitmap = bmp.GetHbitmap();
            try { var src = Imaging.CreateBitmapSourceFromHBitmap(hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()); src.Freeze(); return src; }
            finally { DeleteObject(hBitmap); }
        }

        private static Drawing.Bitmap BitmapSourceToBitmap(BitmapSource src)
        {
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(src));
            using var ms = new MemoryStream(); encoder.Save(ms); ms.Position = 0;
            using var tmp = new Drawing.Bitmap(ms); return new Drawing.Bitmap(tmp);
        }

        private void UpdateSnipButtonToolTip()
        {
            if (BtnSnip == null) return;
            if (IsEn)
            {
                string m = _config.DefaultSnipMode switch
                {
                    SnipMode.OverlayRegion => "Overlay region (Ctrl+Shift+A)",
                    SnipMode.FullScreen    => "Full screen",
                    _                      => "Hide & region (Ctrl+Shift+S)"
                };
                BtnSnip.ToolTip = $"Left-click: snip ({m}) • Right-click: choose mode";
            }
            else
            {
                string m = _config.DefaultSnipMode switch
                {
                    SnipMode.OverlayRegion => "Chụp đè không ẩn (Ctrl+Shift+A)",
                    SnipMode.FullScreen    => "Chụp toàn màn hình",
                    _                      => "Ẩn Journal chụp vùng (Ctrl+Shift+S)"
                };
                BtnSnip.ToolTip = $"Chuột trái: chụp ({m}) • Chuột phải: chọn chế độ";
            }
        }

        private void UpdateSnipPopupUi()
        {
            if (LblSnipModeTitle == null || BtnSnipModeHide == null || BtnSnipModeOverlay == null || BtnSnipModeFull == null) return;

            bool en = IsEn;
            LblSnipModeTitle.Text = en ? "✂️ Screen Snip Mode" : "✂️ Chế độ chụp màn hình";
            BtnSnipModeHide.Content = en ? "👁 Hide Journal & snip region (Ctrl+Shift+S)" : "👁 Ẩn Journal rồi chụp vùng (Ctrl+Shift+S)";
            BtnSnipModeOverlay.Content = en ? "❏ Overlay region (Ctrl+Shift+A)" : "❏ Chụp đè không ẩn (Ctrl+Shift+A)";
            BtnSnipModeFull.Content = en ? "🖥 Full screen immediately" : "🖥 Chụp toàn màn hình ngay";

            void StyleBtn(Button b, bool active)
            {
                b.Background = active ? new SolidColorBrush(Color.FromRgb(37, 99, 235)) : (Brush)Resources["BgSubtle"];
                b.Foreground = active ? Brushes.White : (Brush)Resources["FgPrimary"];
                b.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            }

            StyleBtn(BtnSnipModeHide, _config.DefaultSnipMode == SnipMode.HideAndRegion);
            StyleBtn(BtnSnipModeOverlay, _config.DefaultSnipMode == SnipMode.OverlayRegion);
            StyleBtn(BtnSnipModeFull, _config.DefaultSnipMode == SnipMode.FullScreen);
        }

        private void BtnSnip_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            UpdateSnipPopupUi();
            SnipConfigPopup.PlacementTarget = BtnSnip;
            SnipConfigPopup.IsOpen = true;
            e.Handled = true;
        }

        private async void BtnSnipModeHide_Click(object sender, RoutedEventArgs e)
        {
            _config.DefaultSnipMode = SnipMode.HideAndRegion;
            SaveConfig();
            UpdateSnipButtonToolTip();
            UpdateSnipPopupUi();
            SnipConfigPopup.IsOpen = false;
            await StartScreenSnipAsync(hideWindow: true);
        }

        private async void BtnSnipModeOverlay_Click(object sender, RoutedEventArgs e)
        {
            _config.DefaultSnipMode = SnipMode.OverlayRegion;
            SaveConfig();
            UpdateSnipButtonToolTip();
            UpdateSnipPopupUi();
            SnipConfigPopup.IsOpen = false;
            await StartScreenSnipAsync(hideWindow: false);
        }

        private async void BtnSnipModeFull_Click(object sender, RoutedEventArgs e)
        {
            _config.DefaultSnipMode = SnipMode.FullScreen;
            SaveConfig();
            UpdateSnipButtonToolTip();
            UpdateSnipPopupUi();
            SnipConfigPopup.IsOpen = false;
            if (ActivePage == null) return;

            var prevState = WindowState;
            Hide();
            await Task.Delay(220);
            BitmapSource? shot = null;
            try
            {
                var vs = WinForms.SystemInformation.VirtualScreen;
                using var fullBmp = new Drawing.Bitmap(vs.Width, vs.Height, DrawingImaging.PixelFormat.Format32bppArgb);
                using (var g = Drawing.Graphics.FromImage(fullBmp)) g.CopyFromScreen(vs.Left, vs.Top, 0, 0, vs.Size, Drawing.CopyPixelOperation.SourceCopy);
                shot = BitmapToBitmapSource(fullBmp);
            }
            catch (Exception ex) { MessageBox.Show((IsEn ? "Full screen snip error: " : "Lỗi chụp toàn màn hình: ") + ex.Message); }
            finally { Show(); WindowState = prevState; Activate(); }

            if (shot != null) InsertImageOnPaper(shot, IsEn ? "🖥 Full screen captured." : "🖥 Đã chụp toàn màn hình.");
        }

        private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (EditorView.Visibility != Visibility.Visible || NotebookDialogOverlay.Visibility == Visibility.Visible || InputModalOverlay.Visibility == Visibility.Visible) return;
            if (Keyboard.FocusedElement is TextBox) return;

            if (e.Key == Key.F11) { SetFocusMode(!_isFocusMode); e.Handled = true; }
            else if (e.Key == Key.Escape && _isFocusMode) { SetFocusMode(false); e.Handled = true; }
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.C) { if (CopyCurrentSelection()) e.Handled = true; }
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.V) { if (!TryPasteCopiedSelection()) PasteFromClipboard(); e.Handled = true; }
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Z) { DoUndo(); e.Handled = true; }
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Y) { DoRedo(); e.Handled = true; }
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.B && !_isFocusMode) { ApplySidebarVisibility(PageSidebarBorder.Visibility != Visibility.Visible); e.Handled = true; }
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.S) { SaveCurrentNotebookToDisk(); StatusLabel.Text = IsEn ? "💾 Journal saved." : "💾 Đã lưu sổ tay."; e.Handled = true; }
            else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.S) { e.Handled = true; await StartScreenSnipAsync(hideWindow: true); }
            else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.A) { e.Handled = true; await StartScreenSnipAsync(hideWindow: false); }
            else if (e.Key == Key.Delete && FloatingSelectionBar.Visibility == Visibility.Visible) { BtnSelDelete_Click(this, new RoutedEventArgs()); e.Handled = true; }
        }

        private sealed class SnipWindow : Window
        {
            private readonly Drawing.Bitmap _fullBmp;
            private readonly Canvas _overlay;
            private readonly Shapes.Rectangle _selRect;
            private Point _startPt;
            private bool _dragging;

            public BitmapSource? ResultImage { get; private set; }

            public SnipWindow(Drawing.Bitmap fullBmp, double left, double top, double width, double height)
            {
                _fullBmp = fullBmp;
                WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; Topmost = true; ShowInTaskbar = false;
                Left = left; Top = top; Width = width; Height = height; Cursor = Cursors.Cross;

                var grid = new Grid();
                grid.Children.Add(new Image { Source = BitmapToBitmapSource(fullBmp), Stretch = Stretch.Fill });
                _overlay = new Canvas { Background = new SolidColorBrush(Color.FromArgb(100, 0, 0, 0)) };
                _selRect = new Shapes.Rectangle { Stroke = new SolidColorBrush(Color.FromRgb(56, 189, 248)), StrokeThickness = 2, Fill = new SolidColorBrush(Color.FromArgb(45, 56, 189, 248)), Visibility = Visibility.Collapsed };
                _overlay.Children.Add(_selRect);
                grid.Children.Add(_overlay);
                Content = grid;

                MouseLeftButtonDown += (_, e) => { _dragging = true; _startPt = e.GetPosition(_overlay); Canvas.SetLeft(_selRect, _startPt.X); Canvas.SetTop(_selRect, _startPt.Y); _selRect.Width = _selRect.Height = 0; _selRect.Visibility = Visibility.Visible; CaptureMouse(); };
                MouseMove += (_, e) => { if (!_dragging) return; var cur = e.GetPosition(_overlay); Canvas.SetLeft(_selRect, Math.Min(_startPt.X, cur.X)); Canvas.SetTop(_selRect, Math.Min(_startPt.Y, cur.Y)); _selRect.Width = Math.Abs(cur.X - _startPt.X); _selRect.Height = Math.Abs(cur.Y - _startPt.Y); };
                MouseLeftButtonUp += (_, _) =>
                {
                    if (!_dragging) return;
                    _dragging = false; ReleaseMouseCapture();
                    if (_selRect.Width > 8 && _selRect.Height > 8 && _overlay.ActualWidth > 0 && _overlay.ActualHeight > 0)
                    {
                        double sx = _fullBmp.Width / _overlay.ActualWidth, sy = _fullBmp.Height / _overlay.ActualHeight;
                        int rx = Math.Clamp((int)(Canvas.GetLeft(_selRect) * sx), 0, _fullBmp.Width - 1);
                        int ry = Math.Clamp((int)(Canvas.GetTop(_selRect) * sy), 0, _fullBmp.Height - 1);
                        int rw = Math.Clamp((int)(_selRect.Width * sx), 1, _fullBmp.Width - rx);
                        int rh = Math.Clamp((int)(_selRect.Height * sy), 1, _fullBmp.Height - ry);
                        using var crop = _fullBmp.Clone(new Drawing.Rectangle(rx, ry, rw, rh), _fullBmp.PixelFormat);
                        ResultImage = BitmapToBitmapSource(crop);
                        DialogResult = true;
                    }
                    else DialogResult = false;
                    Close();
                };
                KeyDown += (_, e) => { if (e.Key == Key.Escape) { DialogResult = false; Close(); } };
            }
        }
    }
}
