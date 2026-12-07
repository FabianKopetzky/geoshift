using System.IO;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Data;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Samples.Tickets
{
    /// <summary>
    /// T-07 demo: a world of 64 m tiles loaded through an <see cref="AuthoringContext"/>, the same object the editor
    /// host creates for the <c>World</c> root. Tile (0, -1) is flat at 16 m, the others at 0 m. The terrain ends with an
    /// open edge at the extent border. "Add tile" expands the world: new tiles start flat at the base height and blend
    /// into their neighbours. For the editor workflow use <i>Tools > Low Poly Worldbuilder > New World...</i>.
    /// </summary>
    public sealed class T07ExtentDemo : MonoBehaviour
    {
        private static readonly int2[] Expansion = { new int2(-1, 0), new int2(0, 0), new int2(1, -1), new int2(1, 0) };

        private WorldAsset _asset;
        private AuthoringContext _context;
        private int _added;

        private void Start()
        {
            _asset = ScriptableObject.CreateInstance<WorldAsset>();
            _asset.name = "ExtentDemo";
            _asset.TileSize = 64;
            _asset.Jitter = 0.5f;
            _asset.GroundBrickY = -1;
            _asset.SetTileRect(new int2(-1, -1), new int2(0, -1));
            string folder = Path.Combine(Application.temporaryCachePath, "LPW_T07", _asset.DataFolderName);
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, true);
            }

            using (var scope = new NativeScope("T07Setup"))
            using (var storage = new WorldStorage(_asset, new WorldDataStore(folder)))
            {
                TerrainField field = storage.CreateField(scope);
                TileOperations.FillFlat(field, new int2(-1, -1), _asset.TileSizeBricks, 0f, SyntheticTerrainSource.GrassMaterial);
                TileOperations.FillFlat(field, new int2(0, -1), _asset.TileSizeBricks, 16f, SyntheticTerrainSource.RockMaterial);
                storage.SaveAll(field);
                field.Dispose();
            }

            _context = new AuthoringContext(_asset, folder, transform, WorldResources.Load().TerrainShader);

            // Two expansions right away, so the capture shows the blend.
            AddNextTile();
            AddNextTile();

            Camera cam = Camera.main;
            if (cam != null)
            {
                cam.transform.position = new Vector3(110f, 85f, 120f);
                cam.transform.LookAt(new Vector3(-16f, 0f, -16f));
                cam.farClipPlane = 2000f;
            }
        }

        private void Update()
        {
            Camera cam = Camera.main;
            _context?.Update(cam != null ? (float3)cam.transform.position : float3.zero);
        }

        private void AddNextTile()
        {
            if (_added < Expansion.Length)
            {
                _context.AddTile(Expansion[_added++]);
            }
        }

        private void OnGUI()
        {
            GUILayout.BeginArea(new Rect(10, 10, 380, 120), GUI.skin.box);
            GUILayout.Label($"T-07 extent: {_asset.Tiles.Count} tiles of {_asset.TileWorldSize:F0} m, {_context.MeshView.TriangleCount:N0} triangles");
            GUILayout.Label("New tiles start flat at 0 m and blend into existing neighbours.");
            using (new GUILayout.HorizontalScope())
            {
                GUI.enabled = _added < Expansion.Length;
                if (GUILayout.Button("Add tile"))
                {
                    AddNextTile();
                }

                GUI.enabled = true;
            }

            GUILayout.EndArea();
        }

        private void OnDestroy()
        {
            _context?.Dispose();
            Destroy(_asset);
        }
    }
}
