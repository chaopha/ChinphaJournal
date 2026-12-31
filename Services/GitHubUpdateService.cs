using System;

using System.Diagnostics;

using System.IO;

using System.Net.Http;

using System.Net.Http.Headers;

using System.Reflection;

using System.Text.Json;

using System.Threading.Tasks;


namespace ChinphaJournal.Services

{

    public sealed class UpdateCheckResult

    {

        public bool HasUpdate { get; init; }

        public string LatestVersion { get; init; } = "";

        public string ReleasePageUrl { get; init; } = "";

        public string? AssetDownloadUrl { get; init; }

        public string? AssetFileName { get; init; }

    }


    public static class GitHubUpdateService

    {

        private static readonly HttpClient Http = CreateClient();


        private static HttpClient CreateClient()

        {

            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };

            client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ChinphaJournal", "1.0"));

            return client;

        }


        public static async Task<UpdateCheckResult?> CheckLatestReleaseAsync(string owner, string repo)

        {

            try

            {

                string url = $"https://api.github.com/repos/{owner}/{repo}/releases/latest";

                using var resp = await Http.GetAsync(url);

                if (!resp.IsSuccessStatusCode) return null;


                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());

                var root = doc.RootElement;


                string tag = root.TryGetProperty("tag_name", out var t) ? (t.GetString() ?? "") : "";

                string htmlUrl = root.TryGetProperty("html_url", out var h) ? (h.GetString() ?? "") : "";


                string? dlUrl = null;

                string? fileName = null;

                if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)

                {

                    foreach (var asset in assets.EnumerateArray())

                    {

                        string name = asset.TryGetProperty("name", out var n) ? (n.GetString() ?? "") : "";

                        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||

                            name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))

                        {

                            fileName = name;

                            dlUrl = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;

                            break;

                        }

                    }

                }


                var currentVer = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0, 0);

                var parsedLatest = ParseVersion(tag);

                bool hasUpdate = parsedLatest != null && parsedLatest > currentVer;


                return new UpdateCheckResult

                {

                    HasUpdate = hasUpdate,

                    LatestVersion = tag,

                    ReleasePageUrl = htmlUrl,

                    AssetDownloadUrl = dlUrl,

                    AssetFileName = fileName

                };

            }

            catch

            {

                return null;

            }

        }


        public static async Task<string?> DownloadUpdateAsync(UpdateCheckResult info, IProgress<int>? progress = null)

        {

            if (string.IsNullOrWhiteSpace(info.AssetDownloadUrl)) return null;


            string dir = Path.Combine(Path.GetTempPath(), "ChinphaJournal_Updates");

            Directory.CreateDirectory(dir);

            string fileName = string.IsNullOrWhiteSpace(info.AssetFileName)

                ? $"ChinphaJournal-{info.LatestVersion}.exe"

                : info.AssetFileName;

            string destPath = Path.Combine(dir, fileName);


            try

            {

                using var resp = await Http.GetAsync(info.AssetDownloadUrl, HttpCompletionOption.ResponseHeadersRead);

                if (!resp.IsSuccessStatusCode) return null;


                long total = resp.Content.Headers.ContentLength ?? -1;

                await using var src = await resp.Content.ReadAsStreamAsync();

                await using (var dst = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None))

                {

                    byte[] buffer = new byte[81920];

                    long readTotal = 0;

                    int read;

                    while ((read = await src.ReadAsync(buffer)) > 0)

                    {

                        await dst.WriteAsync(buffer.AsMemory(0, read));

                        readTotal += read;

                        if (total > 0)

                            progress?.Report((int)(readTotal * 100 / total));

                    }

                }


                return destPath;

            }

            catch

            {

                try { if (File.Exists(destPath)) File.Delete(destPath); } catch { }

                return null;

            }

        }


        public static void LaunchInstaller(string filePath)

        {

            if (!File.Exists(filePath)) return;

            Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true });

        }


        private static Version? ParseVersion(string raw)

        {

            string clean = raw.Trim().TrimStart('v', 'V');

            int dash = clean.IndexOf('-');

            if (dash >= 0) clean = clean[..dash];

            return Version.TryParse(clean, out var v) ? v : null;

        }

    }

}