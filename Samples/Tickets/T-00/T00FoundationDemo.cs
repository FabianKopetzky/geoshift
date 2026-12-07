using LowPolyWorldbuilder.Core;
using UnityEngine;

namespace LowPolyWorldbuilder.Samples.Tickets
{
    /// <summary>
    /// T-00 demo: shows that the skeleton is wired up (tool root, WorldResources asset, world registry, logging).
    /// Uses only public API, like any game code would.
    /// </summary>
    public sealed class T00FoundationDemo : MonoBehaviour
    {
        private WorldResources _resources;

        private void Start()
        {
            _resources = WorldResources.Load();
            WorldLog.Info("Demo", "T-00 foundation demo started. WorldResources loaded: " + (_resources != null));
        }

        private void OnGUI()
        {
            GUILayout.BeginArea(new Rect(10, 10, 460, 140), GUI.skin.box);
            GUILayout.Label("Low Poly Worldbuilder - T-00 Foundation");
#if UNITY_EDITOR
            GUILayout.Label("Tool root: " + PackagePaths.ToolRoot);
#endif
            GUILayout.Label("WorldResources loaded: " + (_resources != null));
            GUILayout.Label("Registered worlds: " + WorldManager.Instances.Count);
            GUILayout.EndArea();
        }
    }
}
