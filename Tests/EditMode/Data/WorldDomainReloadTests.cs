using System.Collections;
using System.IO;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Data;
using LowPolyWorldbuilder.Terrain.Fields;
using NUnit.Framework;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-06 gate: create a world asset, fill, save, domain reload, load, compare the field hash.</summary>
    public class WorldDomainReloadTests
    {
        private const string Folder = "Assets/LPWTestTemp";
        private const string AssetPath = Folder + "/ReloadWorld.asset";
        private const string HashKey = "LPW.T06.Hash";

        [UnityTest]
        public IEnumerator SavedWorldSurvivesDomainReload()
        {
            AssetDatabase.DeleteAsset(Folder);
            AssetDatabase.CreateFolder("Assets", "LPWTestTemp");

            var asset = ScriptableObject.CreateInstance<WorldAsset>();
            asset.TileSize = 128;
            asset.GroundBrickY = -2;
            AssetDatabase.CreateAsset(asset, AssetPath);
            Assert.That(asset.DataFolderName, Is.EqualTo("ReloadWorld.worlddata"));

            using (var scope = new NativeScope("T06Reload"))
            {
                var field = new TerrainField(scope, asset.VoxelSize, FieldConstants.BrickShift, 4096, asset.GroundBrickY);
                SyntheticTerrainSource terrain = SyntheticTerrainSource.Create(42u, 160f, 1, Allocator.Persistent);
                terrain.SolidGround = true;
                terrain.GroundY = -16f;
                try
                {
                    FieldGenerator.Generate(field, terrain, terrain.BrickBounds(1f, field.BrickSize));
                }
                finally
                {
                    terrain.Dispose();
                }

                using (var storage = new WorldStorage(asset, new WorldDataStore(asset.GetDataFolderPath())))
                {
                    storage.SaveAll(field);
                }

                SessionState.SetString(HashKey, field.ComputeContentHash().ToString());
                field.Dispose();
            }

            EditorUtility.RequestScriptReload();
            yield return new WaitForDomainReload();

            try
            {
                var reloadedAsset = AssetDatabase.LoadAssetAtPath<WorldAsset>(AssetPath);
                Assert.That(reloadedAsset, Is.Not.Null);
                using (var scope = new NativeScope("T06Reload"))
                using (var storage = new WorldStorage(reloadedAsset, new WorldDataStore(reloadedAsset.GetDataFolderPath())))
                {
                    TerrainField field = storage.CreateField(scope, 4096);
                    Assert.That(storage.LoadAll(field), Is.GreaterThan(1));
                    Assert.That(field.ComputeContentHash().ToString(), Is.EqualTo(SessionState.GetString(HashKey, "")));
                    field.Dispose();
                    Assert.That(scope.LiveAllocationCount, Is.Zero);
                }
            }
            finally
            {
                SessionState.EraseString(HashKey);
                string dataFolder = Path.GetFullPath(Path.Combine(Folder, "ReloadWorld.worlddata"));
                if (Directory.Exists(dataFolder))
                {
                    Directory.Delete(dataFolder, true);
                }

                AssetDatabase.DeleteAsset(Folder);
            }
        }
    }
}
