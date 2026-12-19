using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Objects;
using UnityEditor;
using UnityEditor.SceneManagement;

namespace LowPolyWorldbuilder.Editor.Objects
{
    /// <summary>
    /// Remembers which worlds' scene objects were collected into their registry and have not changed since (T-43, BK-09):
    /// collecting 20,000 objects takes about 5 s, so a bake after a terrain-only edit reuses the registry. A world is
    /// collected again after any recorded scene or asset change (<see cref="ObjectChangeEvents"/>), any asset import, a
    /// scene opening or closing, a Play Mode change or a domain reload, and whenever its set of objects differs or one of
    /// their transforms moved (<c>Transform.hasChanged</c>, which collecting resets).
    /// </summary>
    public sealed class ObjectRegistryCache : ScriptableSingleton<ObjectRegistryCache>
    {
        [NonSerialized] private readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>();

        private sealed class Entry
        {
            public int Count;
            public ulong Ids;
        }

        /// <summary>Forgets every world: the next bake collects again.</summary>
        public void Invalidate() => _entries.Clear();

        /// <summary>True if <paramref name="objects"/> are the objects last collected for the world, unchanged.</summary>
        public bool IsCurrent(WorldAsset asset, List<WorldObject> objects)
        {
            if (asset == null || !_entries.TryGetValue(asset.Guid, out Entry e) || e.Count != objects.Count || e.Ids != IdHash(objects))
            {
                return false;
            }

            foreach (WorldObject o in objects)
            {
                if (o == null || o.transform.hasChanged)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Marks <paramref name="objects"/> as collected for the world and resets their transforms' change flags.</summary>
        public void Remember(WorldAsset asset, List<WorldObject> objects)
        {
            if (asset == null)
            {
                return;
            }

            foreach (WorldObject o in objects)
            {
                if (o != null)
                {
                    o.transform.hasChanged = false;
                }
            }

            _entries[asset.Guid] = new Entry { Count = objects.Count, Ids = IdHash(objects) };
        }

        private static ulong IdHash(List<WorldObject> objects)
        {
            ulong sum = 0;
            foreach (WorldObject o in objects)
            {
                int id = o != null ? o.GetEntityId().GetHashCode() : 0;
                sum += ((ulong)LowPolyWorldbuilder.Core.Hash.Hash32(id, 17u) << 32) | LowPolyWorldbuilder.Core.Hash.Hash32(id, 31u); // order-independent
            }

            return sum;
        }

        [InitializeOnLoadMethod]
        private static void Subscribe()
        {
            ObjectChangeEvents.changesPublished += OnChanges;
            EditorSceneManager.sceneOpened += (scene, mode) => instance.Invalidate();
            EditorSceneManager.sceneClosed += scene => instance.Invalidate();
            EditorSceneManager.newSceneCreated += (scene, setup, mode) => instance.Invalidate();
            EditorApplication.playModeStateChanged += state => instance.Invalidate();
        }

        private static void OnChanges(ref ObjectChangeEventStream stream)
        {
            if (stream.length > 0)
            {
                instance.Invalidate();
            }
        }

        private sealed class ImportWatcher : AssetPostprocessor
        {
            private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
            {
                if (imported.Length + deleted.Length + moved.Length > 0)
                {
                    instance.Invalidate();
                }
            }
        }
    }
}
