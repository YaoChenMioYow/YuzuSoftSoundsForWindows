// YuzuArchiveExtractor.exe —— 复用 GARbro GameRes API 的音频解包助手（.NET Framework 4.8）
//
// 为什么必须独立进程：tools/GARbro 的程序集是 .NET Framework 编写的，内部使用 BinaryFormatter
// 与旧版 MemoryMappedFile 重载，无法在 .NET 10 进程中直接加载；放到 net48 子进程里可原样复用。
//
// 用法：
//   YuzuArchiveExtractor.exe --garbro <GARbro目录> --out <输出目录> --archives <a.xp3> [<b.xp3> ...]
// 协议：每行一条文本，前缀 <TAB> 分隔：
//   LOG<TAB>message
//   ARCHIVE_START<TAB>index<TAB>count<TAB>archiveName<TAB>subDir<TAB>audioEntries
//   PROGRESS<TAB>index<TAB>archiveName<TAB>done<TAB>total<TAB>currentFile
//   ARCHIVE_END<TAB>index<TAB>audioEntries<TAB>written<TAB>bytes<TAB>errors
//   ERROR<TAB>message
//   DONE<TAB>totalFiles<TAB>totalBytes<TAB>totalErrors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using GameRes;

namespace YuzuSoftSoundsForWindows.ExtractorHelper
{
    internal static class Program
    {
        private static readonly string[] AudioExts = { ".ogg", ".opus", ".wav", ".mp3", ".flac", ".m4a" };
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        private static void Emit(string line)
        {
            Console.Out.WriteLine(line.Replace("\r", " ").Replace("\n", " "));
            Console.Out.Flush();
        }

        private static bool IsAudio(string name)
        {
            var ext = Path.GetExtension(name).ToLowerInvariant();
            return AudioExts.Contains(ext);
        }

        private static string Sanitize(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            return new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        }

        private static string SubDirectoryFor(string archivePath)
        {
            var baseName = Path.GetFileNameWithoutExtension(archivePath).ToLowerInvariant();
            switch (baseName)
            {
                case "voice": return "voice";
                case "bgm": return "bgm";
                case "data": return "se";
                case "patch": return "patch";
                default: return baseName;
            }
        }

        private static int Main(string[] args)
        {
            string garbroDir = null;
            string outRoot = null;
            var archives = new List<string>();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--garbro" && i + 1 < args.Length) { garbroDir = args[++i]; continue; }
                if (args[i] == "--out" && i + 1 < args.Length) { outRoot = args[++i]; continue; }
                if (args[i] == "--archives") continue;   // 其余非 -- 参数都当档案路径
                if (args[i].StartsWith("--")) continue;
                archives.Add(args[i]);
            }
            if (string.IsNullOrEmpty(garbroDir) || string.IsNullOrEmpty(outRoot) || archives.Count == 0)
            {
                Emit("ERROR\tusage: YuzuArchiveExtractor --garbro <garbroDir> --out <outDir> --archives <archive> [...]");
                return 1;
            }

            if (!File.Exists(Path.Combine(garbroDir, "GameRes.dll")))
            {
                Emit("ERROR\t找不到 GARbro 程序集：" + garbroDir);
                return 1;
            }

            try
            {
                var cat = FormatCatalog.Instance;
                var formatsDat = Path.Combine(garbroDir, "GameData", "Formats.dat");
                if (!File.Exists(formatsDat) && cat.DataDirectory != null)
                    formatsDat = Path.Combine(cat.DataDirectory, "Formats.dat");
                if (File.Exists(formatsDat))
                {
                    using (var fs = File.OpenRead(formatsDat))
                        cat.DeserializeScheme(fs);
                }
                else
                {
                    Emit("LOG\tWARN: Formats.dat not found at " + formatsDat);
                }

                Directory.CreateDirectory(outRoot);
                long totalFiles = 0, totalBytes = 0;
                int totalErrors = 0;
                int index = 0;
                foreach (var archivePath in archives)
                {
                    index++;
                    var name = Path.GetFileName(archivePath);
                    var sub = SubDirectoryFor(archivePath);
                    ArcFile arc = null;
                    try
                    {
                        arc = ArcFile.TryOpen(archivePath);
                    }
                    catch (Exception ex)
                    {
                        totalErrors++;
                        Emit("ERROR\t" + name + " 打开失败：" + Flatten(ex));
                        Emit("ARCHIVE_END\t" + index + "\t0\t0\t0\t1");
                        continue;
                    }
                    if (arc == null)
                    {
                        totalErrors++;
                        Emit("ERROR\t" + name + " 无法识别（" + cat.LastError + "）");
                        Emit("ARCHIVE_END\t" + index + "\t0\t0\t0\t1");
                        continue;
                    }

                    var entries = arc.Dir.Where(e => IsAudio(e.Name)).ToList();
                    var destDir = Path.Combine(outRoot, sub);
                    Directory.CreateDirectory(destDir);
                    Emit("ARCHIVE_START\t" + index + "\t" + archives.Count + "\t" + name + "\t" + sub + "\t" + entries.Count);

                    int written = 0, errors = 0;
                    long bytes = 0;
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var e in entries)
                    {
                        var fname = e.Name.Replace('\\', '/');
                        var slash = fname.LastIndexOf('/');
                        if (slash >= 0) fname = fname.Substring(slash + 1);
                        fname = Sanitize(fname);
                        if (string.IsNullOrWhiteSpace(fname)) fname = "unnamed_" + written;
                        if (!seen.Add(fname)) continue;

                        var target = Path.Combine(destDir, fname);
                        try
                        {
                            using (var input = arc.OpenEntry(e))
                            using (var output = File.Create(target))
                            {
                                input.CopyTo(output);
                            }
                            written++;
                            bytes += e.Size;
                        }
                        catch (Exception ex)
                        {
                            errors++;
                            Emit("ERROR\t" + e.Name + " :: " + ex.Message);
                        }
                        if (written % 25 == 0 || written == entries.Count)
                            Emit("PROGRESS\t" + index + "\t" + name + "\t" + written + "\t" + entries.Count + "\t" + fname);
                    }
                    arc.Dispose();
                    totalFiles += written;
                    totalBytes += bytes;
                    totalErrors += errors;
                    Emit("ARCHIVE_END\t" + index + "\t" + entries.Count + "\t" + written + "\t" + bytes + "\t" + errors);
                }
                Emit("DONE\t" + totalFiles + "\t" + totalBytes + "\t" + totalErrors);
                return 0;
            }
            catch (Exception ex)
            {
                Emit("ERROR\t" + Flatten(ex));
                return 2;
            }
        }

        private static string Flatten(Exception ex)
        {
            var sb = new StringBuilder();
            for (var e = ex; e != null; e = e.InnerException)
            {
                if (sb.Length > 0) sb.Append(" <- ");
                sb.Append(e.Message);
            }
            return sb.ToString();
        }
    }
}
