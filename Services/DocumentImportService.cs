using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;

namespace ChinphaJournal.Services
{
    public class ImportedPdfPage
    {
        public required string ImageBase64 { get; init; }
        public bool IsLandscape { get; init; }
    }

    public class ImportedDocxContent
    {
        public List<string> RtfChunks { get; } = new();
        public List<BitmapSource> Images { get; } = new();
    }

    public static class DocumentImportService
    {
        [DllImport("ole32.dll")]
        private static extern int CLSIDFromProgID([MarshalAs(UnmanagedType.LPWStr)] string lpszProgID, out Guid pclsid);

        [DllImport("oleaut32.dll")]
        private static extern int GetActiveObject(ref Guid rclsid, IntPtr reserved, [MarshalAs(UnmanagedType.Interface)] out object ppunk);

        private static object? TryGetRunningWordApp()
        {
            try
            {
                if (CLSIDFromProgID("Word.Application", out Guid clsid) == 0 &&
                    GetActiveObject(ref clsid, IntPtr.Zero, out object obj) == 0)
                {
                    return obj;
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// Mở file Word dưới dạng 1 cửa sổ nổi nhỏ gọn (kiểu Edit Data Excel trong Word).
        /// Nếu máy không có MS Word thì tự mở bằng ứng dụng mặc định.
        /// </summary>
        public static bool OpenWordAsCompactWindow(string wordPath)
        {
            string fullTarget = Path.GetFullPath(wordPath);
            object? wordApp = null;
            bool createdNew = false;

            try
            {
                wordApp = TryGetRunningWordApp();
                if (wordApp == null)
                {
                    var wordType = Type.GetTypeFromProgID("Word.Application");
                    if (wordType == null) return false;
                    wordApp = Activator.CreateInstance(wordType);
                    createdNew = true;
                }
                if (wordApp == null) return false;

                dynamic app = wordApp;
                app.Visible = true;

                dynamic? targetDoc = null;
                try
                {
                    foreach (dynamic d in app.Documents)
                    {
                        if (string.Equals(Path.GetFullPath((string)d.FullName), fullTarget, StringComparison.OrdinalIgnoreCase))
                        {
                            targetDoc = d;
                            break;
                        }
                    }
                }
                catch { }

                if (targetDoc == null)
                    targetDoc = app.Documents.Open(fullTarget, ReadOnly: false, Visible: true);

                targetDoc.Activate();

                try
                {
                    dynamic win = targetDoc.ActiveWindow;
                    win.WindowState = 0; // wdWindowStateNormal
                    win.Width = 620;
                    win.Height = 500;
                    win.Left = 180;
                    win.Top = 90;
                }
                catch { }

                app.Activate();
                return true;
            }
            catch
            {
                if (createdNew && wordApp != null)
                    try { ((dynamic)wordApp).Quit(SaveChanges: false); } catch { }
                return false;
            }
        }

        /// <summary>
        /// Đọc trực tiếp từng trang PDF bằng Windows.Data.Pdf có sẵn trong Windows 10/11.
        /// maxPages <= 0 nghĩa là nhập toàn bộ trang, không giới hạn.
        /// </summary>
        private static double? _overridePdfDpi = null;
        public static async Task<List<ImportedPdfPage>> ImportPdfPagesAsync(
            string filePath,
            int maxPages = 0,
            IProgress<(int current, int total)>? progress = null,
            CancellationToken ct = default)
        {
            var results = new List<ImportedPdfPage>();
            var storageFile = await StorageFile.GetFileFromPathAsync(filePath);
            var pdfDoc = await PdfDocument.LoadFromFileAsync(storageFile);

            uint count = maxPages > 0
                ? Math.Min(pdfDoc.PageCount, (uint)maxPages)
                : pdfDoc.PageCount;

            int total = (int)count;
            for (uint i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();

                using var page = pdfDoc.GetPage(i);
                bool landscape = page.Size.Width > page.Size.Height;

                // ~150 DPI (tối đa 1240px): vẫn sắc nét khi phóng to nhưng giảm ~45% RAM bitmap so với 1650px
                double effDpi = _overridePdfDpi ?? 150.0; double scaleFactor = Math.Clamp(effDpi / 72.0, 1.25, 3.2); uint maxW = effDpi >= 210 ? 2200u : 1400u; uint targetW = (uint)Math.Clamp(Math.Round(page.Size.Width * scaleFactor), 850u, maxW);

                using var ras = new InMemoryRandomAccessStream();
                var opts = new PdfPageRenderOptions
                {
                    DestinationWidth = targetW,
                    BackgroundColor = Windows.UI.Color.FromArgb(255, 255, 255, 255),
                    // Xuất thẳng JPEG thay vì PNG mặc định -> giảm 5-10x dung lượng Base64 & RAM LOH
                    BitmapEncoderId = Windows.Graphics.Imaging.BitmapEncoder.JpegEncoderId
                };

                await page.RenderToStreamAsync(ras, opts);

                ras.Seek(0);
                uint size = (uint)ras.Size;
                byte[] bytes = new byte[size];

                using (var inputStream = ras.GetInputStreamAt(0))
                using (var reader = new DataReader(inputStream))
                {
                    await reader.LoadAsync(size);
                    reader.ReadBytes(bytes);
                }

                results.Add(new ImportedPdfPage
                {
                    ImageBase64 = Convert.ToBase64String(bytes),
                    IsLandscape = landscape
                });

                progress?.Report(((int)i + 1, total));
            }

            return results;
        }

        /// <summary>
        /// Chuyển file Word (.doc/.docx) sang PDF tạm bằng MS Word (ưu tiên hút thẳng từ Word đang mở -> ~1s) hoặc LibreOffice.
        /// maxPages <= 0 nghĩa là nhập toàn bộ trang, không giới hạn.
        /// </summary>
        public static async Task<List<ImportedPdfPage>?> ImportWordAsPdfPagesAsync(
            string wordPath,
            int maxPages = 0,
            IProgress<(int current, int total)>? progress = null,
            CancellationToken ct = default)
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "ChinphaJournal_WordPdf");
            Directory.CreateDirectory(tempDir);
            string tempPdf = Path.Combine(tempDir, $"{Guid.NewGuid():N}.pdf");

            try
            {
                bool converted = await Task.Run(() => TryConvertWithMsWord(wordPath, tempPdf), ct);
                if (!converted)
                    converted = await TryConvertWithLibreOfficeAsync(wordPath, tempDir, tempPdf);

                if (!converted || !File.Exists(tempPdf))
                    return null;

                return await ImportPdfPagesAsync(tempPdf, maxPages, progress, ct);
            }
            finally
            {
                try { if (File.Exists(tempPdf)) File.Delete(tempPdf); } catch { }
            }
        }

        private static bool TryConvertWithMsWord(string wordPath, string pdfPath)
        {
            string fullTarget = Path.GetFullPath(wordPath);

            // 1. NHANH (~0.5s): Hút thẳng từ cửa sổ Word đang mở sẵn file này (không cần bật Word mới)
            object? runningWord = TryGetRunningWordApp();
            if (runningWord != null)
            {
                object? runningDocs = null;
                try
                {
                    dynamic app = runningWord;
                    runningDocs = app.Documents;
                    foreach (object docObj in (System.Collections.IEnumerable)runningDocs)
                    {
                        try
                        {
                            dynamic d = docObj;
                            if (string.Equals(Path.GetFullPath((string)d.FullName), fullTarget, StringComparison.OrdinalIgnoreCase))
                            {
                                d.ExportAsFixedFormat(pdfPath, 17); // 17 = wdExportFormatPDF
                                if (File.Exists(pdfPath)) return true;
                            }
                        }
                        finally
                        {
                            try { Marshal.ReleaseComObject(docObj); } catch { }
                        }
                    }
                }
                catch { }
                finally
                {
                    if (runningDocs != null) try { Marshal.ReleaseComObject(runningDocs); } catch { }
                    try { Marshal.ReleaseComObject(runningWord); } catch { }
                }
            }

            // 2. Dự phòng: Nếu Word chưa mở file này thì mới mở ngầm 1 tiến trình Word để xuất PDF
            object? wordApp = null;
            object? docs = null;
            object? doc = null;
            try
            {
                var wordType = Type.GetTypeFromProgID("Word.Application");
                if (wordType == null) return false;

                wordApp = Activator.CreateInstance(wordType);
                if (wordApp == null) return false;

                dynamic app = wordApp;
                app.Visible = false;
                app.DisplayAlerts = 0;

                docs = app.Documents;
                doc = ((dynamic)docs).Open(fullTarget, ReadOnly: true, Visible: false, AddToRecentFiles: false);
                dynamic d = doc;
                d.ExportAsFixedFormat(pdfPath, 17);
                d.Close(SaveChanges: false);
                app.Quit(SaveChanges: false);
                return File.Exists(pdfPath);
            }
            catch
            {
                try { if (doc != null) ((dynamic)doc).Close(SaveChanges: false); } catch { }
                try { if (wordApp != null) ((dynamic)wordApp).Quit(SaveChanges: false); } catch { }
                return false;
            }
            finally
            {
                if (doc != null) try { Marshal.ReleaseComObject(doc); } catch { }
                if (docs != null) try { Marshal.ReleaseComObject(docs); } catch { }
                if (wordApp != null) try { Marshal.ReleaseComObject(wordApp); } catch { }
            }
        }

        private static async Task<bool> TryConvertWithLibreOfficeAsync(string wordPath, string outDir, string expectedPdfPath)
        {
            string[] candidates =
            {
                @"C:\Program Files\LibreOffice\program\soffice.exe",
                @"C:\Program Files (x86)\LibreOffice\program\soffice.exe",
                "soffice.exe"
            };

            string? soffice = candidates.FirstOrDefault(p => p == "soffice.exe" || File.Exists(p));
            if (soffice == null) return false;

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = soffice,
                    Arguments = $"--headless --convert-to pdf --outdir \"{outDir}\" \"{wordPath}\"",
                    CreateNoWindow = true,
                    UseShellExecute = false
                };

                using var proc = Process.Start(psi);
                if (proc == null) return false;
                await proc.WaitForExitAsync();

                string generated = Path.Combine(outDir, Path.GetFileNameWithoutExtension(wordPath) + ".pdf");
                if (File.Exists(generated))
                {
                    if (File.Exists(expectedPdfPath)) File.Delete(expectedPdfPath);
                    File.Move(generated, expectedPdfPath);
                    return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// Dự phòng: Đọc file .docx thuần C# nếu máy không có MS Word / LibreOffice.
        /// </summary>
        public static ImportedDocxContent ImportDocx(string filePath)
        {
            var result = new ImportedDocxContent();
            using var zip = ZipFile.OpenRead(filePath);

            var docEntry = zip.GetEntry("word/document.xml");
            if (docEntry != null)
            {
                XDocument xdoc;
                using (var s = docEntry.Open()) xdoc = XDocument.Load(s);

                XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
                var paragraphs = xdoc.Descendants(w + "p").ToList();

                var currentChunk = new StringBuilder();
                int charCount = 0;

                void FlushChunk()
                {
                    if (currentChunk.Length == 0) return;
                    string rtf = @"{\rtf1\ansi\ansicpg1252\deff0{\fonttbl{\f0 Segoe UI;}}\viewkind4\uc1\pard\f0\fs24 "
                               + currentChunk
                               + "}";
                    result.RtfChunks.Add(rtf);
                    currentChunk.Clear();
                    charCount = 0;
                }

                foreach (var p in paragraphs)
                {
                    string styleVal = p.Element(w + "pPr")?.Element(w + "pStyle")?.Attribute(w + "val")?.Value ?? "";
                    bool isHeading = styleVal.Contains("Heading", StringComparison.OrdinalIgnoreCase)
                                  || styleVal.Contains("Title", StringComparison.OrdinalIgnoreCase);

                    var pSb = new StringBuilder();
                    int pChars = 0;

                    if (isHeading) pSb.Append(@"\b\fs30 ");

                    foreach (var run in p.Elements(w + "r"))
                    {
                        var rPr = run.Element(w + "rPr");
                        bool bold = isHeading || HasToggleOn(rPr?.Element(w + "b"), w);
                        bool italic = HasToggleOn(rPr?.Element(w + "i"), w);
                        bool underline = rPr?.Element(w + "u") != null
                                      && !string.Equals(rPr.Element(w + "u")?.Attribute(w + "val")?.Value, "none", StringComparison.OrdinalIgnoreCase);

                        var runText = new StringBuilder();
                        foreach (var node in run.Elements())
                        {
                            if (node.Name == w + "t") runText.Append(node.Value);
                            else if (node.Name == w + "tab") runText.Append("    ");
                            else if (node.Name == w + "br") runText.Append("\n");
                        }

                        if (runText.Length == 0) continue;
                        pChars += runText.Length;

                        if (bold && !isHeading) pSb.Append(@"\b ");
                        if (italic) pSb.Append(@"\i ");
                        if (underline) pSb.Append(@"\ul ");

                        AppendRtfEscaped(pSb, runText.ToString());

                        if (underline) pSb.Append(@"\ulnone ");
                        if (italic) pSb.Append(@"\i0 ");
                        if (bold && !isHeading) pSb.Append(@"\b0 ");
                    }

                    if (isHeading) pSb.Append(@"\b0\fs24 ");

                    if (pChars > 0)
                    {
                        currentChunk.Append(pSb).Append(@"\par ");
                        charCount += pChars;
                        if (charCount >= 1400) FlushChunk();
                    }
                }

                FlushChunk();
            }

            string[] imgExts = { ".png", ".jpg", ".jpeg", ".bmp" };
            foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith("word/media/", StringComparison.OrdinalIgnoreCase)))
            {
                string ext = Path.GetExtension(entry.Name).ToLowerInvariant();
                if (!imgExts.Contains(ext)) continue;
                try
                {
                    using var es = entry.Open();
                    using var ms = new MemoryStream();
                    es.CopyTo(ms);
                    ms.Position = 0;

                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.StreamSource = ms;
                    bi.EndInit();
                    bi.Freeze();
                    result.Images.Add(bi);
                }
                catch { }
            }

            return result;
        }

        private static bool HasToggleOn(XElement? el, XNamespace w)
        {
            if (el == null) return false;
            string? val = el.Attribute(w + "val")?.Value;
            return val == null || (!val.Equals("false", StringComparison.OrdinalIgnoreCase) && val != "0");
        }

        private static void AppendRtfEscaped(StringBuilder sb, string text)
        {
            foreach (char ch in text)
            {
                if (ch == '\\') sb.Append(@"\\");
                else if (ch == '{') sb.Append(@"\{");
                else if (ch == '}') sb.Append(@"\}");
                else if (ch == '\n') sb.Append(@"\line ");
                else if (ch == '\r') continue;
                else if (ch <= 127) sb.Append(ch);
                else sb.Append(@"\u").Append((short)ch).Append('?');
            }
        }

        public static void CleanupTempWordPdfFiles(TimeSpan? olderThan = null)
        {
            try
            {
                string tempDir = Path.Combine(Path.GetTempPath(), "ChinphaJournal_WordPdf");
                if (!Directory.Exists(tempDir)) return;

                var cutoff = DateTime.UtcNow - (olderThan ?? TimeSpan.FromMinutes(10));
                foreach (var file in Directory.GetFiles(tempDir))
                {
                    try
                    {
                        if (File.GetLastWriteTimeUtc(file) < cutoff)
                            File.Delete(file);
                    }
                    catch { }
                }
            }
            catch { }
        }
    
        public static string? FindAcrobatPath()
        {
            string[] candidates =
            {
                @"C:\Program Files\Adobe\Acrobat DC\Acrobat\Acrobat.exe",
                @"C:\Program Files (x86)\Adobe\Acrobat DC\Acrobat\Acrobat.exe",
                @"C:\Program Files\Adobe\Acrobat Reader DC\Reader\AcroRd32.exe",
                @"C:\Program Files (x86)\Adobe\Acrobat Reader DC\Reader\AcroRd32.exe"
            };
            return candidates.FirstOrDefault(File.Exists);
        }

        public static async Task<List<ImportedPdfPage>> ImportPdfCrispAsync(
            string pdfPath,
            int maxPages = 0,
            double targetDpi = 240,
            IProgress<(int current, int total)>? progress = null)
        {
            _ = FindAcrobatPath();
            var prev = _overridePdfDpi;
            _overridePdfDpi = Math.Clamp(targetDpi, 120, 300);
            try
            {
                return await ImportPdfPagesAsync(pdfPath, maxPages, progress);
            }
            finally
            {
                _overridePdfDpi = prev;
            }
        }
    
        public static async Task<string?> RenderSinglePdfPageBase64Async(
            string pdfPath,
            int pageIndex,
            uint destinationWidth)
        {
            if (string.IsNullOrWhiteSpace(pdfPath) || !File.Exists(pdfPath) || pageIndex < 0)
                return null;

            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(pdfPath);
            var pdfDoc = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(file);
            if (pageIndex >= pdfDoc.PageCount) return null;

            using var page = pdfDoc.GetPage((uint)pageIndex);
            var opts = new Windows.Data.Pdf.PdfPageRenderOptions
            {
                DestinationWidth = Math.Clamp(destinationWidth, 900u, 4800u),
                BackgroundColor = Windows.UI.Color.FromArgb(255, 255, 255, 255),
                BitmapEncoderId = Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId
            };

            using var ras = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            await page.RenderToStreamAsync(ras, opts);
            var bytes = new byte[ras.Size];
            using var input = ras.GetInputStreamAt(0);
            using var reader = new Windows.Storage.Streams.DataReader(input);
            await reader.LoadAsync((uint)ras.Size);
            reader.ReadBytes(bytes);
            return Convert.ToBase64String(bytes);
        }
    }
}