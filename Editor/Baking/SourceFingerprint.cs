using System;
using System.IO;
using System.Text;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Objects;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Baking
{
    /// <summary>
    /// Cheap "did anything change since the last bake" check for Play Mode (BK-05, T-22): a hash of the world asset's
    /// serialized settings, the name, size and write time of every source file and the archive's size and write time.
    /// Reading file metadata takes milliseconds where loading and hashing the source takes seconds on large worlds.
    /// </summary>
    /// <remarks>
    /// Returns no fingerprint (always bake) while the world is open with unsaved edits, because those are not in the
    /// files yet. A bake by any other path changes the archive's write time and so invalidates a stored fingerprint.
    /// </remarks>
    public static class SourceFingerprint
    {
        /// <summary>File name of the stored fingerprint in the world's bake cache folder.</summary>
        public const string FileName = "source.fingerprint";

        /// <summary>The current fingerprint, or null if it cannot be trusted (unsaved edits, no archive, unsaved asset).</summary>
        public static string Compute(WorldAsset asset)
        {
            string folder = asset != null ? asset.GetDataFolderPath() : null;
            string archive = asset != null ? ArchivePaths.EditorArchive(asset.Guid) : null;
            if (folder == null || !File.Exists(archive) || HasUnsavedEdits(asset))
            {
                return null;
            }

            // Plain text, hashed once: Hash128.Append has no long overload (a long would silently become a float).
            var text = new StringBuilder(4096);
            text.Append(EditorJsonUtility.ToJson(asset)).Append('|').Append(ChunkArchive.Version).Append('|').Append(PackagePaths.ToolVersion);
            text.Append('|').Append(ObjectRegistryStore.SceneHash(asset) ?? (asset.ObjectRegistry != null ? asset.ObjectRegistry.Hash : "")); // placed objects live in the scene (T-29)
            var archiveInfo = new FileInfo(archive);
            text.Append('|').Append(archiveInfo.Length).Append('|').Append(archiveInfo.LastWriteTimeUtc.Ticks);
            if (Directory.Exists(folder))
            {
                string[] files = Directory.GetFiles(folder, "*", SearchOption.AllDirectories);
                Array.Sort(files, StringComparer.Ordinal);
                foreach (string file in files)
                {
                    if (file.EndsWith(".meta", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var info = new FileInfo(file);
                    text.Append('\n').Append(file, folder.Length, file.Length - folder.Length).Append('|').Append(info.Length).Append('|')
                        .Append(info.LastWriteTimeUtc.Ticks);
                }
            }

            return Hash128.Compute(text.ToString()).ToString();
        }

        /// <summary>The fingerprint stored after the last Play Mode bake, or null.</summary>
        public static string Read(WorldAsset asset)
        {
            string path = PathOf(asset);
            return path != null && File.Exists(path) ? File.ReadAllText(path) : null;
        }

        /// <summary>Stores a fingerprint (null deletes it).</summary>
        public static void Write(WorldAsset asset, string fingerprint)
        {
            string path = PathOf(asset);
            if (path == null)
            {
                return;
            }

            if (fingerprint == null)
            {
                File.Delete(path);
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
            File.WriteAllText(path, fingerprint);
        }

        private static string PathOf(WorldAsset asset) => asset == null ? null : Path.Combine(ArchivePaths.EditorCacheFolder(asset.Guid), FileName);

        private static bool HasUnsavedEdits(WorldAsset asset)
        {
            foreach (WorldAuthoring world in UnityEngine.Object.FindObjectsByType<WorldAuthoring>(FindObjectsInactive.Include))
            {
                if (world.Asset == asset && world.Context != null)
                {
                    world.Context.Field.CommitEdits(); // as the bake does; pending edits then show as dirty tiles
                    if (world.Context.HasUnsavedChanges)
                    {
                        return true;
                    }
                }
            }

            return EditorUtility.IsDirty(asset);
        }
    }
}
