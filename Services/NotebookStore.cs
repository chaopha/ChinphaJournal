using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using ChinphaJournal.Models;

namespace ChinphaJournal.Services
{
    public static class NotebookStore
    {
        public static readonly string[] CoverPalette = { "#2563EB", "#7C3AED", "#0F766E", "#EA580C", "#DC2626", "#0284C7", "#15803D", "#475569" };

        public static string RootFolder
        {
            get
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ChinphaJournal");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static string GetFilePath(string notebookId) => Path.Combine(RootFolder, $"{notebookId}.cjn");

        public static List<NotebookData> LoadAllNotebooks()
        {
            var list = new List<NotebookData>();
            foreach (var file in Directory.GetFiles(RootFolder, "*.cjn"))
            {
                try
                {
                    var nb = JsonSerializer.Deserialize<NotebookData>(File.ReadAllText(file));
                    if (nb != null)
                    {
                        if (nb.Pages == null || nb.Pages.Count == 0) nb.Pages = new List<PageData> { new PageData() };
                        list.Add(nb);
                    }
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
            nb.UpdatedAt = DateTime.Now;
            string json = JsonSerializer.Serialize(nb, new JsonSerializerOptions { WriteIndented = false });
            File.WriteAllText(GetFilePath(nb.Id), json);
        }

        public static void Delete(string notebookId)
        {
            string path = GetFilePath(notebookId);
            if (File.Exists(path)) File.Delete(path);
        }
    }
}