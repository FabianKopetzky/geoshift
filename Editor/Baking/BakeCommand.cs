using System;
using System.Collections.Generic;
using System.IO;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Baking
{
    /// <summary>
    /// Command-line bake for CI (BK-06, T-22):
    /// <c>Unity -batchmode -projectPath &lt;project&gt; -executeMethod LowPolyWorldbuilder.Editor.Baking.BakeCommand.Run
    /// [-lpwWorld &lt;asset path, GUID or name&gt;]... [-lpwClean] [-lpwOut &lt;folder&gt;] -logFile -</c>.
    /// Without <c>-lpwWorld</c> every world asset in the project is baked. Each archive is validated (index, every blob
    /// decompresses to its recorded size); <c>-lpwOut</c> also copies the archives as <c>&lt;guid&gt;.lpwa</c>. Exit code 0 on
    /// success, 1 if a bake failed or an archive is invalid, 2 if no world was found.
    /// </summary>
    public static class BakeCommand
    {
        /// <summary>Entry point for <c>-executeMethod</c>; exits the editor with the result code.</summary>
        public static void Run()
        {
            int code;
            try
            {
                code = RunWithArgs(Environment.GetCommandLineArgs());
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                code = 1;
            }

            EditorApplication.Exit(code);
        }

        /// <summary>Runs the command with the given arguments and returns the exit code (no exit; tests call this).</summary>
        public static int RunWithArgs(IReadOnlyList<string> args)
        {
            var names = new List<string>();
            bool clean = false;
            string output = null;
            for (int i = 0; i < args.Count; i++)
            {
                switch (args[i])
                {
                    case "-lpwWorld" when i + 1 < args.Count:
                        names.Add(args[++i]);
                        break;
                    case "-lpwClean":
                        clean = true;
                        break;
                    case "-lpwOut" when i + 1 < args.Count:
                        output = args[++i];
                        break;
                }
            }

            List<WorldAsset> worlds = FindWorlds(names);
            if (worlds.Count == 0)
            {
                Debug.LogError("[Geoshift] BakeCommand: no world found" + (names.Count > 0 ? " for " + string.Join(", ", names) : " in the project") + ".");
                return 2;
            }

            int failed = 0;
            foreach (WorldAsset world in worlds)
            {
                try
                {
                    if (clean)
                    {
                        BakeService.Clean(world);
                    }

                    BakeStatistics stats = BakeService.BakeNow(world);
                    string archive = ArchivePaths.EditorArchive(world.Guid);
                    string problem = stats.Cancelled ? "bake cancelled" : Validate(archive, out int entries);
                    if (problem != null)
                    {
                        Debug.LogError("[Geoshift] BakeCommand: " + world.name + ": " + problem);
                        failed++;
                        continue;
                    }

                    if (!string.IsNullOrEmpty(output))
                    {
                        Directory.CreateDirectory(output);
                        File.Copy(archive, Path.Combine(output, world.Guid + ".lpwa"), true);
                    }

                    Debug.Log("[Geoshift] BakeCommand: " + world.name + " OK, " + stats.DirtyChunks + " of " + stats.TotalChunks + " chunks baked in " +
                              stats.TotalSeconds.ToString("0.00") + " s, archive " + (new FileInfo(archive).Length / 1048576.0).ToString("0.0") + " MB");
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                    failed++;
                }
            }

            return failed > 0 ? 1 : 0;
        }

        /// <summary>
        /// Checks an archive: it opens (header and index CRC), has entries, and every blob lies inside the file and
        /// decompresses to its recorded size. Returns null if valid, else the problem.
        /// </summary>
        public static unsafe string Validate(string archivePath, out int entries)
        {
            entries = 0;
            if (!File.Exists(archivePath))
            {
                return "no archive at " + archivePath + ".";
            }

            ChunkArchive archive;
            try
            {
                archive = ChunkArchive.Open(archivePath);
            }
            catch (Exception e)
            {
                return "the archive does not open (" + e.Message + ").";
            }

            entries = archive.EntryCount;
            if (entries == 0)
            {
                return "the archive is empty.";
            }

            long fileLength = new FileInfo(archivePath).Length;
            using (FileStream stream = File.OpenRead(archivePath))
            {
                var compressed = new byte[1 << 16];
                var raw = new byte[1 << 16];
                foreach (ChunkArchiveEntry e in archive.Entries)
                {
                    if (e.Offset < ChunkArchive.HeaderBytes || e.Offset + e.Length > fileLength || e.Length <= 0 || e.RawLength <= 0)
                    {
                        return "entry " + e.Chunk + " layer " + e.Layer + " lies outside the file.";
                    }

                    if (compressed.Length < e.Length)
                    {
                        compressed = new byte[e.Length];
                    }

                    if (raw.Length < e.RawLength)
                    {
                        raw = new byte[e.RawLength];
                    }

                    stream.Position = e.Offset;
                    int read = 0;
                    while (read < e.Length)
                    {
                        int n = stream.Read(compressed, read, e.Length - read);
                        if (n <= 0)
                        {
                            return "entry " + e.Chunk + " is truncated.";
                        }

                        read += n;
                    }

                    if (archive.HasBlobChecksums && ChunkArchive.BlobChecksum(compressed, e.Length) != e.Checksum)
                    {
                        return "entry " + e.Chunk + " layer " + e.Layer + " is damaged (checksum mismatch).";
                    }

                    int size;
                    fixed (byte* src = compressed)
                    fixed (byte* dst = raw)
                    {
                        size = Lz4.Decompress(src, e.Length, dst, e.RawLength);
                    }

                    if (size != e.RawLength)
                    {
                        return "entry " + e.Chunk + " layer " + e.Layer + " does not decompress (" + size + " of " + e.RawLength + " bytes).";
                    }
                }
            }

            return null;
        }

        private static List<WorldAsset> FindWorlds(List<string> names)
        {
            var result = new List<WorldAsset>();
            foreach (string guid in AssetDatabase.FindAssets("t:" + nameof(WorldAsset)))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var world = AssetDatabase.LoadAssetAtPath<WorldAsset>(path);
                if (world == null)
                {
                    continue;
                }

                bool wanted = names.Count == 0;
                foreach (string n in names)
                {
                    wanted |= string.Equals(n, path, StringComparison.OrdinalIgnoreCase) || n == guid || n == world.Guid ||
                              string.Equals(n, world.name, StringComparison.OrdinalIgnoreCase);
                }

                if (wanted && !result.Contains(world))
                {
                    result.Add(world);
                }
            }

            result.Sort((a, b) => string.CompareOrdinal(AssetDatabase.GetAssetPath(a), AssetDatabase.GetAssetPath(b)));
            return result;
        }
    }
}
