# ChinphaJournal

Ứng dụng ghi chú viết tay, bảng viết tương tác và quản lý sổ tay kỹ thuật số trên Windows (xây dựng bằng C# & WPF), tối ưu cho cả màn hình cảm ứng/bút stylus lẫn chuột và bàn phím.

A lightweight digital notebook, interactive ink canvas, and study/teaching board for Windows (built with C# & WPF), optimized for both stylus/touch screens and mouse/keyboard workflows.

---

## ✨ Tính năng nổi bật / Key Features

### 🇻🇳 Tiếng Việt
* **Quản lý nhiều sổ tay (`.cjn`):** Tạo sổ tay mới, ghim sổ quan trọng, tùy chỉnh màu gáy hoặc chèn ảnh bìa cá nhân, tìm kiếm và sắp xếp nhanh.
* **Bộ công cụ viết & vẽ linh hoạt:** Tùy chỉnh tối đa 8 ô bút (Mực, Bút chì, Bút nhớ) với dải màu tự chọn; 3 chế độ tẩy (tẩy nguyên nét, tẩy từng phần, chỉ tẩy bút nhớ) và gạch zíc-zắc xóa nhanh.
* **Thước kẻ & Nắn hình thông minh:** Thước chia cm/mm hỗ trợ xoay tự do 360°, nhảy góc nhanh và bám mép kẻ đường thẳng; tự động nhận diện và nắn hình học phổ thông cùng đa giác.
* **Hỗ trợ học tập & giảng dạy:** Chèn hộp văn bản (`T`), băng dán che đáp án chạm để lật mở (`🩹`), lưu chữ ký/mẫu nét vẽ dùng lại (`✍️`), và bút Laser thuyết trình.
* **Nhập & Xuất tài liệu đa năng:** Nhập trực tiếp file **PDF** (làm nền viết từng trang) và **Word (`.docx`)**, chụp vùng màn hình (`Snip`), quét/căn 4 góc tài liệu từ camera hoặc ảnh có sẵn, xuất PDF chuẩn Vector và in ấn.
* **Giao diện thích ứng:** Hỗ trợ Sáng/Tối (Light/Dark Mode), song ngữ Việt – Anh, đổi vị trí thanh bút trên/dưới, chế độ Tập trung (`F11`) và cuộn trang liên tục kèm tab xem trước.

### 🇬🇧 English
* **Multi-Notebook Management (`.cjn`):** Create notebooks, pin favorites, customize spine colors or cover photos, and search/sort effortlessly.
* **Flexible Ink & Pen Slots:** Configure up to 8 pen slots (Ink Pen, Pencil, Highlighter) with a full HSL color picker; 3 eraser modes (by stroke, partial, highlighter-only) plus scratch-out gesture erase.
* **Smart Ruler & Shape Recognition:** On-screen cm/mm ruler with 360° free rotation, quick angle snaps, and edge line-snapping; automatic shape snapping for common shapes and polygons.
* **Study & Presentation Tools:** Insert text boxes (`T`), tap-to-reveal answer mask tapes (`🩹`), reusable saved signatures/stamps (`✍️`), and a fading presentation Laser pointer.
* **Document Import & Export:** Import **PDF** pages as writable backgrounds and **Word (`.docx`)** files, capture screen snips, scan/perspective-crop images or camera photos, export vector PDFs, and print.
* **Adaptive UI:** Light/Dark themes, Vietnamese/English localization, top/bottom floating pen dock, Focus Mode (`F11`), and continuous vertical scrolling with page thumbnails.

---

## ⌨️ Phím tắt / Keyboard Shortcuts

| Phím tắt / Shortcut | Chức năng / Action |
| :--- | :--- |
| `Ctrl + Z` / `Ctrl + Y` | Hoàn tác / Làm lại (`Undo` / `Redo`) |
| `Ctrl + C` / `Ctrl + V` | Sao chép / Dán đối tượng hoặc nét vẽ (`Copy` / `Paste`) |
| `Ctrl + S` | Lưu sổ tay hiện tại (`Save journal`) |
| `Ctrl + B` | Ẩn / Hiện thanh xem trước trang (`Toggle page sidebar`) |
| `Ctrl + Shift + S` | Chụp vùng màn hình chèn vào trang (`Screen snip`) |
| `Ctrl + Scroll` | Thu phóng trang giấy (`Zoom in / out`) |
| `F11` | Bật / Tắt chế độ Tập trung (`Toggle Focus Mode`) |
| `Delete` | Xóa đối tượng / nét vẽ đang chọn (`Delete selection`) |

---

## 🛠️ Yêu cầu hệ thống & Build / Requirements & Build

* **Hệ điều hành / OS:** Windows 10 / Windows 11 (x64)
* **Framework:** .NET Desktop Runtime / SDK (C# WPF)
* **Đóng gói bộ cài / Installer:** Inno Setup (`setup.iss`)

```bash
# Build & Publish (Release)
dotnet publish -c Release -r win-x64 --self-contained false
```
* Đây là sổ tay tôi dựng chủ yếu để phục vụ mục đích cá nhân và tôi không phải coder (Trí tuệ nhân tạo là cộng sự lớn nhất của tôi). Nếu bạn có ý kiến góp ý gì, xin hãy liên hệ tôi (thông tin để trong phần giới thiệu sản phẩm khi bạn mở cài đặt). Xin cảm ơn.
