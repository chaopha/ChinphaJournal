using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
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
        /// <summary>
        /// Đọc trực tiếp từng trang PDF bằng Windows.Data.Pdf có sẵn trong Windows 10/11.
        /// </summary>
        public static async Task<List<ImportedPdfPage>> ImportPdfPagesAsync(string filePath, int maxPages = 40)
        {
            var results = new List<ImportedPdfPage>();
            var storageFile = await StorageFile.GetFileFromPathAsync(filePath);
            var pdfDoc = await PdfDocument.LoadFromFileAsync(storageFile);

            uint count = Math.Min(pdfDoc.PageCount, (uint)maxPages);
            for (uint i = 0; i < count; i++)
            {
                using var page = pdfDoc.GetPage(i);
                bool landscape = page.Size.Width > page.Size.Height;
                uint targetW = (uint)Math.Clamp(Math.Round(page.Size.Width * 1.75), 900, 1650);

                using var ras = new InMemoryRandomAccessStream();
                var opts = new PdfPageRenderOptions { DestinationWidth = targetW };
                await page.RenderToStreamAsync(ras, opts);

                ras.Seek(0);
                uint size = (uint)ras.Size;
                var reader = new DataReader(ras.GetInputStreamAt(0));
                await reader.LoadAsync(size);
                byte[] bytes = new byte[size];
                reader.ReadBytes(bytes);

                results.Add(new ImportedPdfPage
                {
                    ImageBase64 = Convert.ToBase64String(bytes),
                    IsLandscape = landscape
                });
            }

            return results;
        }

        /// <summary>
        /// Đọc file .docx thuần C# (không cần cài Office/thư viện ngoài), giữ đậm/nghiêng/tiêu đề tiếng Việt và ảnh đính kèm.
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

            // Bóc ảnh minh họa nằm bên trong file .docx (word/media/*)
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
    }
}