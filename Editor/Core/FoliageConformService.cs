using System;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Foliage;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Editor.Core
{
    /// <summary>
    /// Terrain following in the editor (T-26, FO-13): when a terrain stroke ends (<see cref="FieldUndoStack.StrokeRecorded"/>),
    /// the world's foliage inside the changed bounds is conformed with a <see cref="FoliageConformer"/>. The foliage changes
    /// join the stroke's undo group, so one undo restores both terrain and foliage. Material painting ends strokes too: the
    /// surface has not moved then, so instances only refresh their ground material (product owner, 2026-12-11). Off for the
    /// session with <see cref="FoliagePaintSettings.UpdateOnSculpt"/>, or per type with <see cref="FoliageType.FollowTerrain"/>.
    /// </summary>
    public sealed class FoliageConformService : IDisposable
    {
        private readonly AuthoringContext _context;
        private readonly FoliageConformer _conformer = new FoliageConformer();
        private readonly Action<FoliageGrid, int2> _beforeTileWrite;
        private FieldUndoStack _stack;
        private FoliageUndoStack _undo;
        private bool _disposed;

        private FoliageConformService(AuthoringContext context)
        {
            _context = context;
            _beforeTileWrite = (grid, tile) => _undo?.BeforeTileWrite(grid, tile);
        }

        /// <summary>The world's service (created on first use, disposed with the context).</summary>
        public static FoliageConformService Of(AuthoringContext context) => context.GetOrCreateService(c => new FoliageConformService(c));

        /// <summary>Counts of the last conformance.</summary>
        public FoliageConformStats LastStats => _conformer.LastStats;

        /// <summary>Follows the strokes of <paramref name="stack"/> (the world's terrain undo stack).</summary>
        public void Attach(FieldUndoStack stack)
        {
            if (_stack != null)
            {
                _stack.StrokeRecorded -= OnStrokeRecorded;
            }

            _stack = stack;
            if (stack != null)
            {
                stack.StrokeRecorded += OnStrokeRecorded;
            }
        }

        /// <summary>
        /// Conforms the foliage inside <paramref name="bounds"/> now and records it in the world's foliage undo stack as a
        /// step named <paramref name="undoName"/>, joining Unity's current undo group when <paramref name="joinGroup"/> is set.
        /// </summary>
        /// <returns>Instances moved or removed.</returns>
        public int Conform(Aabb bounds, string undoName, bool joinGroup)
        {
            if (_disposed || _context.Foliage.Count == 0)
            {
                return 0;
            }

            _context.Field.CommitEdits();
            _undo = FoliageUndoStack.Of(_context);
            bool own = !_undo.IsRecording;
            if (own)
            {
                _undo.BeginRecording();
            }

            int changed = _conformer.Conform(_context.Field, _context.Foliage, bounds, _beforeTileWrite);
            if (own)
            {
                _undo.EndRecording(undoName, joinGroup);
            }

            _undo = null;
            return changed;
        }

        private void OnStrokeRecorded(Aabb bounds, string name)
        {
            if (BrushSession.instance.Foliage.UpdateOnSculpt)
            {
                Conform(bounds, name, true);
            }
        }

        /// <summary>Stops following strokes and frees the conformer.</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Attach(null);
            _conformer.Dispose();
        }
    }
}
