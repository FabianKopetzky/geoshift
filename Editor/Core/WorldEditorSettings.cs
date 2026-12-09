using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Core
{
    /// <summary>
    /// Project-wide editor options of the tool (T-22): what happens on entering Play Mode and on player builds, and the
    /// Streaming Preview's view distance. Stored in <c>ProjectSettings/LowPolyWorldbuilderEditor.asset</c> and shown on
    /// <i>Project Settings &gt; Low Poly Worldbuilder</i>.
    /// </summary>
    [FilePath("ProjectSettings/LowPolyWorldbuilderEditor.asset", FilePathAttribute.Location.ProjectFolder)]
    public sealed class WorldEditorSettings : ScriptableSingleton<WorldEditorSettings>
    {
        [SerializeField] private bool _bakeBeforePlayMode = true;
        [SerializeField] private bool _streamWorldScenes = true;
        [SerializeField] private bool _bakeOnBuild = true;
        [SerializeField] private float _previewViewDistanceScale = 1f;

        /// <summary>
        /// Bake changed chunks of the open worlds before entering Play Mode (BK-05). With an unchanged world this only
        /// hashes the chunks.
        /// </summary>
        public bool BakeBeforePlayMode { get => _bakeBeforePlayMode; set => Set(ref _bakeBeforePlayMode, value); }

        /// <summary>
        /// World Scenes without a World Bootstrap stream their baked world around the main camera in Play Mode and in
        /// builds (RT-05, product owner 2026-12-09); off keeps the authoring view in Play Mode and loads nothing in builds.
        /// </summary>
        public bool StreamWorldScenes { get => _streamWorldScenes; set => Set(ref _streamWorldScenes, value); }

        /// <summary>Bake the worlds a build uses before building (BK-06); off fails the build if an archive is missing.</summary>
        public bool BakeOnBuild { get => _bakeOnBuild; set => Set(ref _bakeOnBuild, value); }

        /// <summary>Scales the view distances of the Streaming Preview (UX-05), 0.1 to 2.</summary>
        public float PreviewViewDistanceScale { get => _previewViewDistanceScale; set => Set(ref _previewViewDistanceScale, Mathf.Clamp(value, 0.1f, 2f)); }

        private void Set<T>(ref T field, T value)
        {
            if (Equals(field, value))
            {
                return;
            }

            field = value;
            Save(true);
        }
    }
}
