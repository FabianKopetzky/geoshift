namespace LowPolyWorldbuilder.Editor
{
    /// <summary>
    /// Centralised UI strings of the editor (UX-14, T-42), English at launch. New UI takes its labels, tooltips and
    /// messages from here so a later localisation replaces one table; grouped by area.
    /// </summary>
    public static class UiText
    {
        /// <summary>Product name as shown in window titles.</summary>
        public const string Product = "Geoshift";

        /// <summary>Package updates (T-45).</summary>
        public static class Package
        {
            /// <summary>Shown when the package was not installed from a Git URL.</summary>
            public const string NotFromGit = "Geoshift was not installed from a Git URL. Update it in the Package Manager.";

            /// <summary>Dialog button.</summary>
            public const string Ok = "OK";

            /// <summary>The update failed ({0} = reason).</summary>
            public const string Failed = "Update failed: {0}";

            /// <summary>No newer release ({0} = version).</summary>
            public const string UpToDate = "Already the newest version ({0}).";

            /// <summary>Updated ({0} = old, {1} = new version).</summary>
            public const string Updated = "Updated from {0} to {1}. The next bake rebuilds the whole world once.";
        }

        /// <summary>The World window.</summary>
        public static class World
        {
            /// <summary>Window title.</summary>
            public const string Title = "World";

            /// <summary>Shown when the open scenes contain no world.</summary>
            public const string NoWorld = "No world in the open scenes.";

            /// <summary>Button that starts the world setup wizard.</summary>
            public const string NewWorld = "New World…";

            /// <summary>Shown while a world is being loaded.</summary>
            public const string Loading = "Loading world…";

            /// <summary>Status chip: everything is saved.</summary>
            public const string Saved = "Saved";

            /// <summary>Status chip: unsaved changes ({0} = terrain tiles, {1} = foliage tiles).</summary>
            public const string Unsaved = "Unsaved: {0} terrain, {1} foliage tiles";

            /// <summary>Status chip: unsaved zones or protection volumes only.</summary>
            public const string UnsavedOther = "Unsaved changes";

            /// <summary>Status chip while a job runs.</summary>
            public const string Busy = "Working…";

            /// <summary>Save button.</summary>
            public const string Save = "Save";

            /// <summary>Save button tooltip.</summary>
            public const string SaveTooltip = "Saves the scene and the world data together (Ctrl+S does the same).";

            /// <summary>Active tool card when no world tool is active.</summary>
            public const string NoToolActive = "No world tool active — pick one below.";

            /// <summary>Hint under the active tool name.</summary>
            public const string ToolHint = "Click again or press Esc to leave the tool.";

            /// <summary>Header of the tool settings.</summary>
            public const string ToolSettings = "Tool settings";

            /// <summary>Hint shown in a tab's settings area while a tool of another tab is active.</summary>
            public const string PickToolForSettings = "Pick a tool to see its settings.";
        }

        /// <summary>Tab names.</summary>
        public static class Tabs
        {
            /// <summary>Overview tab.</summary>
            public const string Overview = "Overview";

            /// <summary>Terrain tab.</summary>
            public const string Terrain = "Terrain";

            /// <summary>Materials tab.</summary>
            public const string Materials = "Materials";

            /// <summary>Foliage tab.</summary>
            public const string Foliage = "Foliage";

            /// <summary>Objects tab.</summary>
            public const string Objects = "Objects";

            /// <summary>World extent tab (add and remove tiles).</summary>
            public const string Extent = "World Extent";

            /// <summary>Zones tab.</summary>
            public const string Zones = "Zones";

            /// <summary>Map tab.</summary>
            public const string Map = "Map";

            /// <summary>Bake tab.</summary>
            public const string Bake = "Bake";

            /// <summary>Debug tab.</summary>
            public const string Debug = "Debug";
        }

        /// <summary>Tool group headings.</summary>
        public static class Groups
        {
            /// <summary>Basic sculpting.</summary>
            public const string Sculpt = "Sculpt";

            /// <summary>Shape tools.</summary>
            public const string Shape = "Shape";

            /// <summary>Detail and erosion tools.</summary>
            public const string Detail = "Detail";

            /// <summary>Selection and measuring.</summary>
            public const string Edit = "Select & measure";

            /// <summary>Brush paint tools.</summary>
            public const string Paint = "Paint";

            /// <summary>Area and automatic paint tools.</summary>
            public const string Automatic = "Fill & rules";

            /// <summary>View tools.</summary>
            public const string View = "View";

            /// <summary>Foliage brushes.</summary>
            public const string FoliageBrushes = "Brushes";

            /// <summary>Foliage editing.</summary>
            public const string FoliageEdit = "Edit";

            /// <summary>Object placement.</summary>
            public const string Place = "Place";

            /// <summary>Zone editing.</summary>
            public const string ZoneEdit = "Zones";

            /// <summary>Windows and commands.</summary>
            public const string More = "More";

            /// <summary>Extent tools group.</summary>
            public const string Expansion = "Expansion";

            /// <summary>World statistics.</summary>
            public const string Statistics = "Statistics";

            /// <summary>Validation.</summary>
            public const string Validation = "Validation";

            /// <summary>Hierarchy and team workflow.</summary>
            public const string Workflow = "Workflow";

            /// <summary>Autosave and recovery.</summary>
            public const string Autosave = "Autosave";
        }

        /// <summary>Brush settings.</summary>
        public static class Brush
        {
            /// <summary>Foldout title.</summary>
            public const string SymmetryAndPressure = "Symmetry & pen pressure";

            /// <summary>Symmetry mode field.</summary>
            public const string Symmetry = "Symmetry";

            /// <summary>Symmetry mode tooltip.</summary>
            public const string SymmetryTooltip = "Every dab is repeated mirrored across X, Z or a vertical plane, or rotated N times around the centre.";

            /// <summary>Plane angle field.</summary>
            public const string PlaneAngle = "Plane angle (°)";

            /// <summary>Radial copies field.</summary>
            public const string RadialCopies = "Radial copies";

            /// <summary>Symmetry centre field.</summary>
            public const string SymmetryCenter = "Centre";

            /// <summary>Centre-at-pivot button.</summary>
            public const string CenterAtPivot = "Centre at view pivot";

            /// <summary>Centre-at-pivot tooltip.</summary>
            public const string CenterAtPivotTooltip = "Moves the symmetry centre to the Scene view's pivot (frame a point with F first).";

            /// <summary>Pressure-to-size toggle.</summary>
            public const string PressureSize = "Pressure → size";

            /// <summary>Pressure-to-strength toggle.</summary>
            public const string PressureStrength = "Pressure → strength";

            /// <summary>Pressure minimum slider.</summary>
            public const string PressureMinimum = "At lightest pressure";

            /// <summary>Pressure tooltip.</summary>
            public const string PressureTooltip = "With a pen, pressure scales the brush between the lightest-pressure share and full. The mouse always paints at full pressure.";
        }

        /// <summary>Overview tab.</summary>
        public static class Overview
        {
            /// <summary>Chunk grid toggle.</summary>
            public const string ChunkGrid = "Chunk grid";

            /// <summary>World bounds toggle.</summary>
            public const string Bounds = "World bounds";

            /// <summary>Dirty tile toggle.</summary>
            public const string DirtyTiles = "Show unsaved tiles";

            /// <summary>Dirty tile tooltip.</summary>
            public const string DirtyTilesTooltip = "Outlines the terrain and foliage tiles with unsaved changes in the Scene view (only these files change on save).";

            /// <summary>Tidy hierarchy button.</summary>
            public const string TidyHierarchy = "Tidy hierarchy";

            /// <summary>Tidy hierarchy tooltip.</summary>
            public const string TidyHierarchyTooltip = "Moves placed objects and map markers under the World root (Objects, Markers) and keeps system objects hidden.";

            /// <summary>Group by category toggle.</summary>
            public const string GroupByCategory = "Group objects by prefab";

            /// <summary>Group by category tooltip.</summary>
            public const string GroupByCategoryTooltip = "Sorts placed objects into one child per source prefab under Objects (undoable).";

            /// <summary>Autosave toggle.</summary>
            public const string AutosaveOn = "Journal strokes for crash recovery";

            /// <summary>Autosave tooltip.</summary>
            public const string AutosaveTooltip = "After every completed stroke the changed tiles are written to a recovery folder next to the world data; after a crash they are offered back on the next load.";

            /// <summary>Recovery dialog title.</summary>
            public const string RecoverTitle = "Recover unsaved world edits?";

            /// <summary>Recovery dialog text ({0} = world, {1} = strokes, {2} = tiles, {3} = time).</summary>
            public const string RecoverMessage = "The editor closed unexpectedly while '{0}' had unsaved edits. {1} completed strokes in {2} tiles were journalled (last at {3}). Recover them?";

            /// <summary>Recover button.</summary>
            public const string Recover = "Recover";

            /// <summary>Discard button.</summary>
            public const string Discard = "Discard";
        }
    }
}
