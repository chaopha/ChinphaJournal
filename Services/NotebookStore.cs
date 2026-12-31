using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using ChinphaJournal.Models;

namespace ChinphaJournal.Services
{
    public static class NotebookStore
    {
        public const string ZipBgPrefix = "@zip:";

        public static readonly string[] CoverPalette = { "#2563EB", "#7C3AED", "#0F766E", "#EA580C", "#DC2626", "#0284C7", "#15803D", "#475569" };

        private static readonly string DefaultRootFolder =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ChinphaJournal");

        private static string? _customRootFolder;

        public static string RootFolder
        {
            get
            {
                string dir = string.IsNullOrWhiteSpace(_customRootFolder) ? DefaultRootFolder : _customRootFolder;
                try
                {
                    Directory.CreateDirectory(dir);
                    return dir;
                }
                catch
                {
                    Directory.CreateDirectory(DefaultRootFolder);
                    return DefaultRootFolder;
                }
            }
        }

        public static void SetRootFolder(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder))
            {
                _customRootFolder = null;
                return;
            }
            Directory.CreateDirectory(folder);
            _customRootFolder = folder;
        }

        public static string GetFilePath(string notebookId) => Path.Combine(RootFolder, $"{notebookId}.cjn");

        internal static NotebookData? ReadNotebookAuto(string targetPath)
        {
            if (string.IsNullOrWhiteSpace(targetPath) || !File.Exists(targetPath)) return null;
            try
            {
                byte[] hdr = new byte[2];
                using var fs = new FileStream(targetPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                int read = fs.Read(hdr, 0, 2);
                fs.Position = 0;

                string json;
                if (read == 2 && hdr[0] == 0x50 && hdr[1] == 0x4B)
                {
                    using var zip = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);
                    var entry = zip.GetEntry("manifest.json") ?? zip.GetEntry("strokes/notebook.json");
                    if (entry == null) return null;
                    using var sr = new StreamReader(entry.Open(), Encoding.UTF8);
                    json = sr.ReadToEnd();
                }
                else
                {
                    using var srOld = new StreamReader(fs, Encoding.UTF8);
                    json = srOld.ReadToEnd();
                }

                var nb = JsonSerializer.Deserialize<NotebookData>(json);
                if (nb != null && (nb.Pages == null || nb.Pages.Count == 0))
                    nb.Pages = new List<PageData> { new PageData() };
                return nb;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Đọc đúng 1 ảnh nền trang từ file .cjn ZIP theo thẻ "@zip:{notebookId}|pages/p0000.bin"
        /// </summary>
        public static byte[]? ReadZipBackgroundBytes(string? marker)
        {
            if (string.IsNullOrWhiteSpace(marker) || !marker.StartsWith(ZipBgPrefix, StringComparison.Ordinal))
                return null;

            string body = marker[ZipBgPrefix.Length..];
            int sep = body.IndexOf('|');
            if (sep <= 0 || sep >= body.Length - 1) return null;

            string nbId = body[..sep];
            string entryName = body[(sep + 1)..];
            string cjnPath = GetFilePath(nbId);
            if (!File.Exists(cjnPath)) return null;

            try
            {
                using var fs = new FileStream(cjnPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var zip = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);
                var entry = zip.GetEntry(entryName);
                if (entry == null) return null;
                using var es = entry.Open();
                using var ms = new MemoryStream();
                es.CopyTo(ms);
                return ms.ToArray();
            }
            catch
            {
                return null;
            }
        }

        public static NotebookData? LoadFullNotebook(string notebookId)
        {
            return ReadNotebookAuto(GetFilePath(notebookId));
        }

        public static void UpdateMetadata(NotebookData meta)
        {
            var full = LoadFullNotebook(meta.Id);
            if (full == null) return; // Không ghi đè bản rỗng lên sổ thật nếu lỗi đọc
            full.Title = meta.Title;
            full.CoverColor = meta.CoverColor;
            full.CoverImageBase64 = meta.CoverImageBase64;
            full.IsPinned = meta.IsPinned;
            Save(full);
        }

        public static List<NotebookData> LoadAllNotebooks()
        {
            var list = new List<NotebookData>();
            foreach (var file in Directory.GetFiles(RootFolder, "*.cjn"))
            {
                try
                {
                    string jsonText;
                    byte[] hdr = new byte[2];
                    using (var hfs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        int read = hfs.Read(hdr, 0, 2);
                        hfs.Position = 0;
                        if (read == 2 && hdr[0] == 0x50 && hdr[1] == 0x4B)
                        {
                            using var zip = new ZipArchive(hfs, ZipArchiveMode.Read, leaveOpen: false);
                            var entry = zip.GetEntry("manifest.json") ?? zip.GetEntry("strokes/notebook.json");
                            if (entry == null) continue;
                            using var sr = new StreamReader(entry.Open(), Encoding.UTF8);
                            jsonText = sr.ReadToEnd();
                        }
                        else
                        {
                            using var sr = new StreamReader(hfs, Encoding.UTF8);
                            jsonText = sr.ReadToEnd();
                        }
                    }

                    using var doc = JsonDocument.Parse(jsonText);
                    var root = doc.RootElement;
                    var nb = new NotebookData
                    {
                        Id = root.TryGetProperty("Id", out var idP) && idP.ValueKind == JsonValueKind.String ? idP.GetString()! : Path.GetFileNameWithoutExtension(file),
                        Title = root.TryGetProperty("Title", out var tP) && tP.ValueKind == JsonValueKind.String ? tP.GetString()! : "Sổ tay",
                        CoverColor = root.TryGetProperty("CoverColor", out var cP) && cP.ValueKind == JsonValueKind.String ? cP.GetString()! : "#2563EB",
                        CoverImageBase64 = root.TryGetProperty("CoverImageBase64", out var imgP) && imgP.ValueKind == JsonValueKind.String ? imgP.GetString() : null,
                        IsPinned = root.TryGetProperty("IsPinned", out var pinP) && pinP.ValueKind == JsonValueKind.True,
                        UpdatedAt = root.TryGetProperty("UpdatedAt", out var uP) && uP.TryGetDateTime(out var dt) ? dt : File.GetLastWriteTime(file),
                        Pages = new List<PageData>()
                    };

                    int pageCount = (root.TryGetProperty("Pages", out var pagesP) && pagesP.ValueKind == JsonValueKind.Array)
                        ? Math.Max(1, pagesP.GetArrayLength())
                        : 1;
                    for (int i = 0; i < pageCount; i++) nb.Pages.Add(new PageData());
                    list.Add(nb);
                }
                catch { }
            }
            return list.OrderByDescending(x => x.IsPinned).ThenByDescending(x => x.UpdatedAt).ToList();
        }

        public static NotebookData CreateNew(string title, int existingCount, string? coverColor = null, string? coverImageBase64 = null)
        {
            var nb = new NotebookData
            {
                Title = string.IsNullOrWhiteSpace(title) ? $"Sổ tay {existingCount + 1}" : title.Trim(),
                CoverColor = string.IsNullOrWhiteSpace(coverColor) ? CoverPalette[existingCount % CoverPalette.Length] : coverColor,
                CoverImageBase64 = coverImageBase64,
                CreatedAt = DateTime.Now,
                UpdatedAt = DateTime.Now,
                Pages = new List<PageData> { new PageData() }
            };
            Save(nb);
            return nb;
        }

        public static NotebookData Duplicate(NotebookData src, bool isEnglish = false)
        {
            string json = JsonSerializer.Serialize(src);
            var copy = JsonSerializer.Deserialize<NotebookData>(json)!;
            copy.Id = Guid.NewGuid().ToString("N");
            copy.Title = src.Title + (isEnglish ? " (Copy)" : " (Bản sao)");
            copy.IsPinned = false;
            copy.CreatedAt = DateTime.Now;
            copy.UpdatedAt = DateTime.Now;
            Save(copy);
            return copy;
        }

        public static string NextCoverColor(string currentHex)
        {
            int idx = Array.FindIndex(CoverPalette, c => c.Equals(currentHex, StringComparison.OrdinalIgnoreCase));
            return CoverPalette[(idx + 1) % CoverPalette.Length];
        }

        public static void Save(NotebookData nb)
        {
            if (nb == null) return;
            Directory.CreateDirectory(RootFolder);
            string filePath = GetFilePath(nb.Id);
            string tempZip = filePath + ".tmp." + Guid.NewGuid().ToString("N");

            try
            {
                nb.UpdatedAt = DateTime.Now;
                nb.Pages ??= new List<PageData> { new PageData() };

                // Ghi ảnh nền từng trang thành file riêng trong ZIP, rút chuỗi Base64 khổng lồ khỏi RAM & manifest.json
                using (var fs = new FileStream(tempZip, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false))
                {
                    for (int i = 0; i < nb.Pages.Count; i++)
                    {
                        var page = nb.Pages[i];
                        if (string.IsNullOrWhiteSpace(page.BackgroundImageBase64)) continue;

                        byte[]? imgBytes = null;
                        if (page.BackgroundImageBase64.StartsWith(ZipBgPrefix, StringComparison.Ordinal))
                        {
                            imgBytes = ReadZipBackgroundBytes(page.BackgroundImageBase64);
                        }
                        else
                        {
                            try { imgBytes = Convert.FromBase64String(page.BackgroundImageBase64); }
                            catch { imgBytes = null; }
                        }

                        if (imgBytes != null && imgBytes.Length > 0)
                        {
                            string entryName = $"pages/p{i:D4}.bin";
                            var imgEntry = zip.CreateEntry(entryName, CompressionLevel.NoCompression);
                            using (var es = imgEntry.Open())
                                es.Write(imgBytes, 0, imgBytes.Length);

                            page.BackgroundImageBase64 = $"{ZipBgPrefix}{nb.Id}|{entryName}";
                        }
                    }

                    var jsonOpts = new JsonSerializerOptions { WriteIndented = false };
                    string manifestJson = JsonSerializer.Serialize(nb, jsonOpts);
                    var e1 = zip.CreateEntry("manifest.json", CompressionLevel.Optimal);
                    using (var sw = new StreamWriter(e1.Open(), new UTF8Encoding(false)))
                        sw.Write(manifestJson);
                }

                // Kiểm tra đọc lại được trước khi thay thế file thật
                if (ReadNotebookAuto(tempZip) == null)
                {
                    try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
                    return;
                }

                if (File.Exists(filePath)) File.Replace(tempZip, filePath, null, ignoreMetadataErrors: true);
                else File.Move(tempZip, filePath);
            }
            catch
            {
                try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
                // Tuyệt đối không ghi đè mất file gốc khi lỗi
            }
        }

        public static void Delete(string notebookId)
        {
            string path = GetFilePath(notebookId);
            if (File.Exists(path)) File.Delete(path);
        }

        public static async Task<(int moved, int failed)> MoveWorkspaceAsync(string newFolder, bool moveFiles)
        {
            string oldFolder = Path.GetFullPath(RootFolder).TrimEnd(Path.DirectorySeparatorChar);
            string targetFolder = Path.GetFullPath(newFolder).TrimEnd(Path.DirectorySeparatorChar);
            Directory.CreateDirectory(targetFolder);

            if (!moveFiles || string.Equals(oldFolder, targetFolder, StringComparison.OrdinalIgnoreCase))
            {
                SetRootFolder(targetFolder);
                return (0, 0);
            }

            int moved = 0, failed = 0;
            await Task.Run(() =>
            {
                var allFiles = Directory.GetFiles(oldFolder, "*", SearchOption.AllDirectories)
                    .Where(f =>
                    {
                        string full = Path.GetFullPath(f);
                        if (full.StartsWith(targetFolder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                            return false;
                        string name = Path.GetFileName(full);
                        return !name.StartsWith("~$", StringComparison.Ordinal)
                            && !name.Contains(".tmp.", StringComparison.OrdinalIgnoreCase);
                    })
                    .ToList();

                foreach (var src in allFiles)
                {
                    try
                    {
                        string rel = Path.GetRelativePath(oldFolder, src);
                        string dst = Path.Combine(targetFolder, rel);
                        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);

                        File.Copy(src, dst, overwrite: true);
                        if (File.Exists(dst) && new FileInfo(dst).Length == new FileInfo(src).Length)
                        {
                            File.Delete(src);
                            moved++;
                        }
                        else failed++;
                    }
                    catch { failed++; }
                }
            });

            SetRootFolder(targetFolder);
            return (moved, failed);
        }
    }
}
