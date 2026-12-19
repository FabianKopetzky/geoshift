using System.Collections.Generic;
using LowPolyWorldbuilder.Editor.Objects;
using LowPolyWorldbuilder.Objects;
using NUnit.Framework;
using UnityEngine;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>
    /// T-43 (BK-09): a bake after a terrain-only edit reuses the object registry; any change to the world's objects
    /// collects them again.
    /// </summary>
    public class ObjectRegistryCacheTests
    {
        private WorldAsset _asset;
        private readonly List<GameObject> _objects = new List<GameObject>();

        [SetUp]
        public void SetUp()
        {
            _asset = ScriptableObject.CreateInstance<WorldAsset>();
            ObjectRegistryCache.instance.Invalidate();
        }

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject go in _objects)
            {
                if (go != null)
                {
                    Object.DestroyImmediate(go);
                }
            }

            _objects.Clear();
            Object.DestroyImmediate(_asset);
            ObjectRegistryCache.instance.Invalidate();
        }

        private WorldObject Add(Vector3 position)
        {
            var go = new GameObject("Cached Rock");
            go.transform.position = position;
            _objects.Add(go);
            return go.AddComponent<WorldObject>();
        }

        [Test]
        public void TheRegistryIsReusedUntilAnObjectChanges()
        {
            var objects = new List<WorldObject> { Add(Vector3.zero), Add(new Vector3(5f, 0f, 0f)), Add(new Vector3(0f, 0f, 9f)) };
            ObjectRegistryCache cache = ObjectRegistryCache.instance;
            Assert.That(cache.IsCurrent(_asset, objects), Is.False, "never collected");

            cache.Remember(_asset, objects);
            Assert.That(cache.IsCurrent(_asset, objects), Is.True, "nothing changed: reuse");
            Assert.That(cache.IsCurrent(_asset, new List<WorldObject> { objects[2], objects[0], objects[1] }), Is.True, "order does not matter");

            objects[1].transform.position += Vector3.up; // moved by a script, without Undo
            Assert.That(cache.IsCurrent(_asset, objects), Is.False, "a moved object");
            cache.Remember(_asset, objects);
            Assert.That(cache.IsCurrent(_asset, objects), Is.True);

            objects[0].transform.localScale = Vector3.one * 2f;
            Assert.That(cache.IsCurrent(_asset, objects), Is.False, "a scaled object");
            cache.Remember(_asset, objects);

            var added = new List<WorldObject>(objects) { Add(new Vector3(20f, 0f, 20f)) };
            Assert.That(cache.IsCurrent(_asset, added), Is.False, "an added object");

            var swapped = new List<WorldObject> { objects[0], objects[1], Add(new Vector3(0f, 0f, 9f)) };
            Assert.That(cache.IsCurrent(_asset, swapped), Is.False, "the same count, another object");

            cache.Invalidate();
            Assert.That(cache.IsCurrent(_asset, objects), Is.False, "a recorded change or an import forgets everything");
        }
    }
}
