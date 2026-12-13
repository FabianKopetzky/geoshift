using System.IO;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Data;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Windows
{
    /// <summary>
    /// Changes the voxel size of the open world (T-39, TC-03). Shows the estimated brick count and memory, warns that going
    /// coarser is lossy, writes a backup of the old data first and swaps the world's terrain to the new resolution. Objects
    /// live in metres and need no migration; foliage tiles stay valid because the world tile size in metres is kept.
    /// <i>Restore backup</i> undoes the change.
    /// </summary>
    public sealed class ResampleWindow : EditorWindow
    {
        private float _voxelSize = 1f;

        /// <summary>Opens the window.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Resample World", false, 39)]
        public static void Open() => GetWindow<ResampleWindow>("Resample");

        private static string BackupFolder(string dataFolder) => dataFolder.TrimEnd('/', '\\') + "~resample_backup";

        private void OnGUI()
        {
            WorldAuthoring world = FindAnyObjectByType<WorldAuthoring>();
            AuthoringContext context = world != null ? world.Context : null;
            if (context == null)
            {
                EditorGUILayout.HelpBox("No world is loaded.", MessageType.Info);
                return;
            }

            WorldAsset asset = context.Asset;
            EditorGUILayout.LabelField("Current voxel size", asset.VoxelSize + " m");
            _voxelSize = EditorGUILayout.FloatField("New voxel size (m)", _voxelSize);
            if (_voxelSize <= 0.05f || Mathf.Approximately(_voxelSize, asset.VoxelSize))
            {
                return;
            }

            long bricks = FieldResampler.EstimateBricks(context.Field, _voxelSize);
            long bytes = FieldResampler.EstimateBytes(context.Field, _voxelSize);
            EditorGUILayout.LabelField("Estimated bricks", bricks.ToString("N0") + " (now " + context.Field.BrickCount.ToString("N0") + ")");
            EditorGUILayout.LabelField("Estimated memory", (bytes / (1024f * 1024f)).ToString("F1") + " MB");
            float oldBrick = FieldConstants.BrickSize * asset.VoxelSize;
            float newBrick = FieldConstants.BrickSize * _voxelSize;
            bool tileOk = Mathf.Abs(asset.TileWorldSize / newBrick - Mathf.Round(asset.TileWorldSize / newBrick)) < 1e-4f;
            if (_voxelSize > asset.VoxelSize)
            {
                EditorGUILayout.HelpBox("Going coarser is lossy: detail finer than the new voxel size is lost.", MessageType.Warning);
            }

            if (!tileOk)
            {
                EditorGUILayout.HelpBox("The tile size (" + asset.TileWorldSize + " m) is not a whole number of new bricks (" + newBrick + " m). Pick a voxel size that divides it.", MessageType.Error);
            }

            GUI.enabled = tileOk;
            if (GUILayout.Button("Resample (backup is kept)"))
            {
                Execute(world, context, _voxelSize);
                GUIUtility.ExitGUI();
            }

            GUI.enabled = Directory.Exists(BackupFolder(asset.GetDataFolderPath()));
            if (GUILayout.Button("Restore backup"))
            {
                Restore(world, context);
                GUIUtility.ExitGUI();
            }

            GUI.enabled = true;
            EditorGUILayout.LabelField("Old brick size", oldBrick + " m");
        }

        private static void Execute(WorldAuthoring world, AuthoringContext context, float newVoxelSize)
        {
            WorldAsset asset = context.Asset;
            string folder = asset.GetDataFolderPath();
            context.Save();
            string backup = BackupFolder(folder);
            if (Directory.Exists(backup))
            {
                Directory.Delete(backup, true);
            }

            CopyDirectory(folder, backup);
            File.WriteAllText(Path.Combine(backup, "voxelsize.txt"), asset.VoxelSize.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "\n" + asset.GroundBrickY);
            using (var scope = new NativeScope("Resample"))
            {
                TerrainField resampled = FieldResampler.Resample(context.Field, newVoxelSize, scope, out ResampleStats stats);
                EditorWorldHost.ReleaseAll();
                Undo.RecordObject(asset, "Resample World");
                asset.VoxelSize = newVoxelSize;
                asset.GroundBrickY = resampled.GroundBrickY;
                EditorUtility.SetDirty(asset);
                using (var storage = new WorldStorage(asset, new WorldDataStore(folder)))
                {
                    storage.SaveAll(resampled);
                }

                resampled.Dispose();
                Debug.Log($"[LPW] Resampled to {newVoxelSize} m: {stats.SourceBricks} -> {stats.NewBricks} bricks in {stats.Milliseconds:F0} ms" + (stats.GroundShifted ? " (ground level moved by up to half a brick)" : ""));
            }

            AssetDatabase.SaveAssets();
        }

        private static void Restore(WorldAuthoring world, AuthoringContext context)
        {
            WorldAsset asset = context.Asset;
            string folder = asset.GetDataFolderPath();
            string backup = BackupFolder(folder);
            string[] meta = File.ReadAllLines(Path.Combine(backup, "voxelsize.txt"));
            EditorWorldHost.ReleaseAll();
            Directory.Delete(folder, true);
            CopyDirectory(backup, folder);
            File.Delete(Path.Combine(folder, "voxelsize.txt"));
            Undo.RecordObject(asset, "Restore World Resolution");
            asset.VoxelSize = float.Parse(meta[0], System.Globalization.CultureInfo.InvariantCulture);
            asset.GroundBrickY = int.Parse(meta[1], System.Globalization.CultureInfo.InvariantCulture);
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();
        }

        private static void CopyDirectory(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (string f in Directory.GetFiles(from))
            {
                File.Copy(f, Path.Combine(to, Path.GetFileName(f)), true);
            }

            foreach (string d in Directory.GetDirectories(from))
            {
                CopyDirectory(d, Path.Combine(to, Path.GetFileName(d)));
            }
        }
    }
}
