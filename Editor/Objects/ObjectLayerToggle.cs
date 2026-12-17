using System.Collections.Generic;
using LowPolyWorldbuilder.Editor.Painting;
using LowPolyWorldbuilder.Objects;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Objects
{
    /// <summary>
    /// The placed world objects (<see cref="WorldObject"/>) as an editor view layer: hidden through Unity's Scene visibility,
    /// so only the Scene view is affected; the Game view, Play Mode, bakes and builds still see every object. Objects placed
    /// while the layer is hidden are hidden as well.
    /// </summary>
    public sealed class ObjectLayerToggle : IEditorLayerToggle
    {
        /// <summary>Layer id.</summary>
        public const string LayerId = "lpw.objects";

        // Scene visibility is stored by Unity across sessions while the layer state is not: remember that this layer hid
        // the objects, so a new session that starts with the layer visible shows them again.
        private const string HiddenPref = "LPW.ObjectLayer.Hidden";

        private bool? _applied;
        private bool _hierarchyChanged;

        /// <summary>Creates the layer (found by <see cref="EditorLayerRegistry"/>).</summary>
        public ObjectLayerToggle()
        {
            EditorApplication.hierarchyChanged += () => _hierarchyChanged = true;
        }

        /// <inheritdoc/>
        public string Id => LayerId;

        /// <inheritdoc/>
        public string DisplayName => "Objects";

        /// <inheritdoc/>
        public int Order => 11;

        /// <inheritdoc/>
        public bool HiddenByInteriorPreset => true;

        /// <inheritdoc/>
        public void Apply(bool visible)
        {
            if (_applied == visible && (visible || !_hierarchyChanged))
            {
                return;
            }

            _hierarchyChanged = false;
            if (visible && _applied == null && !EditorPrefs.GetBool(HiddenPref, false))
            {
                _applied = true; // nothing of ours to undo; leave the user's own Scene visibility alone
                return;
            }

            _applied = visible;
            EditorPrefs.SetBool(HiddenPref, !visible);
            GameObject[] objects = FindObjects();
            if (objects.Length == 0)
            {
                return;
            }

            if (visible)
            {
                SceneVisibilityManager.instance.Show(objects, true);
            }
            else
            {
                SceneVisibilityManager.instance.Hide(objects, true);
            }
        }

        private static GameObject[] FindObjects()
        {
            var result = new List<GameObject>();
            foreach (WorldObject o in Object.FindObjectsByType<WorldObject>(FindObjectsInactive.Include))
            {
                if (o != null && o.gameObject.scene.IsValid())
                {
                    result.Add(o.gameObject);
                }
            }

            return result.ToArray();
        }
    }
}
