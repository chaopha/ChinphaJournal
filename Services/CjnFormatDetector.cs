using System;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace ChinphaJournal.Services
{
    public enum CjnStorageFormat { Unknown = 0, LegacyJson = 1, ZipPackage = 2 }

    public static class CjnFormatDetector
    {
        public static CjnStorageFormat Detect(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return CjnStorageFormat.Unknown;
            Span<byte> h = stackalloc byte[4];
            int n;
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) n = fs.Read(h);
            if (n >= 2 && h[0] == (byte)'P' && h[1] == (byte)'K') return CjnStorageFormat.ZipPackage;
            int i = (n >= 3 && h[0] == 0xEF && h[1] == 0xBB && h[2] == 0xBF) ? 3 : 0;
            while (i < n && (h[i] == (byte)' ' || h[i] == (byte)'\r' || h[i] == (byte)'\n' || h[i] == (byte)'\t')) i++;
            if (i < n && (h[i] == (byte)'{' || h[i] == (byte)'[')) return CjnStorageFormat.LegacyJson;
            return CjnStorageFormat.Unknown;
        }
    }

    public static class CjnPackageBuilder
    {
        public static void CreatePackage(string outputCjnPath, string sourceDocumentPath, string manifestJson)
        {
            string tempZip = outputCjnPath + ".tmp.zip";
            if (File.Exists(tempZip)) File.Delete(tempZip);

            using (var zip = ZipFile.Open(tempZip, ZipArchiveMode.Create))
            {
                var manifestEntry = zip.CreateEntry("manifest.json", CompressionLevel.Optimal);
                using (var sw = new StreamWriter(manifestEntry.Open(), Encoding.UTF8)) sw.Write(manifestJson);

                if (!string.IsNullOrWhiteSpace(sourceDocumentPath) && File.Exists(sourceDocumentPath))
                {
                    string ext = Path.GetExtension(sourceDocumentPath).ToLowerInvariant();
                    zip.CreateEntryFromFile(sourceDocumentPath, "source/document" + ext, CompressionLevel.Fastest);
                }

                zip.CreateEntry("strokes/.keep", CompressionLevel.Fastest);
            }

            if (File.Exists(outputCjnPath)) File.Delete(outputCjnPath);
            File.Move(tempZip, outputCjnPath);
        }
    }
}
