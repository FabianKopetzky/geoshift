using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Core
{
    /// <summary>
    /// Small object Unity's undo system records instead of the terrain data (Implementation Tickets 3.7): one integer
    /// revision. <see cref="FieldUndoStack"/> holds the actual brick deltas.
    /// </summary>
    public sealed class WorldUndoProxy : ScriptableObject
    {
        /// <summary>Revision of the field this proxy state belongs to.</summary>
        public int Revision;
    }
}
