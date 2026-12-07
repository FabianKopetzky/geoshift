using System.IO;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Data;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Materials;
using LowPolyWorldbuilder.Terrain.Meshing;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Samples.Tickets
{
    /// <summary>
    /// T-06 demo: generates a 256 × 256 m world, saves it as 128 m tiles to a temporary data folder, loads it into a
    /// fresh field and shows the reloaded field. The overlay compares content hashes and lists the tile files. "Carve and
    /// save dirty" edits one spot and writes only the affected tile.
    /// </summary>
    public sealed class T06StorageDemo : MonoBehaviour
    {
        private NativeScope _scope;
        private WorldAsset _asset;
        private WorldStorage _storage;
        private TerrainField _field;
        private PaletteBinder _palette;
        private Material _material;
        private FieldMeshView _view;
        private ulong _savedHash;
        private ulong _loadedHash;
        private string _status = "";
        private int _carves;

        private void Start()
        {
            _scope = new NativeScope("T06Demo");
            _asset = ScriptableObject.CreateInstance<WorldAsset>();
            _asset.name = "DemoWorld";
            _asset.TileSize = 128;
            _asset.GroundBrickY = -2;
            string folder = Path.Combine(Application.temporaryCachePath, "LPW_T06", _asset.DataFolderName);
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, true);
            }

            _storage = new WorldStorage(_asset, new WorldDataStore(folder));

            // Generate and save.
            TerrainField source = _storage.CreateField(_scope, 8192);
            SyntheticTerrainSource terrain = SyntheticTerrainSource.Create(7u, 128f, 1, Allocator.Persistent);
            terrain.SolidGround = true;
            terrain.GroundY = -16f;
            terrain.HillAmplitude = 22f;
            terrain.HillWavelength = 70f;
            try
            {
                FieldGenerator.Generate(source, terrain, terrain.BrickBounds(1f, source.BrickSize));
            }
            finally
            {
                terrain.Dispose();
            }

            _savedHash = source.ComputeContentHash();
            int tiles = _storage.SaveAll(source);
            source.Dispose();

            // Load into a fresh field and show it.
            _field = _storage.CreateField(_scope, 8192);
            _storage.LoadAll(_field);
            _loadedHash = _field.ComputeContentHash();
            _storage.Attach(_field);
            _status = $"Saved and reloaded {tiles} tiles.";

            _palette = new PaletteBinder();
            _material = new Material(WorldResources.Load().TerrainShader);
            _material.SetFloat("_ShadingStyle", (float)ShadingStyle.Faceted);
            _view = new FieldMeshView(_field, transform, new FieldMeshViewSettings
            {
                Material = _material,
                Mesh = new MeshSettings { Jitter = 0.5f, Seed = 1u },
                MaxSectionsPerFrame = 512,
                HideFlags = HideFlags.DontSave,
            });
            _view.MarkAllDirty();

            Camera cam = Camera.main;
            if (cam != null)
            {
                cam.transform.SetPositionAndRotation(new Vector3(0f, 150f, -230f), Quaternion.Euler(32f, 0f, 0f));
                cam.farClipPlane = 3000f;
            }
        }

        private void Update()
        {
            Camera cam = Camera.main;
            _view?.Update(cam != null ? (float3)cam.transform.position : float3.zero);
        }

        private void CarveAndSave()
        {
            _carves++;
            var center = new float3(-100f + _carves * 23f % 200f, 0f, 30f);
            for (int z = -6; z <= 6; z++)
            {
                for (int y = -20; y <= 30; y++)
                {
                    for (int x = -6; x <= 6; x++)
                    {
                        if (x * x + z * z <= 36)
                        {
                            _field.SetVoxel((int3)center + new int3(x, y, z), Voxel.FromDistance(2f, 0));
                        }
                    }
                }
            }

            _field.CommitEdits();
            _storage.CollectChanges();
            int dirty = _storage.Store.DirtyTiles.Count;
            int written = _storage.SaveDirty();
            _status = $"Carved at {center.xz}: {dirty} dirty tile(s), {written} written.";
        }

        private void OnGUI()
        {
            GUILayout.BeginArea(new Rect(10, 10, 460, 330), GUI.skin.box);
            GUILayout.Label("T-06 world data store");
            GUILayout.Label($"Hash before save: {_savedHash:X16}");
            GUILayout.Label($"Hash after load:  {_loadedHash:X16}  {(_savedHash == _loadedHash ? "(identical)" : "(DIFFERENT)")}");
            GUILayout.Label(_status);
            if (GUILayout.Button("Carve and save dirty"))
            {
                CarveAndSave();
            }

            if (_storage != null && Directory.Exists(_storage.Store.TerrainFolder))
            {
                foreach (string file in Directory.GetFiles(_storage.Store.TerrainFolder))
                {
                    GUILayout.Label($"{Path.GetFileName(file)}  {new FileInfo(file).Length / 1024f:F1} KB");
                }
            }

            GUILayout.EndArea();
        }

        private void OnDestroy()
        {
            _view?.Dispose();
            _storage?.Dispose();
            _field?.Dispose();
            _palette?.Dispose();
            Destroy(_material);
            Destroy(_asset);
            _scope?.Dispose();
        }
    }
}
