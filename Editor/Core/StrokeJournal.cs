using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Data;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace LowPolyWorldbuilder.Editor.Core
{
    /// <summary>
    /// Autosave with a stroke journal and crash recovery (UX-08, T-42). After every completed stroke (an undo step of
    /// the terrain or foliage stack, with no mouse button held) the changed terrain and foliage tiles of each world are
    /// written to <c>Library/LPW/Recovery/&lt;world guid&gt;</c>, outside the versioned world data. Saving, a clean quit and
    /// a domain reload (which saves first) delete the journal; a journal left by an editor process that is gone means a
    /// crash, and the next load of the world offers to recover it. While a world has unsaved edits its scene is marked
    /// dirty, so Ctrl+S (and Unity's save prompts) save the scene and the world data together.
    /// </summary>
    [InitializeOnLoad]
    public static class StrokeJournal
    {
        /// <summary>Name of the journal's manifest file.</summary>
        public const string ManifestName = "journal.json";

        private const string EnabledKey = "LPW.StrokeJournal";
        private const double PollSeconds = 0.5;
        private static double s_NextPoll;

        static StrokeJournal()
        {
            EditorApplication.update += Poll;
            EditorApplication.quitting += DiscardAllOnQuit;
        }

        /// <summary>Journalling on or off (per user, default on).</summary>
        public static bool Enabled
        {
            get => EditorPrefs.GetBool(EnabledKey, true);
            set => EditorPrefs.SetBool(EnabledKey, value);
        }

        /// <summary>The journal folder of a world.</summary>
        public static string FolderOf(WorldAsset asset) =>
            Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Library", "LPW", "Recovery", asset.Guid));

        /// <summary>True if a world has a journal on disk.</summary>
        public static bool HasJournal(WorldAsset asset) => asset != null && File.Exists(Path.Combine(FolderOf(asset), ManifestName));

        /// <summary>The journal manifest of a world, or null.</summary>
        public static JournalManifest Load(WorldAsset asset)
        {
            if (!HasJournal(asset))
            {
                return null;
            }

            try
            {
                return JsonUtility.FromJson<JournalManifest>(File.ReadAllText(Path.Combine(FolderOf(asset), ManifestName)));
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning($"[Geoshift] Unreadable recovery journal of '{asset.name}': {e.Message}");
                return null;
            }
        }

        /// <summary>Deletes a world's journal (after a save, or when the user discards it).</summary>
        public static void Discard(WorldAsset asset)
        {
            if (asset == null)
            {
                return;
            }

            string folder = FolderOf(asset);
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, true);
            }
        }

        /// <summary>
        /// Writes the changed tiles of a world to its journal now. The tools call this through the poll after each
        /// completed stroke; tests call it directly.
        /// </summary>
        /// <returns>Number of tiles written.</returns>
        public static int Write(AuthoringContext context)
        {
            JournalState state = StateOf(context);
            WorldAsset asset = context.Asset;
            string folder = FolderOf(asset);
            var store = new WorldDataStore(folder);
            store.EnsureCreated();
            context.Storage.CollectChanges();

            int written = 0;
            int tileBricks = context.Storage.TileBricks;
            foreach (int2 tile in context.Store.DirtyTiles)
            {
                if (state.Full || state.Pending.Contains(tile) || !state.Terrain.Contains(tile))
                {
                    store.WriteTile(FieldTileSerializer.ExportTile(context.Field, tile, tileBricks));
                    state.Terrain.Add(tile);
                    written++;
                }
            }

            FoliageGrid grid = context.Foliage;
            foreach (int2 tile in grid.DirtyTiles)
            {
                // Foliage strokes report no bounds: every dirty foliage tile is rewritten (they are small).
                store.WriteFoliageTile(tile, FoliageTileSerializer.Write(grid.GetTile(tile), grid.Types));
                state.Foliage.Add(tile);
                written++;
            }

            state.Pending.Clear();
            state.Full = false;
            state.Strokes++;
            var manifest = new JournalManifest
            {
                WorldGuid = asset.Guid,
                ProcessId = CurrentProcessId,
                Strokes = state.Strokes,
                Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            };

            foreach (int2 t in state.Terrain)
            {
                manifest.TerrainTiles.Add(new Vector2Int(t.x, t.y));
            }

            foreach (int2 t in state.Foliage)
            {
                manifest.FoliageTiles.Add(new Vector2Int(t.x, t.y));
            }

            // The manifest goes last and atomically: a crash while writing leaves the previous, consistent journal.
            string path = Path.Combine(folder, ManifestName);
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonUtility.ToJson(manifest, true));
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            File.Move(temp, path);
            return written;
        }

        /// <summary>
        /// Puts the journalled tiles back into a freshly loaded world and marks them unsaved (the user saves them, or
        /// discards them by reloading without saving).
        /// </summary>
        /// <returns>Number of tiles recovered, 0 if the world has no journal.</returns>
        public static int Recover(AuthoringContext context)
        {
            JournalManifest manifest = Load(context.Asset);
            if (manifest == null)
            {
                return 0;
            }

            var store = new WorldDataStore(FolderOf(context.Asset));
            JournalState state = StateOf(context);
            int tileBricks = context.Storage.TileBricks;
            foreach (Vector2Int v in manifest.TerrainTiles)
            {
                var tile = new int2(v.x, v.y);
                FieldTileSerializer.ClearTile(context.Field, tile, tileBricks);
                if (store.HasTile(tile))
                {
                    TileData data = store.ReadTile(tile);
                    if (data != null)
                    {
                        FieldTileSerializer.Import(data, context.Field);
                    }
                }

                context.Store.MarkTileDirty(tile);
                state.Terrain.Add(tile);
            }

            context.Field.CommitEdits();
            FoliageGrid grid = context.Foliage;
            foreach (Vector2Int v in manifest.FoliageTiles)
            {
                var tile = new int2(v.x, v.y);
                grid.RemoveTile(tile);
                byte[] body = store.ReadFoliageTile(tile);
                if (body != null)
                {
                    FoliageTileSerializer.Read(body, grid);
                }

                grid.MarkDirty(tile);
                state.Foliage.Add(tile);
            }

            state.Strokes = manifest.Strokes;
            return manifest.TerrainTiles.Count + manifest.FoliageTiles.Count;
        }

        /// <summary>
        /// Called when a world is loaded: a journal of this editor process is stale (its edits were saved before a
        /// domain reload) and is deleted; one of a process that is gone is offered for recovery. Batch mode never asks.
        /// </summary>
        public static void OnWorldLoaded(AuthoringContext context)
        {
            JournalManifest manifest = Load(context.Asset);
            if (manifest == null || Application.isBatchMode)
            {
                return;
            }

            if (manifest.ProcessId == CurrentProcessId)
            {
                Discard(context.Asset);
                return;
            }

            string message = string.Format(UiText.Overview.RecoverMessage, context.Asset.name, manifest.Strokes,
                manifest.TerrainTiles.Count + manifest.FoliageTiles.Count, manifest.Time);
            if (EditorUtility.DisplayDialog(UiText.Overview.RecoverTitle, message, UiText.Overview.Recover, UiText.Overview.Discard))
            {
                int tiles = Recover(context);
                UnityEngine.Debug.Log($"[Geoshift] Recovered {tiles} tiles of '{context.Asset.name}'. Save to keep them.");
            }
            else
            {
                Discard(context.Asset);
            }
        }

        private static int CurrentProcessId
        {
            get
            {
                using (Process p = Process.GetCurrentProcess())
                {
                    return p.Id;
                }
            }
        }

        private static JournalState StateOf(AuthoringContext context) => context.GetOrCreateService(c => new JournalState(c));

        private static void Poll()
        {
            if (EditorApplication.timeSinceStartup < s_NextPoll || EditorApplication.isPlayingOrWillChangePlaymode || Application.isBatchMode)
            {
                return;
            }

            s_NextPoll = EditorApplication.timeSinceStartup + PollSeconds;
            foreach (WorldAuthoring world in Object.FindObjectsByType<WorldAuthoring>(FindObjectsInactive.Exclude))
            {
                AuthoringContext context = world.Context;
                if (context == null)
                {
                    continue;
                }

                JournalState state = StateOf(context);
                if (!context.HasUnsavedChanges)
                {
                    if (state.Strokes > 0 || HasJournal(context.Asset))
                    {
                        Discard(context.Asset);
                        state.Reset();
                    }

                    continue;
                }

                // Ctrl+S: Unity saves dirty scenes only, and the scene save writes the world (EditorWorldHost).
                if (!world.gameObject.scene.isDirty)
                {
                    EditorSceneManager.MarkSceneDirty(world.gameObject.scene);
                }

                FieldUndoStack field = FieldUndoStack.Of(context);
                FoliageUndoStack foliage = FoliageUndoStack.Of(context);
                if (!Enabled || GUIUtility.hotControl != 0 || field.IsRecording || foliage.IsRecording || context.IsBusy)
                {
                    continue;
                }

                if (field.AppliedRevision != state.FieldRevision || foliage.AppliedRevision != state.FoliageRevision || field.Count != state.FieldCount ||
                    foliage.Count != state.FoliageCount)
                {
                    state.FieldRevision = field.AppliedRevision;
                    state.FoliageRevision = foliage.AppliedRevision;
                    state.FieldCount = field.Count;
                    state.FoliageCount = foliage.Count;
                    try
                    {
                        Write(context);
                    }
                    catch (IOException e)
                    {
                        UnityEngine.Debug.LogWarning($"[Geoshift] Could not write the recovery journal: {e.Message}");
                    }
                }
            }
        }

        private static void DiscardAllOnQuit()
        {
            // A clean quit: Unity has already asked to save the (dirty) scenes; what was not saved was discarded on purpose.
            foreach (WorldAuthoring world in Object.FindObjectsByType<WorldAuthoring>(FindObjectsInactive.Include))
            {
                Discard(world.Asset);
            }
        }

        /// <summary>Per-world journal bookkeeping.</summary>
        private sealed class JournalState
        {
            public readonly HashSet<int2> Terrain = new HashSet<int2>();
            public readonly HashSet<int2> Foliage = new HashSet<int2>();
            public readonly HashSet<int2> Pending = new HashSet<int2>();
            public bool Full;
            public int Strokes;
            public int FieldRevision = -1;
            public int FoliageRevision = -1;
            public int FieldCount = -1;
            public int FoliageCount = -1;

            public JournalState(AuthoringContext context)
            {
                FieldUndoStack stack = FieldUndoStack.Of(context);
                float size = context.Asset.TileWorldSize;
                stack.StrokeRecorded += (bounds, _) => AddTiles(bounds, size);
                stack.Restored += () => Full = true;
            }

            public void Reset()
            {
                Terrain.Clear();
                Foliage.Clear();
                Pending.Clear();
                Full = false;
                Strokes = 0;
            }

            private void AddTiles(Aabb bounds, float size)
            {
                int2 min = (int2)math.floor(bounds.Min.xz / size);
                int2 max = (int2)math.floor(bounds.Max.xz / size);
                for (int y = min.y; y <= max.y; y++)
                {
                    for (int x = min.x; x <= max.x; x++)
                    {
                        Pending.Add(new int2(x, y));
                    }
                }
            }
        }
    }

    /// <summary>The manifest of a world's recovery journal (<see cref="StrokeJournal"/>).</summary>
    [Serializable]
    public sealed class JournalManifest
    {
        /// <summary>The world asset's guid.</summary>
        public string WorldGuid;

        /// <summary>The editor process that wrote the journal (a different, gone process means a crash).</summary>
        public int ProcessId;

        /// <summary>Completed strokes journalled since the last save.</summary>
        public int Strokes;

        /// <summary>Local time of the last write.</summary>
        public string Time;

        /// <summary>Journalled terrain tiles.</summary>
        public List<Vector2Int> TerrainTiles = new List<Vector2Int>();

        /// <summary>Journalled foliage tiles (a missing file means the tile became empty).</summary>
        public List<Vector2Int> FoliageTiles = new List<Vector2Int>();
    }
}
