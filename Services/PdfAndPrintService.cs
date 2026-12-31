using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Printing;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ChinphaJournal.Controls;
using ChinphaJournal.Models;
using Drawing = System.Drawing;
using DrawingImaging = System.Drawing.Imaging;

namespace ChinphaJournal.Services
{
    public static class PdfAndPrintService
    {
        private const double MmToDip = 96.0 / 25.4;
        private const double DipToPt = 72.0 / 96.0;

        private sealed class PdfImageResource
        {
            public required string Name { get; init; }
            public required byte[] JpegBytes { get; init; }
            public int Width { get; init; }
            public int Height { get; init; }
        }

        private sealed class PdfVectorPageBuild
        {
            public double PtW { get; init; }
            public double PtH { get; init; }
            public string ContentStream { get; set; } = string.Empty;
            public List<PdfImageResource> Images { get; } = new();
            public Dictionary<byte, string> AlphaExtGStates { get; } = new();
        }

        public static void ExportJournalPagesToPdf(List<JournalPageView> pageViews, string outputPath)
        {
            if (pageViews.Count == 0) return;

            var jpegCodec = DrawingImaging.ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == DrawingImaging.ImageFormat.Jpeg.Guid);
            using var encParams = new DrawingImaging.EncoderParameters(1);
            encParams.Param[0] = new DrawingImaging.EncoderParameter(DrawingImaging.Encoder.Quality, 92L);

            var builtPages = new List<PdfVectorPageBuild>();

            foreach (var pv in pageViews)
            {
                pv.CommitTitleEdit();
                var (w, h) = pv.Data.GetDimensions();

                // Quy đổi chuẩn 1 DIP (96 DPI) = 0.75 pt (72 DPI) -> A4, A3, B5, A5 giữ đúng kích thước mm thật
                double scale = DipToPt;
                double ptW = w * scale;
                double ptH = h * scale;

                var build = new PdfVectorPageBuild { PtW = ptW, PtH = ptH };
                var sb = new StringBuilder();
                int imgCounter = 0;

                string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
                string RGB(Color c) => string.Create(CultureInfo.InvariantCulture, $"{c.R / 255.0:0.###} {c.G / 255.0:0.###} {c.B / 255.0:0.###}");
                double ToPdfY(double wpfY) => ptH - (wpfY * scale);

                string EnsureAlphaState(byte alpha)
                {
                    if (!build.AlphaExtGStates.TryGetValue(alpha, out var gsName))
                    {
                        gsName = $"/GS{build.AlphaExtGStates.Count + 1}";
                        build.AlphaExtGStates[alpha] = gsName;
                    }
                    return gsName;
                }

                void AppendImageDraw(string imName, double dx, double dy, double dw, double dh, double rotDeg)
                {
                    if (Math.Abs(rotDeg) > 0.01)
                    {
                        double cx = dx + dw * 0.5;
                        double cy = dy + dh * 0.5;
                        double rad = -rotDeg * Math.PI / 180.0;
                        double cos = Math.Cos(rad), sin = Math.Sin(rad);
                        sb.AppendLine($"q\n1 0 0 1 {F(cx)} {F(cy)} cm\n{F(cos)} {F(sin)} {F(-sin)} {F(cos)} 0 0 cm\n{F(dw)} 0 0 {F(dh)} {F(-dw * 0.5)} {F(-dh * 0.5)} cm\n{imName} Do\nQ");
                    }
                    else
                    {
                        sb.AppendLine($"q\n{F(dw)} 0 0 {F(dh)} {F(dx)} {F(dy)} cm\n{imName} Do\nQ");
                    }
                }

                // 1. Nền giấy & dòng kẻ Vector chuẩn mm (khớp 100% với JournalPageView)
                bool hasPdfBg = !string.IsNullOrWhiteSpace(pv.Data.BackgroundImageBase64);
                Color bgColor = hasPdfBg
                    ? Colors.White
                    : pv.Data.Tint switch
                    {
                        PaperTint.Cream => Color.FromRgb(253, 249, 236),
                        PaperTint.DarkBoard => Color.FromRgb(28, 30, 36),
                        _ => Colors.White
                    };

                sb.AppendLine($"{RGB(bgColor)} rg");
                sb.AppendLine($"0 0 {F(ptW)} {F(ptH)} re f");

                if (hasPdfBg)
                {
                    try
                    {
                        byte[] rawBytes = Convert.FromBase64String(pv.Data.BackgroundImageBase64!);
                        using var msIn = new MemoryStream(rawBytes);
                        using var bmp = new Drawing.Bitmap(msIn);
                        using var msJpg = new MemoryStream();
                        bmp.Save(msJpg, jpegCodec, encParams);

                        double ratio = Math.Min(ptW / Math.Max(1, bmp.Width), ptH / Math.Max(1, bmp.Height));
                        double dw = bmp.Width * ratio;
                        double dh = bmp.Height * ratio;
                        double dx = (ptW - dw) * 0.5;
                        double dy = (ptH - dh) * 0.5;

                        string imName = $"/Im{imgCounter++}";
                        build.Images.Add(new PdfImageResource
                        {
                            Name = imName,
                            JpegBytes = msJpg.ToArray(),
                            Width = bmp.Width,
                            Height = bmp.Height
                        });
                        AppendImageDraw(imName, dx, dy, dw, dh, 0);
                    }
                    catch { }
                }
                else
                {
                    double headerH = JournalPageView.HeaderHeight;
                    double bodyH = Math.Max(100, h - headerH);
                    Color headerLineColor = pv.Data.Tint == PaperTint.DarkBoard ? Color.FromRgb(64, 68, 82) : Color.FromRgb(220, 228, 238);
                    Color gridColor = pv.Data.Tint == PaperTint.DarkBoard ? Color.FromRgb(56, 60, 72) : Color.FromRgb(210, 224, 238);

                    // Đường gạch chân Header
                    sb.AppendLine($"{RGB(headerLineColor)} RG {F(1.0 * scale)} w");
                    sb.AppendLine($"0 {F(ToPdfY(headerH))} m {F(ptW)} {F(ToPdfY(headerH))} l S");

                    if (pv.Data.Template == PaperTemplate.Cornell)
                    {
                        double step = 8.0 * MmToDip;
                        double marginX = Math.Min(55.0 * MmToDip, w * 0.28);
                        double summaryTop = headerH + Math.Max(step * 4, bodyH - 35.0 * MmToDip);

                        sb.AppendLine($"{RGB(gridColor)} RG {F(0.9 * scale)} w");
                        for (double y = headerH + step; y < summaryTop; y += step)
                            sb.AppendLine($"0 {F(ToPdfY(y))} m {F(ptW)} {F(ToPdfY(y))} l S");

                        sb.AppendLine($"{RGB(Color.FromRgb(239, 128, 128))} RG {F(1.4 * scale)} w");
                        sb.AppendLine($"{F(marginX * scale)} {F(ToPdfY(headerH))} m {F(marginX * scale)} {F(ToPdfY(summaryTop))} l S");
                        sb.AppendLine($"0 {F(ToPdfY(summaryTop))} m {F(ptW)} {F(ToPdfY(summaryTop))} l S");
                    }
                    else if (pv.Data.Template != PaperTemplate.Blank)
                    {
                        double stepMm = pv.Data.Template switch
                        {
                            PaperTemplate.RuledNarrow => 7.0,
                            PaperTemplate.RuledMedium => 8.0,
                            PaperTemplate.RuledWide   => 10.0,
                            PaperTemplate.Grid or PaperTemplate.Dotted => 5.0,
                            PaperTemplate.GridLarge   => 7.0,
                            _ => 8.0
                        };
                        double step = stepMm * MmToDip;

                        if (pv.Data.Template is PaperTemplate.RuledNarrow or PaperTemplate.RuledMedium or PaperTemplate.RuledWide)
                        {
                            sb.AppendLine($"{RGB(gridColor)} RG {F(0.9 * scale)} w");
                            for (double y = headerH + step; y < h; y += step)
                                sb.AppendLine($"0 {F(ToPdfY(y))} m {F(ptW)} {F(ToPdfY(y))} l S");
                        }
                        else if (pv.Data.Template is PaperTemplate.Grid or PaperTemplate.GridLarge)
                        {
                            sb.AppendLine($"{RGB(gridColor)} RG {F(0.9 * scale)} w");
                            for (double y = headerH + step; y < h; y += step)
                                sb.AppendLine($"0 {F(ToPdfY(y))} m {F(ptW)} {F(ToPdfY(y))} l S");
                            for (double x = step; x < w; x += step)
                                sb.AppendLine($"{F(x * scale)} {F(ToPdfY(headerH))} m {F(x * scale)} 0 l S");
                        }
                        else if (pv.Data.Template == PaperTemplate.Dotted)
                        {
                            sb.AppendLine($"{RGB(gridColor)} rg");
                            double r = 1.3 * scale;
                            for (double y = headerH + step * 0.5; y < h; y += step)
                                for (double x = step * 0.5; x < w; x += step)
                                    sb.AppendLine($"{F(x * scale - r)} {F(ToPdfY(y) - r)} {F(r * 2)} {F(r * 2)} re f");
                        }
                    }

                    // Tiêu đề trang (nếu người dùng có gõ bằng bàn phím)
                    if (!string.IsNullOrWhiteSpace(pv.Data.PageTitle))
                    {
                        double titleW = Math.Max(120, w - 120);
                        double titleH = Math.Max(32, headerH - 16);
                        var tb = new TextBlock
                        {
                            Text = pv.Data.PageTitle,
                            FontSize = 20,
                            FontWeight = FontWeights.Bold,
                            Foreground = new SolidColorBrush(pv.Data.Tint == PaperTint.DarkBoard ? Color.FromRgb(244, 244, 245) : Color.FromRgb(17, 24, 39)),
                            Background = new SolidColorBrush(bgColor),
                            VerticalAlignment = VerticalAlignment.Center,
                            TextTrimming = TextTrimming.CharacterEllipsis,
                            Width = titleW,
                            Height = titleH
                        };
                        var titleBmp = RenderFrameworkElementToBitmap(tb, titleW, titleH, 2.0, bgColor);
                        if (titleBmp != null)
                        {
                            using (titleBmp)
                            {
                                using var msJpg = new MemoryStream();
                                titleBmp.Save(msJpg, jpegCodec, encParams);
                                string imName = $"/Im{imgCounter++}";
                                build.Images.Add(new PdfImageResource
                                {
                                    Name = imName,
                                    JpegBytes = msJpg.ToArray(),
                                    Width = titleBmp.Width,
                                    Height = titleBmp.Height
                                });
                                AppendImageDraw(imName, 24 * scale, ptH - (14 + titleH) * scale, titleW * scale, titleH * scale, 0);
                            }
                        }
                    }
                }

                // 2. Các phần tử chèn trên trang (Ảnh, Hộp văn bản, Băng che đáp án)
                foreach (UIElement child in pv.Canvas.Children)
                {
                    if (child is not FrameworkElement fe) continue;
                    double left = double.IsNaN(InkCanvas.GetLeft(fe)) ? 0 : InkCanvas.GetLeft(fe);
                    double top = double.IsNaN(InkCanvas.GetTop(fe)) ? 0 : InkCanvas.GetTop(fe);
                    double elW = fe.ActualWidth > 0 ? fe.ActualWidth : (double.IsNaN(fe.Width) ? 100 : fe.Width);
                    double elH = fe.ActualHeight > 0 ? fe.ActualHeight : (double.IsNaN(fe.Height) ? 40 : fe.Height);
                    double rot = (fe.RenderTransform is RotateTransform rt) ? rt.Angle : 0;

                    double dw = elW * scale;
                    double dh = elH * scale;
                    double dx = left * scale;
                    double dy = ptH - (top + elH) * scale;

                    if (fe is Image img && img.Source is BitmapSource bs)
                    {
                        using var bmp = BitmapSourceToOpaqueBitmap(bs, bgColor);
                        using var msJpg = new MemoryStream();
                        bmp.Save(msJpg, jpegCodec, encParams);

                        string imName = $"/Im{imgCounter++}";
                        build.Images.Add(new PdfImageResource
                        {
                            Name = imName,
                            JpegBytes = msJpg.ToArray(),
                            Width = bmp.Width,
                            Height = bmp.Height
                        });
                        AppendImageDraw(imName, dx, dy, dw, dh, rot);
                    }
                    else if (fe is Border b && b.Tag is string tag)
                    {
                        if (tag == "TAPE:HIDDEN")
                        {
                            sb.AppendLine("q");
                            if (Math.Abs(rot) > 0.01)
                            {
                                double cx = dx + dw * 0.5, cy = dy + dh * 0.5;
                                double rad = -rot * Math.PI / 180.0;
                                double cos = Math.Cos(rad), sin = Math.Sin(rad);
                                sb.AppendLine($"1 0 0 1 {F(cx)} {F(cy)} cm");
                                sb.AppendLine($"{F(cos)} {F(sin)} {F(-sin)} {F(cos)} 0 0 cm");
                                sb.AppendLine($"{RGB(Color.FromRgb(251, 191, 36))} rg");
                                sb.AppendLine($"{RGB(Color.FromRgb(217, 119, 6))} RG {F(1.5 * scale)} w");
                                sb.AppendLine($"{F(-dw * 0.5)} {F(-dh * 0.5)} {F(dw)} {F(dh)} re B");
                            }
                            else
                            {
                                sb.AppendLine($"{RGB(Color.FromRgb(251, 191, 36))} rg");
                                sb.AppendLine($"{RGB(Color.FromRgb(217, 119, 6))} RG {F(1.5 * scale)} w");
                                sb.AppendLine($"{F(dx)} {F(dy)} {F(dw)} {F(dh)} re B");
                            }
                            sb.AppendLine("Q");
                        }
                        else if (tag.StartsWith("TXT:") || tag.StartsWith("RTF:"))
                        {
                            var boxBmp = RenderFrameworkElementToBitmap(fe, elW, elH, 2.0, bgColor);
                            if (boxBmp != null)
                            {
                                using (boxBmp)
                                {
                                    using var msJpg = new MemoryStream();
                                    boxBmp.Save(msJpg, jpegCodec, encParams);
                                    string imName = $"/Im{imgCounter++}";
                                    build.Images.Add(new PdfImageResource
                                    {
                                        Name = imName,
                                        JpegBytes = msJpg.ToArray(),
                                        Width = boxBmp.Width,
                                        Height = boxBmp.Height
                                    });
                                    AppendImageDraw(imName, dx, dy, dw, dh, rot);
                                }
                            }
                        }
                    }
                }

                // 3. Toàn bộ nét viết tay InkCanvas -> VECTOR PATH THẬT (zoom không bao giờ vỡ hạt)
                foreach (var stroke in pv.Canvas.Strokes)
                {
                    StylusPointCollection pts = stroke.DrawingAttributes.FitToCurve
                        ? stroke.GetBezierStylusPoints()
                        : stroke.StylusPoints;

                    if (pts.Count == 0) continue;

                    Color c = stroke.DrawingAttributes.Color;
                    bool isHigh = stroke.DrawingAttributes.IsHighlighter;
                    double rawThick = isHigh
                        ? Math.Max(stroke.DrawingAttributes.Width, stroke.DrawingAttributes.Height)
                        : (stroke.DrawingAttributes.Width + stroke.DrawingAttributes.Height) * 0.5;
                    double pdfThick = Math.Max(0.4, rawThick * scale);

                    sb.AppendLine("q");
                    sb.AppendLine(isHigh ? "0 J 1 j" : "1 J 1 j"); // Bút nhớ đầu vuông, bút mực/chì đầu tròn
                    if (c.A < 255)
                    {
                        string gs = EnsureAlphaState(c.A);
                        sb.AppendLine($"{gs} gs");
                    }

                    sb.AppendLine($"{RGB(c)} RG {F(pdfThick)} w");

                    Point p0 = pts[0].ToPoint();
                    sb.AppendLine($"{F(p0.X * scale)} {F(ToPdfY(p0.Y))} m");

                    if (pts.Count == 1)
                    {
                        sb.AppendLine($"{F(p0.X * scale + 0.05)} {F(ToPdfY(p0.Y))} l");
                    }
                    else
                    {
                        for (int k = 1; k < pts.Count; k++)
                        {
                            Point pk = pts[k].ToPoint();
                            sb.AppendLine($"{F(pk.X * scale)} {F(ToPdfY(pk.Y))} l");
                        }
                    }
                    sb.AppendLine("S\nQ");
                }

                build.ContentStream = sb.ToString();
                builtPages.Add(build);
            }

            WriteVectorPdfFile(builtPages, outputPath);
        }

        private static byte[] CompressFlate(byte[] raw)
        {
            using var ms = new MemoryStream();
            using (var zs = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                zs.Write(raw, 0, raw.Length);
            return ms.ToArray();
        }

        private static void WriteVectorPdfFile(List<PdfVectorPageBuild> pages, string outputPath)
        {
            int nextObjId = 3;
            var pageObjIds = new int[pages.Count];
            var contentObjIds = new int[pages.Count];
            var pageImgObjIds = new List<int>[pages.Count];
            var pageGsObjIds = new Dictionary<byte, int>[pages.Count];

            for (int i = 0; i < pages.Count; i++)
            {
                pageObjIds[i] = nextObjId++;
                contentObjIds[i] = nextObjId++;
                pageImgObjIds[i] = new List<int>();
                foreach (var _ in pages[i].Images)
                    pageImgObjIds[i].Add(nextObjId++);

                pageGsObjIds[i] = new Dictionary<byte, int>();
                foreach (var kv in pages[i].AlphaExtGStates)
                    pageGsObjIds[i][kv.Key] = nextObjId++;
            }

            int totalObjs = nextObjId - 1;
            var offsets = new long[totalObjs + 1];

            using var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write);
            void WriteAscii(string s) { var b = Encoding.ASCII.GetBytes(s); fs.Write(b, 0, b.Length); }

            WriteAscii("%PDF-1.4\n");
            fs.Write(new byte[] { 0x25, 0xE2, 0xE3, 0xCF, 0xD3, 0x0A });

            offsets[1] = fs.Position;
            WriteAscii("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");

            offsets[2] = fs.Position;
            string kids = string.Join(" ", pageObjIds.Select(id => $"{id} 0 R"));
            WriteAscii($"2 0 obj\n<< /Type /Pages /Kids [{kids}] /Count {pages.Count} >>\nendobj\n");

            for (int i = 0; i < pages.Count; i++)
            {
                var p = pages[i];
                var resBuilder = new StringBuilder("<< ");

                if (p.Images.Count > 0)
                {
                    resBuilder.Append("/XObject << ");
                    for (int j = 0; j < p.Images.Count; j++)
                        resBuilder.Append($"{p.Images[j].Name} {pageImgObjIds[i][j]} 0 R ");
                    resBuilder.Append(">> ");
                }

                if (p.AlphaExtGStates.Count > 0)
                {
                    resBuilder.Append("/ExtGState << ");
                    foreach (var kv in p.AlphaExtGStates)
                        resBuilder.Append($"{kv.Value} {pageGsObjIds[i][kv.Key]} 0 R ");
                    resBuilder.Append(">> ");
                }

                resBuilder.Append(">>");

                offsets[pageObjIds[i]] = fs.Position;
                WriteAscii(string.Create(CultureInfo.InvariantCulture,
                    $"{pageObjIds[i]} 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {p.PtW:F2} {p.PtH:F2}] /Resources {resBuilder} /Contents {contentObjIds[i]} 0 R >>\nendobj\n"));

                byte[] cmdBytes = CompressFlate(Encoding.ASCII.GetBytes(p.ContentStream));
                offsets[contentObjIds[i]] = fs.Position;
                WriteAscii($"{contentObjIds[i]} 0 obj\n<< /Filter /FlateDecode /Length {cmdBytes.Length} >>\nstream\n");
                fs.Write(cmdBytes, 0, cmdBytes.Length);
                WriteAscii("\nendstream\nendobj\n");

                for (int j = 0; j < p.Images.Count; j++)
                {
                    var im = p.Images[j];
                    int imObjId = pageImgObjIds[i][j];
                    offsets[imObjId] = fs.Position;
                    WriteAscii($"{imObjId} 0 obj\n<< /Type /XObject /Subtype /Image /Width {im.Width} /Height {im.Height} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {im.JpegBytes.Length} >>\nstream\n");
                    fs.Write(im.JpegBytes, 0, im.JpegBytes.Length);
                    WriteAscii("\nendstream\nendobj\n");
                }

                foreach (var kv in p.AlphaExtGStates)
                {
                    int gsObjId = pageGsObjIds[i][kv.Key];
                    double ca = Math.Clamp(kv.Key / 255.0, 0.0, 1.0);
                    offsets[gsObjId] = fs.Position;
                    WriteAscii(string.Create(CultureInfo.InvariantCulture,
                        $"{gsObjId} 0 obj\n<< /Type /ExtGState /CA {ca:0.###} /ca {ca:0.###} >>\nendobj\n"));
                }
            }

            long xrefPos = fs.Position;
            WriteAscii($"xref\n0 {totalObjs + 1}\n0000000000 65535 f \n");
            for (int id = 1; id <= totalObjs; id++)
                WriteAscii($"{offsets[id]:D10} 00000 n \n");
            WriteAscii($"trailer\n<< /Size {totalObjs + 1} /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n");
        }

        private static Drawing.Bitmap BitmapSourceToOpaqueBitmap(BitmapSource src, Color? fallbackBg = null)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(src));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            ms.Position = 0;
            using var raw = new Drawing.Bitmap(ms);
            var opaque = new Drawing.Bitmap(raw.Width, raw.Height, DrawingImaging.PixelFormat.Format24bppRgb);
            using (var g = Drawing.Graphics.FromImage(opaque))
            {
                var bg = fallbackBg ?? Colors.White;
                g.Clear(Drawing.Color.FromArgb(bg.R, bg.G, bg.B));
                g.DrawImage(raw, 0, 0, raw.Width, raw.Height);
            }
            return opaque;
        }

        private static Drawing.Bitmap? RenderFrameworkElementToBitmap(FrameworkElement fe, double w, double h, double scaleFactor, Color? fallbackBg = null)
        {
            try
            {
                if (fe.ActualWidth <= 0 || fe.ActualHeight <= 0)
                {
                    var sz = new Size(w, h);
                    fe.Measure(sz);
                    fe.Arrange(new Rect(sz));
                    fe.UpdateLayout();
                }

                int pxW = Math.Max(1, (int)Math.Round(w * scaleFactor));
                int pxH = Math.Max(1, (int)Math.Round(h * scaleFactor));
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    var vb = new VisualBrush(fe) { Stretch = Stretch.Fill };
                    dc.DrawRectangle(vb, null, new Rect(0, 0, w, h));
                }
                var rtb = new RenderTargetBitmap(pxW, pxH, 96.0 * scaleFactor, 96.0 * scaleFactor, PixelFormats.Pbgra32);
                rtb.Render(dv);
                rtb.Freeze();
                return BitmapSourceToOpaqueBitmap(rtb, fallbackBg);
            }
            catch { return null; }
        }

        public static void ExportBitmapsToPdf(List<Drawing.Bitmap> pages, string outputPath)
        {
            if (pages.Count == 0) return;

            var jpegCodec = DrawingImaging.ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == DrawingImaging.ImageFormat.Jpeg.Guid);
            using var encParams = new DrawingImaging.EncoderParameters(1);
            encParams.Param[0] = new DrawingImaging.EncoderParameter(DrawingImaging.Encoder.Quality, 90L);

            var pageJpegs = new List<(byte[] bytes, int w, int h)>();
            foreach (var bmp in pages)
            {
                using var ms = new MemoryStream();
                bmp.Save(ms, jpegCodec, encParams);
                pageJpegs.Add((ms.ToArray(), bmp.Width, bmp.Height));
            }

            int totalObjs = 2 + pageJpegs.Count * 3;
            var offsets = new long[totalObjs + 1];

            using var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write);
            void WriteAscii(string s) { var b = Encoding.ASCII.GetBytes(s); fs.Write(b, 0, b.Length); }

            WriteAscii("%PDF-1.4\n");
            fs.Write(new byte[] { 0x25, 0xE2, 0xE3, 0xCF, 0xD3, 0x0A });

            offsets[1] = fs.Position;
            WriteAscii("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");

            offsets[2] = fs.Position;
            var kids = string.Join(" ", Enumerable.Range(0, pageJpegs.Count).Select(i => $"{3 + i * 3} 0 R"));
            WriteAscii($"2 0 obj\n<< /Type /Pages /Kids [{kids}] /Count {pageJpegs.Count} >>\nendobj\n");

            for (int i = 0; i < pageJpegs.Count; i++)
            {
                int pageObj = 3 + i * 3, imgObj = 4 + i * 3, contentObj = 5 + i * 3;
                var (jpegBytes, pxW, pxH) = pageJpegs[i];
                double ptW = pxW >= pxH ? 841.89 : 595.28;
                double ptH = ptW * pxH / Math.Max(1, pxW);

                offsets[pageObj] = fs.Position;
                WriteAscii(string.Create(CultureInfo.InvariantCulture,
                    $"{pageObj} 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {ptW:F2} {ptH:F2}] /Resources << /XObject << /Im0 {imgObj} 0 R >> >> /Contents {contentObj} 0 R >>\nendobj\n"));

                offsets[imgObj] = fs.Position;
                WriteAscii($"{imgObj} 0 obj\n<< /Type /XObject /Subtype /Image /Width {pxW} /Height {pxH} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {jpegBytes.Length} >>\nstream\n");
                fs.Write(jpegBytes, 0, jpegBytes.Length);
                WriteAscii("\nendstream\nendobj\n");

                string drawCmd = string.Create(CultureInfo.InvariantCulture, $"q\n{ptW:F2} 0 0 {ptH:F2} 0 0 cm\n/Im0 Do\nQ\n");
                byte[] cmdBytes = Encoding.ASCII.GetBytes(drawCmd);
                offsets[contentObj] = fs.Position;
                WriteAscii($"{contentObj} 0 obj\n<< /Length {cmdBytes.Length} >>\nstream\n");
                fs.Write(cmdBytes, 0, cmdBytes.Length);
                WriteAscii("\nendstream\nendobj\n");
            }

            long xrefPos = fs.Position;
            WriteAscii($"xref\n0 {totalObjs + 1}\n0000000000 65535 f \n");
            for (int id = 1; id <= totalObjs; id++) WriteAscii($"{offsets[id]:D10} 00000 n \n");
            WriteAscii($"trailer\n<< /Size {totalObjs + 1} /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n");
        }

        public static bool ShowPrintPreviewAndPrint(List<BitmapSource> pageImages, int currentPageIndex, string jobTitle, Window owner)
        {
            if (pageImages.Count == 0) return false;
            var preview = new PrintPreviewWindow(pageImages, currentPageIndex, jobTitle) { Owner = owner };
            return preview.ShowDialog() == true;
        }

        public static bool PrintPagesDirect(List<BitmapSource> pageImages, string jobTitle, string printerName, bool landscape)
        {
            var dlg = new PrintDialog();
            using var server = new LocalPrintServer();
            using var queues = server.GetPrintQueues(new[] { EnumeratedPrintQueueTypes.Local, EnumeratedPrintQueueTypes.Connections });
            var queue = queues.FirstOrDefault(q => q.FullName.Equals(printerName, StringComparison.OrdinalIgnoreCase)
                                                || q.Name.Equals(printerName, StringComparison.OrdinalIgnoreCase));
            if (queue != null) dlg.PrintQueue = queue;

            try { dlg.PrintTicket.PageOrientation = landscape ? PageOrientation.Landscape : PageOrientation.Portrait; }
            catch { }

            SendDocument(dlg, pageImages, jobTitle);
            return true;
        }

        public static bool PrintPagesWithSystemDialog(List<BitmapSource> pageImages, string jobTitle)
        {
            var dlg = new PrintDialog();
            if (dlg.ShowDialog() != true) return false;
            SendDocument(dlg, pageImages, jobTitle);
            return true;
        }

        private static void SendDocument(PrintDialog dlg, List<BitmapSource> pageImages, string jobTitle)
        {
            var doc = new FixedDocument();
            double printW = Math.Max(100, dlg.PrintableAreaWidth);
            double printH = Math.Max(100, dlg.PrintableAreaHeight);

            foreach (var bmp in pageImages)
            {
                var fixedPage = new FixedPage { Width = printW, Height = printH, Background = Brushes.White };
                var img = new Image { Source = bmp, Width = printW, Height = printH, Stretch = Stretch.Uniform };
                FixedPage.SetLeft(img, 0);
                FixedPage.SetTop(img, 0);
                fixedPage.Children.Add(img);
                fixedPage.Measure(new Size(printW, printH));
                fixedPage.Arrange(new Rect(0, 0, printW, printH));
                fixedPage.UpdateLayout();

                var content = new PageContent();
                ((IAddChild)content).AddChild(fixedPage);
                doc.Pages.Add(content);
            }

            dlg.PrintDocument(doc.DocumentPaginator, jobTitle);
        }

        private sealed class PrintPreviewWindow : Window
        {
            private readonly List<BitmapSource> _pages;
            private readonly int _currentPageIdx;
            private readonly string _jobTitle;
            private readonly List<string> _printerNames = new();

            private readonly ScaleTransform _zoomScale = new(1.0, 1.0);
            private readonly TextBlock _zoomLabel = new() { Text = "100%", Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
            private readonly ComboBox _printerCombo = new() { Width = 220, Height = 32, Margin = new Thickness(6, 0, 12, 0) };
            private readonly ComboBox _orientCombo = new() { Width = 105, Height = 32, Margin = new Thickness(6, 0, 12, 0) };
            private readonly ComboBox _rangeCombo = new() { Width = 185, Height = 32, Margin = new Thickness(6, 0, 8, 0) };
            private readonly TextBox _customRangeBox = new() { Width = 92, Height = 32, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 0, 6, 0), Visibility = Visibility.Collapsed, ToolTip = "Ví dụ: 1-3, 5" };

            private bool _dragDown = false;
            private bool _isDragging = false;
            private int _dragStylusId = -1;
            private Point _dragStartPt;
            private double _dragStartV, _dragStartH;

            public PrintPreviewWindow(List<BitmapSource> pages, int currentPageIdx, string jobTitle)
            {
                _pages = pages;
                _currentPageIdx = Math.Clamp(currentPageIdx, 0, pages.Count - 1);
                _jobTitle = jobTitle;

                Title = $"Xem trước & In — {jobTitle} ({pages.Count} trang)";
                Width = 1040;
                Height = 790;
                WindowStartupLocation = WindowStartupLocation.CenterOwner;
                Background = new SolidColorBrush(Color.FromRgb(24, 24, 29));

                LoadPrinters();

                var root = new Grid();
                root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                var topBar = new Border { Background = new SolidColorBrush(Color.FromRgb(32, 32, 39)), Padding = new Thickness(14, 10, 14, 10) };
                var topWrap = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };

                topWrap.Children.Add(new TextBlock { Text = "Máy in:", Foreground = Brushes.LightGray, VerticalAlignment = VerticalAlignment.Center });
                topWrap.Children.Add(_printerCombo);

                topWrap.Children.Add(new TextBlock { Text = "Hướng:", Foreground = Brushes.LightGray, VerticalAlignment = VerticalAlignment.Center });
                _orientCombo.Items.Add("Dọc");
                _orientCombo.Items.Add("Ngang");
                _orientCombo.SelectedIndex = pages[0].PixelWidth > pages[0].PixelHeight ? 1 : 0;
                topWrap.Children.Add(_orientCombo);

                topWrap.Children.Add(new TextBlock { Text = "Trang:", Foreground = Brushes.LightGray, VerticalAlignment = VerticalAlignment.Center });
                _rangeCombo.Items.Add($"Tất cả ({pages.Count} trang)");
                _rangeCombo.Items.Add($"Trang hiện tại ({_currentPageIdx + 1})");
                _rangeCombo.Items.Add("Tùy chọn (vd: 1-2, 4)");
                _rangeCombo.SelectedIndex = 0;
                _rangeCombo.SelectionChanged += (_, _) => _customRangeBox.Visibility = _rangeCombo.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
                _customRangeBox.Text = $"1-{pages.Count}";
                topWrap.Children.Add(_rangeCombo);
                topWrap.Children.Add(_customRangeBox);

                topWrap.Children.Add(MakeBtn("－", "#3F3F46", (_, _) => SetZoom(_zoomScale.ScaleX - 0.15)));
                topWrap.Children.Add(_zoomLabel);
                topWrap.Children.Add(MakeBtn("＋", "#3F3F46", (_, _) => SetZoom(_zoomScale.ScaleX + 0.15)));

                topBar.Child = topWrap;
                Grid.SetRow(topBar, 0);
                root.Children.Add(topBar);

                var scroll = new ScrollViewer
                {
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    PanningMode = PanningMode.None,
                    Padding = new Thickness(24)
                };
                Stylus.SetIsFlicksEnabled(scroll, false);
                Stylus.SetIsPressAndHoldEnabled(scroll, false);
                Stylus.SetIsTapFeedbackEnabled(scroll, false);

                scroll.PreviewMouseWheel += (_, e) =>
                {
                    if (Keyboard.Modifiers == ModifierKeys.Control)
                    {
                        SetZoom(_zoomScale.ScaleX * (e.Delta > 0 ? 1.1 : 0.9));
                        e.Handled = true;
                    }
                };

                scroll.PreviewStylusDown += (_, e) =>
                {
                    if (e.StylusDevice == null) return;
                    if (IsInsideScrollBar(e.OriginalSource as DependencyObject)) return;
                    _dragDown = true;
                    _isDragging = false;
                    _dragStylusId = e.StylusDevice.Id;
                    _dragStartPt = e.GetPosition(scroll);
                    _dragStartV = scroll.VerticalOffset;
                    _dragStartH = scroll.HorizontalOffset;
                };
                scroll.PreviewStylusMove += (_, e) =>
                {
                    if (!_dragDown || e.StylusDevice == null || e.StylusDevice.Id != _dragStylusId) return;
                    var cur = e.GetPosition(scroll);
                    double dx = cur.X - _dragStartPt.X;
                    double dy = cur.Y - _dragStartPt.Y;
                    if (!_isDragging && (Math.Abs(dx) > 6 || Math.Abs(dy) > 6))
                    {
                        _isDragging = true;
                        scroll.CaptureStylus();
                    }
                    if (_isDragging)
                    {
                        scroll.ScrollToVerticalOffset(Math.Max(0, _dragStartV - dy));
                        scroll.ScrollToHorizontalOffset(Math.Max(0, _dragStartH - dx));
                        e.Handled = true;
                    }
                };
                scroll.PreviewStylusUp += (_, e) =>
                {
                    if (e.StylusDevice == null || e.StylusDevice.Id != _dragStylusId) return;
                    _dragDown = false;
                    if (_isDragging)
                    {
                        scroll.ReleaseStylusCapture();
                        _isDragging = false;
                        e.Handled = true;
                    }
                };
                scroll.LostStylusCapture += (_, _) => { _dragDown = false; _isDragging = false; };

                var pagesStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, LayoutTransform = _zoomScale };
                for (int i = 0; i < pages.Count; i++)
                {
                    var pageWrap = new StackPanel { Margin = new Thickness(0, 0, 0, 26), HorizontalAlignment = HorizontalAlignment.Center };
                    var sheet = new Border
                    {
                        Background = Brushes.White,
                        BorderBrush = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
                        BorderThickness = new Thickness(1),
                        Child = new Image { Source = pages[i], MaxWidth = 740, Stretch = Stretch.Uniform }
                    };
                    sheet.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Opacity = 0.35, Color = Colors.Black };
                    pageWrap.Children.Add(sheet);
                    pageWrap.Children.Add(new TextBlock
                    {
                        Text = $"Trang {i + 1} / {pages.Count}",
                        Foreground = new SolidColorBrush(Color.FromRgb(161, 161, 170)),
                        FontSize = 12,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new Thickness(0, 8, 0, 0)
                    });
                    pagesStack.Children.Add(pageWrap);
                }
                scroll.Content = pagesStack;
                Grid.SetRow(scroll, 1);
                root.Children.Add(scroll);

                var bottomBar = new Border { Background = new SolidColorBrush(Color.FromRgb(32, 32, 39)), Padding = new Thickness(16, 12, 16, 12) };
                var botGrid = new Grid();
                var leftBot = MakeBtn("⚙️ Hộp thoại in Windows...", "#3F3F46", (_, _) => ExecutePrint(useSystemDialog: true));
                leftBot.HorizontalAlignment = HorizontalAlignment.Left;
                botGrid.Children.Add(leftBot);

                var rightBot = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
                rightBot.Children.Add(MakeBtn("Đóng", "#3F3F46", (_, _) => { DialogResult = false; Close(); }));
                rightBot.Children.Add(MakeBtn("🖨️ In ngay", "#2563EB", (_, _) => ExecutePrint(useSystemDialog: false)));
                botGrid.Children.Add(rightBot);

                bottomBar.Child = botGrid;
                Grid.SetRow(bottomBar, 2);
                root.Children.Add(bottomBar);

                Content = root;
            }

            private void LoadPrinters()
            {
                try
                {
                    using var server = new LocalPrintServer();
                    string defaultName = "";
                    try
                    {
                        using var defQ = LocalPrintServer.GetDefaultPrintQueue();
                        defaultName = defQ?.Name ?? "";
                    }
                    catch { }

                    using var queues = server.GetPrintQueues(new[] { EnumeratedPrintQueueTypes.Local, EnumeratedPrintQueueTypes.Connections });
                    foreach (var q in queues)
                    {
                        _printerNames.Add(q.FullName);
                        _printerCombo.Items.Add(q.Name);
                    }

                    int defIdx = _printerNames.FindIndex(n => n.EndsWith(defaultName, StringComparison.OrdinalIgnoreCase));
                    if (_printerNames.Count > 0) _printerCombo.SelectedIndex = defIdx >= 0 ? defIdx : 0;
                }
                catch { }
            }

            private static bool IsInsideScrollBar(DependencyObject? d)
            {
                while (d != null)
                {
                    if (d is System.Windows.Controls.Primitives.ScrollBar) return true;
                    d = VisualTreeHelper.GetParent(d);
                }
                return false;
            }

            private void SetZoom(double val)
            {
                double s = Math.Clamp(val, 0.4, 2.2);
                _zoomScale.ScaleX = _zoomScale.ScaleY = s;
                _zoomLabel.Text = $"{Math.Round(s * 100)}%";
            }

            private void ExecutePrint(bool useSystemDialog)
            {
                List<BitmapSource> toPrint;
                if (_rangeCombo.SelectedIndex == 1) toPrint = new List<BitmapSource> { _pages[_currentPageIdx] };
                else if (_rangeCombo.SelectedIndex == 2)
                {
                    toPrint = ParseCustomPages(_customRangeBox.Text);
                    if (toPrint.Count == 0) { MessageBox.Show("Phạm vi trang không hợp lệ (vd: 1-3, 5)."); return; }
                }
                else toPrint = _pages;

                try
                {
                    bool ok;
                    if (useSystemDialog || _printerNames.Count == 0 || _printerCombo.SelectedIndex < 0)
                    {
                        ok = PrintPagesWithSystemDialog(toPrint, _jobTitle);
                    }
                    else
                    {
                        string printer = _printerNames[_printerCombo.SelectedIndex];
                        bool landscape = _orientCombo.SelectedIndex == 1;
                        ok = PrintPagesDirect(toPrint, _jobTitle, printer, landscape);
                    }

                    if (ok) { DialogResult = true; Close(); }
                }
                catch (Exception ex) { MessageBox.Show("Lỗi khi in: " + ex.Message); }
            }

            private List<BitmapSource> ParseCustomPages(string input)
            {
                var indices = new SortedSet<int>();
                foreach (var part in (input ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    var seg = part.Trim();
                    if (seg.Contains('-'))
                    {
                        var bounds = seg.Split('-', StringSplitOptions.RemoveEmptyEntries);
                        if (bounds.Length == 2 && int.TryParse(bounds[0].Trim(), out int a) && int.TryParse(bounds[1].Trim(), out int b))
                            for (int p = Math.Min(a, b); p <= Math.Max(a, b); p++)
                                if (p >= 1 && p <= _pages.Count) indices.Add(p - 1);
                    }
                    else if (int.TryParse(seg, out int p) && p >= 1 && p <= _pages.Count) indices.Add(p - 1);
                }
                return indices.Select(i => _pages[i]).ToList();
            }

            private static Button MakeBtn(string text, string bgHex, RoutedEventHandler onClick)
            {
                var b = new Button
                {
                    Content = text, Height = 34, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(6, 0, 0, 0),
                    Background = (Brush)new BrushConverter().ConvertFromString(bgHex)!,
                    Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, BorderThickness = new Thickness(0), Cursor = Cursors.Hand
                };
                b.Click += onClick;
                return b;
            }
        }
    }
}