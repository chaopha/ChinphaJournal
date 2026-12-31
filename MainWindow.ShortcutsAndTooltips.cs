using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ChinphaJournal.Models;

namespace ChinphaJournal
{
    public partial class MainWindow
    {
        private bool _wiredShortcutsAndTooltips = false;

        private static readonly Dictionary<string, string> ViToEnTooltips = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Bật/Tắt Thước kẻ xoay góc"] = "Toggle rotatable ruler (R)",
            ["Thêm hộp gõ chữ (T)"] = "Insert Text Box (T)",
            ["Thêm băng dán che đáp án (chạm để lật mở)"] = "Insert Answer Mask Tape (M)",
            ["Chữ ký & Mẫu nét vẽ đã lưu"] = "Saved Signatures & Stamps",
            ["Bút Laser thuyết trình"] = "Laser Pointer (L)",
            ["Chọn/Kéo thả (hỗ trợ cả ngón tay & bút)"] = "Select / Drag (S)",
            ["Xóa"] = "Delete",
            ["Xoá"] = "Delete",
            ["Chọn đối tượng"] = "Select objects (S)",
            ["Khoanh chọn"] = "Lasso select (S)",
            ["Tẩy"] = "Eraser (E)",
            ["Tẩy nét"] = "Stroke eraser",
            ["Tẩy nguyên nét"] = "Stroke eraser",
            ["Tẩy điểm"] = "Partial eraser",
            ["Tẩy từng phần"] = "Partial eraser",
            ["Nắn hình"] = "Shape snap (G)",
            ["Bút"] = "Pen (P)",
            ["Bút viết"] = "Pen (P)",
            ["Laser"] = "Laser pointer (L)",
            ["Hoàn tác"] = "Undo (Ctrl+Z)",
            ["Làm lại"] = "Redo (Ctrl+Y)",
            ["Nhân bản"] = "Duplicate",
            ["Sao chép"] = "Copy (Ctrl+C)",
            ["Dán"] = "Paste (Ctrl+V)",
            ["Cài đặt"] = "Settings",
            ["Chế độ tập trung"] = "Focus mode (F11)"
        };

        private void WireShortcutsAndTooltips()
        {
            if (_wiredShortcutsAndTooltips) return;
            _wiredShortcutsAndTooltips = true;

            PreviewKeyDown += OnMainWindowPreviewKeyDown;
            Loaded += (_, _) => SyncLocalizedTooltips();
            ContentRendered += (_, _) => SyncLocalizedTooltips();
        }

        private void OnMainWindowPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.IsRepeat) return;
            if (EditorView.Visibility != Visibility.Visible
                || NotebookDialogOverlay.Visibility == Visibility.Visible
                || InputModalOverlay.Visibility == Visibility.Visible
                || SettingsOverlay.Visibility == Visibility.Visible)
                return;

            if (Keyboard.FocusedElement is TextBoxBase or ComboBox)
                return;

            // Ctrl + 0: reset zoom 100%
            if (Keyboard.Modifiers == ModifierKeys.Control && (e.Key == Key.D0 || e.Key == Key.NumPad0))
            {
                BtnZoomReset_Click(this, new RoutedEventArgs());
                e.Handled = true;
                return;
            }

            if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0)
                return;

            // Phim 1-8: chon thu tu khe but
            int slotIndex = -1;
            if (e.Key >= Key.D1 && e.Key <= Key.D9) slotIndex = e.Key - Key.D1;
            else if (e.Key >= Key.NumPad1 && e.Key <= Key.NumPad9) slotIndex = e.Key - Key.NumPad1;

            if (slotIndex >= 0)
            {
                if (slotIndex < _config.Pens.Count)
                {
                    ActivatePenSlot(slotIndex);
                    StatusLabel.Text = IsEn ? $"✒️ Pen slot {slotIndex + 1}." : $"✒️ Bút số {slotIndex + 1}.";
                    SyncLocalizedTooltips();
                }
                e.Handled = true;
                return;
            }

            switch (e.Key)
            {
                case Key.P:
                    ActivatePenSlot(_config.ActivePenIndex);
                    StatusLabel.Text = IsEn
                        ? $"✒️ Pen slot {_config.ActivePenIndex + 1} (P)."
                        : $"✒️ Bút số {_config.ActivePenIndex + 1} (P).";
                    SyncLocalizedTooltips();
                    e.Handled = true;
                    break;

                case Key.E:
                    if (_activeMode == ActiveMode.Eraser)
                    {
                        var nextKind = _config.EraserMode switch
                        {
                            EraserKind.ByStroke => EraserKind.ByPoint,
                            EraserKind.ByPoint => EraserKind.HighlighterOnly,
                            _ => EraserKind.ByStroke
                        };
                        SetEraserKind(nextKind);
                    }
                    else
                    {
                        ActivateEraserMode();
                    }
                    SyncLocalizedTooltips();
                    e.Handled = true;
                    break;

                case Key.G:
                    var nextShape = _config.ShapeMode switch
                    {
                        ShapeSnapMode.Off => ShapeSnapMode.CommonOnly,
                        ShapeSnapMode.CommonOnly => ShapeSnapMode.PolygonsOnly,
                        ShapeSnapMode.PolygonsOnly => ShapeSnapMode.AllShapes,
                        _ => ShapeSnapMode.Off
                    };
                    SetShapeSnapMode(nextShape);
                    SyncLocalizedTooltips();
                    e.Handled = true;
                    break;

                case Key.S:
                    EnterSelectMode(fromBarrel: false);
                    StatusLabel.Text = IsEn ? "✋ Select (S)." : "✋ Chọn đối tượng (S).";
                    SyncLocalizedTooltips();
                    e.Handled = true;
                    break;

                case Key.R:
                    ToggleRuler(FloatingRuler.Visibility != Visibility.Visible);
                    StatusLabel.Text = FloatingRuler.Visibility == Visibility.Visible
                        ? (IsEn ? "📏 Ruler shown (R)." : "📏 Đã bật thước kẻ (R).")
                        : (IsEn ? "📏 Ruler hidden (R)." : "📏 Đã ẩn thước kẻ (R).");
                    SyncLocalizedTooltips();
                    e.Handled = true;
                    break;

                case Key.T:
                    BtnAddText_Click(this, new RoutedEventArgs());
                    e.Handled = true;
                    break;

                case Key.M:
                    BtnAddTape_Click(this, new RoutedEventArgs());
                    e.Handled = true;
                    break;

                case Key.L:
                    BtnLaser_Click(this, new RoutedEventArgs());
                    SyncLocalizedTooltips();
                    e.Handled = true;
                    break;

                case Key.Escape:
                    if (!_isFocusMode)
                    {
                        ClearAllSelections();
                        ActivatePenSlot(_config.ActivePenIndex);
                        StatusLabel.Text = IsEn ? "✒️ Returned to pen." : "✒️ Đã về lại bút.";
                        SyncLocalizedTooltips();
                        e.Handled = true;
                    }
                    break;
            }
        }

        private void ApplyExplicitToolTips()
        {
            bool en = IsEn;

            if (BtnAddPen != null)
                BtnAddPen.ToolTip = en ? "Add pen slot (keys 1-8)" : "Thêm ô bút mới (phím 1-8)";

            if (BtnEraser != null)
                BtnEraser.ToolTip = en
                    ? "Eraser (E) — press E again or right-click to switch mode"
                    : "Tẩy (E) — nhấn E lần nữa hoặc chuột phải để đổi chế độ";

            if (BtnSelect != null)
                BtnSelect.ToolTip = en
                    ? "Select / Drag (S) — supports touch, stylus & right-click lasso"
                    : "Chọn/Kéo thả (S) — hỗ trợ ngón tay, bút & khoanh chuột phải";

            if (BtnShapeSnap != null)
                BtnShapeSnap.ToolTip = en
                    ? "Shape recognition (G) — click or press G to switch mode"
                    : "Nắn hình tự động (G) — bấm hoặc nhấn G để đổi chế độ";

            if (BtnRuler != null)
                BtnRuler.ToolTip = en ? "Toggle rotatable ruler (R)" : "Bật/Tắt thước kẻ xoay góc (R)";

            if (BtnAddText != null)
                BtnAddText.ToolTip = en ? "Insert Text Box (T)" : "Thêm hộp gõ chữ (T)";

            if (BtnAddTape != null)
                BtnAddTape.ToolTip = en
                    ? "Insert Answer Mask Tape (M) — tap to peek"
                    : "Thêm băng dán che đáp án (M) — chạm để lật mở";

            if (BtnStamps != null)
                BtnStamps.ToolTip = en ? "Saved Signatures & Stamps" : "Chữ ký & Mẫu nét vẽ đã lưu";

            if (BtnLaser != null)
                BtnLaser.ToolTip = en ? "Presentation Laser Pointer (L)" : "Bút Laser thuyết trình (L)";

            if (BtnToggleSidebar != null)
                BtnToggleSidebar.ToolTip = en ? "Toggle Page Previews (Ctrl+B)" : "Ẩn/Hiện thanh xem trước trang (Ctrl+B)";

            if (BtnShowSidebarFloating != null)
                BtnShowSidebarFloating.ToolTip = en ? "Show Page Previews (Ctrl+B)" : "Hiện thanh xem trước trang (Ctrl+B)";

            if (BtnZoomReset != null)
                BtnZoomReset.ToolTip = en ? "Reset zoom to 100% (Ctrl+0)" : "Đặt lại thu phóng 100% (Ctrl+0)";

            if (PenSlotsPanel != null)
            {
                for (int i = 0; i < PenSlotsPanel.Children.Count; i++)
                {
                    if (PenSlotsPanel.Children[i] is Button btn)
                    {
                        btn.ToolTip = en
                            ? $"Pen #{i + 1} (Key {i + 1}) — click again or right-click to customize"
                            : $"Bút #{i + 1} (Phím {i + 1}) — bấm lại hoặc chuột phải để tùy chỉnh";
                    }
                }
            }
        }

        private void NormalizeStatusText()
        {
            if (StatusLabel == null) return;
            string txt = StatusLabel.Text ?? string.Empty;
            if (IsEn)
            {
                txt = txt.Replace("Tẩy nguyên nét", "Stroke eraser", StringComparison.OrdinalIgnoreCase)
                         .Replace("Tẩy từng phần", "Partial eraser", StringComparison.OrdinalIgnoreCase)
                         .Replace("Chỉ tẩy bút nhớ", "Highlighter only", StringComparison.OrdinalIgnoreCase)
                         .Replace("Tẩy nét", "Stroke eraser", StringComparison.OrdinalIgnoreCase)
                         .Replace("Tẩy điểm", "Partial eraser", StringComparison.OrdinalIgnoreCase)
                         .Replace("Bút số", "Pen slot", StringComparison.OrdinalIgnoreCase);
                StatusLabel.Text = txt;
            }
        }

        public void SyncLocalizedTooltips()
        {
            ApplyExplicitToolTips();
            var visited = new HashSet<object>();
            WalkAndTranslate(this, visited);
            NormalizeStatusText();
        }

        private void WalkAndTranslate(DependencyObject? root, HashSet<object> visited)
        {
            if (root == null || !visited.Add(root)) return;

            if (root is FrameworkElement fe)
            {
                if (fe.ToolTip is string tip && !string.IsNullOrWhiteSpace(tip))
                {
                    string trimmed = tip.Trim();
                    if (IsEn && ViToEnTooltips.TryGetValue(trimmed, out var enTip))
                    {
                        fe.Tag ??= trimmed;
                        fe.ToolTip = enTip;
                    }
                    else if (!IsEn && fe.Tag is string originalVi && ViToEnTooltips.ContainsKey(originalVi))
                    {
                        fe.ToolTip = originalVi;
                    }
                }
                if (fe.ContextMenu != null) WalkAndTranslate(fe.ContextMenu, visited);
                if (fe is Popup popup && popup.Child != null) WalkAndTranslate(popup.Child, visited);
            }

            int visualCount = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < visualCount; i++)
                WalkAndTranslate(VisualTreeHelper.GetChild(root, i), visited);
        }
    }
}