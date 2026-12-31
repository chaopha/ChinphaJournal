using System;
using System.IO;
using System.Threading.Tasks;
using ChinphaJournal.Services;

namespace ChinphaJournal
{
    public partial class MainWindow
    {
        private async Task<(int moved, int failed)> MoveWorkspaceSafelyAsync(string newFolder, bool moveFiles)
        {
            string oldFolder = NotebookStore.RootFolder;
            Directory.CreateDirectory(newFolder);

            int moved = 0;
            int failed = 0;

            if (moveFiles && Directory.Exists(oldFolder))
            {
                await Task.Run(async () =>
                {
                    foreach (var src in Directory.GetFiles(oldFolder, "*.cjn", SearchOption.TopDirectoryOnly))
                    {
                        string dst = Path.Combine(newFolder, Path.GetFileName(src));
                        bool ok = false;

                        for (int attempt = 0; attempt < 3 && !ok; attempt++)
                        {
                            try
                            {
                                File.Copy(src, dst, overwrite: true);
                                try { File.Delete(src); } catch { }
                                moved++;
                                ok = true;
                            }
                            catch
                            {
                                await Task.Delay(150);
                            }
                        }

                        if (!ok) failed++;
                    }
                });
            }

            NotebookStore.SetRootFolder(newFolder);
            return (moved, failed);
        }
    }
}