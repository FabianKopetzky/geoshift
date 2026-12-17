using System;
using UnityEditor;

namespace LowPolyWorldbuilder.Editor.Core
{
    /// <summary>
    /// Keeps a world's tile extent in step with its <see cref="WorldAsset.Tiles"/> across Unity undo and redo: the asset's
    /// tile list is restored by Unity, the native extent the mesher and tools read follows here. Attached to the world as
    /// a service when it loads, so it lives and dies with the context.
    /// </summary>
    public sealed class ExtentUndoSync : IDisposable
    {
        private readonly AuthoringContext _context;

        private ExtentUndoSync(AuthoringContext context)
        {
            _context = context;
            Undo.undoRedoPerformed += OnUndoRedo;
        }

        /// <summary>The world's sync service, created on first use.</summary>
        public static ExtentUndoSync Of(AuthoringContext context) => context.GetOrCreateService(c => new ExtentUndoSync(c));

        /// <summary>Stops listening to undo.</summary>
        public void Dispose() => Undo.undoRedoPerformed -= OnUndoRedo;

        private void OnUndoRedo()
        {
            if (_context.Asset != null && _context.SyncExtent())
            {
                SceneView.RepaintAll();
            }
        }
    }
}
