using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GameRes;

class AudioExtractor
{
    static readonly string[] AudioExts = { ".ogg", ".opus", ".wav", ".mp3", ".flac", ".m4a" };

    static bool IsAudio(string name)
    {
        var ext = Path.GetExtension(name).ToLowerInvariant();
        return AudioExts.Contains(ext);
    }

    static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        return new string(chars);
    }

    static int Main(string[] args)
    {
        if (args.Length < 3)
        {
            Console.WriteLine("usage: AudioExtractor <garbroDir> <outDir> <archive> [<archive> ...]");
            return 1;
        }
        var garbroDir = args[0];
        var outRoot = Path.GetFullPath(args[1]);
        var archives = args.Skip(2).ToList();

        // load GameRes formats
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
            Console.WriteLine("WARN: Formats.dat not found at " + formatsDat);
        }

        long totalFiles = 0;
        long totalBytes = 0;
        int errors = 0;

        foreach (var archivePath in archives)
        {
            var arc = ArcFile.TryOpen(archivePath);
            if (arc == null)
            {
                Console.WriteLine("OPEN FAILED: " + archivePath + " :: " + cat.LastError);
                errors++;
                continue;
            }
            var baseName = Path.GetFileNameWithoutExtension(archivePath);
            // destination subfolder name
            string sub;
            switch (baseName.ToLowerInvariant())
            {
                case "voice": sub = "voice"; break;
                case "bgm": sub = "bgm"; break;
                case "data": sub = "se"; break;
                case "patch": sub = "patch"; break;
                default: sub = baseName.ToLowerInvariant(); break;
            }
            var destDir = Path.Combine(outRoot, sub);
            Directory.CreateDirectory(destDir);

            var entries = arc.Dir.Where(e => IsAudio(e.Name)).ToList();
            Console.WriteLine(string.Format("[{0}] entries={1} audio={2} -> {3}",
                baseName, arc.Dir.Count, entries.Count, destDir));

            int n = 0;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in entries)
            {
                // flatten path separators for data/sound names, keep filename only
                var fname = e.Name.Replace('\\', '/');
                var idx = fname.LastIndexOf('/');
                if (idx >= 0) fname = fname.Substring(idx + 1);
                fname = Sanitize(fname);
                if (string.IsNullOrWhiteSpace(fname)) fname = "unnamed_" + n;

                var target = Path.Combine(destDir, fname);
                // avoid overwriting duplicates (same name listed twice)
                string key = fname;
                if (seen.Contains(key))
                {
                    // duplicate entry in same archive: keep first
                    continue;
                }
                seen.Add(key);

                try
                {
                    using (var input = arc.OpenEntry(e))
                    using (var output = File.Create(target))
                    {
                        input.CopyTo(output);
                    }
                    totalFiles++;
                    totalBytes += e.Size;
                    n++;
                    if (n % 2000 == 0)
                        Console.WriteLine("    ... " + n + " / " + entries.Count);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("ERR " + e.Name + " :: " + ex.Message);
                    errors++;
                }
            }
            Console.WriteLine(string.Format("    done: {0} files written", n));
            arc.Dispose();
        }

        Console.WriteLine(string.Format("TOTAL: {0} files, {1:N0} bytes ({2:N1} MB), errors={3}",
            totalFiles, totalBytes, totalBytes / 1048576.0, errors));
        return errors > 0 ? 2 : 0;
    }
}
