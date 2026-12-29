using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Text;

namespace ToolboxApp.Utils
{
    internal static class DownloadFileActions
    {
        public static void Reveal(string path)
        {
            path = Path.GetFullPath(path);
            bool directory = Directory.Exists(path);
            if (!directory && !File.Exists(path)) throw new FileNotFoundException("需要定位的文件不存在", path);

            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            string arguments = directory ? $"\"{path}\"" : $"/select,\"{path}\"";
            Process.Start(new ProcessStartInfo(explorer, arguments) { UseShellExecute = true })?.Dispose();
        }

        public static string ExtractArchive(string archivePath, string entryPath, CancellationToken cancellationToken,
            int? entryNameCodePage = null)
        {
            string parent = Path.GetDirectoryName(Path.GetFullPath(archivePath));
            string baseName = Path.GetFileNameWithoutExtension(archivePath);
            string staging = Path.Combine(parent, ".toolbox-extract-" + Guid.NewGuid().ToString("N"));
            var encoding = entryNameCodePage.HasValue ? Encoding.GetEncoding(entryNameCodePage.Value) : null;
            using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Read, encoding))
            {
                string destination = Path.Combine(parent, baseName);
                // 已完整解压的版本可直接使用；同名的其他文件夹保留。
                for (int suffix = 1; Directory.Exists(destination) || File.Exists(destination); suffix++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (Directory.Exists(destination) && MatchesArchive(archive, destination, cancellationToken))
                        return GetOpenDirectory(destination, entryPath);
                    destination = Path.Combine(parent, $"{baseName} ({suffix})");
                }

                Directory.CreateDirectory(staging);
                try
                {
                    foreach (var entry in archive.Entries)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        string path = ResolveEntryPath(staging, entry.FullName);
                        if (string.IsNullOrEmpty(entry.Name))
                            Directory.CreateDirectory(path);
                        else
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(path));
                            entry.ExtractToFile(path);
                        }
                    }
                    GetOpenDirectory(staging, entryPath);
                    cancellationToken.ThrowIfCancellationRequested();
                    Directory.Move(staging, destination);
                    return GetOpenDirectory(destination, entryPath);
                }
                finally
                {
                    if (Directory.Exists(staging)) Directory.Delete(staging, true);
                }
            }
        }

        private static string GetOpenDirectory(string root, string entryPath)
        {
            if (string.IsNullOrEmpty(entryPath)) return root;
            string exePath = ResolveEntryPath(root, entryPath);
            if (!File.Exists(exePath)) throw new InvalidDataException("压缩包中缺少预期的程序文件");
            return Path.GetDirectoryName(exePath);
        }

        private static string ResolveEntryPath(string root, string entryName)
        {
            string prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string path = Path.GetFullPath(Path.Combine(prefix, entryName));
            if (entryName.Contains(":") || !path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("压缩包中的文件路径无效");
            return path;
        }

        private static bool MatchesArchive(ZipArchive archive, string root, CancellationToken cancellationToken)
        {
            using (var hash = SHA256.Create())
            {
                foreach (var entry in archive.Entries.Where(item => !string.IsNullOrEmpty(item.Name)))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string path = ResolveEntryPath(root, entry.FullName);
                    var file = new FileInfo(path);
                    if (!file.Exists || file.Length != entry.Length) return false;
                    using (var extracted = file.OpenRead())
                    using (var original = entry.Open())
                    {
                        if (!hash.ComputeHash(extracted).SequenceEqual(hash.ComputeHash(original))) return false;
                    }
                }
                return true;
            }
        }
    }
}
