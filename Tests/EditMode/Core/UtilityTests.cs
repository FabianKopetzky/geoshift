using System;
using System.Collections.Generic;
using System.Threading;
using LowPolyWorldbuilder.Core;
using NUnit.Framework;
using Unity.Collections;
using UnityEngine.TestTools.Constraints;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace LowPolyWorldbuilder.Tests
{
    public class UtilityTests
    {
        private sealed class Item
        {
            public int Uses;
        }

        [Test]
        public void PoolReusesInstances()
        {
            int destroyed = 0;
            var pool = new ObjectPool<Item>(() => new Item(), i => i.Uses++, null, _ => destroyed++, 4, 2);
            Item a = pool.Get();
            pool.Release(a);
            Item b = pool.Get();
            Assert.That(b, Is.SameAs(a));
            Assert.That(b.Uses, Is.EqualTo(2));
            Assert.That(pool.CountAll, Is.EqualTo(1));
            Assert.That(pool.CountActive, Is.EqualTo(1));

            Item c = pool.Get();
            Item d = pool.Get();
            pool.Release(b);
            pool.Release(c);
            pool.Release(d); // exceeds maxInactive = 2
            Assert.That(destroyed, Is.EqualTo(1));
            Assert.That(pool.CountInactive, Is.EqualTo(2));
            pool.Clear();
            Assert.That(pool.CountAll, Is.EqualTo(0));
            Assert.That(destroyed, Is.EqualTo(3));
        }

        [Test]
        public void PoolGetReleaseDoesNotAllocateAfterWarmUp()
        {
            var pool = new ObjectPool<Item>(() => new Item());
            pool.Prewarm(8);
            Assert.That(() =>
            {
                for (int i = 0; i < 100; i++)
                {
                    Item x = pool.Get();
                    Item y = pool.Get();
                    pool.Release(x);
                    pool.Release(y);
                }
            }, Is.Not.AllocatingGCMemory());
        }

        [Test]
        public void MinHeapPopsInPriorityOrderAndIsStable()
        {
            var heap = new MinHeap<int>(4);
            var rng = new Rng(5);
            var expected = new List<(float, int)>();
            for (int i = 0; i < 1000; i++)
            {
                float priority = rng.NextInt(0, 50); // many ties
                heap.Push(i, priority);
                expected.Add((priority, i));
            }

            expected.Sort((a, b) => a.Item1 != b.Item1 ? a.Item1.CompareTo(b.Item1) : a.Item2.CompareTo(b.Item2));
            foreach ((float priority, int item) in expected)
            {
                Assert.That(heap.TryPop(out int popped, out float p));
                Assert.That(popped, Is.EqualTo(item));
                Assert.That(p, Is.EqualTo(priority));
            }

            Assert.That(heap.TryPop(out _, out _), Is.False);
            Assert.Throws<InvalidOperationException>(() => heap.Pop());
        }

        [Test]
        public void MinHeapRemoveAllAndReprioritize()
        {
            var heap = new MinHeap<int>();
            for (int i = 0; i < 100; i++)
            {
                heap.Push(i, i);
            }

            Predicate<int> odd = v => (v & 1) == 1;
            Assert.That(heap.RemoveAll(odd), Is.EqualTo(50));
            heap.Reprioritize(v => -v); // largest first now
            Assert.That(heap.Pop(), Is.EqualTo(98));
            Assert.That(heap.Pop(), Is.EqualTo(96));
            Assert.That(heap.Count, Is.EqualTo(48));
        }

        [Test]
        public void MinHeapDoesNotAllocateWithinCapacity()
        {
            var heap = new MinHeap<int>(256);
            Assert.That(() =>
            {
                for (int i = 0; i < 200; i++)
                {
                    heap.Push(i, 200 - i);
                }

                while (heap.TryPop(out _, out _))
                {
                }
            }, Is.Not.AllocatingGCMemory());
        }

        [Test]
        public void FrameBudgetTracksTime()
        {
            var zero = new FrameBudget(0.0);
            zero.BeginFrame();
            Assert.That(zero.IsExhausted);

            var budget = new FrameBudget(10000.0);
            budget.BeginFrame();
            Assert.That(budget.HasTimeLeft);
            Thread.Sleep(5);
            Assert.That(budget.ElapsedMilliseconds, Is.GreaterThanOrEqualTo(4.0));
            Assert.That(budget.RemainingMilliseconds, Is.LessThan(10000.0));

            budget.BudgetMilliseconds = 1.0;
            Assert.That(budget.IsExhausted);
        }

        [Test]
        public unsafe void NativeScopeTracksAndDetectsLeaks()
        {
            using (var scope = new NativeScope("Test"))
            {
                NativeArray<int> array = scope.AllocateArray<int>(256, Allocator.Persistent, "Test.Array");
                void* block = scope.Malloc(1024, 16, Allocator.Persistent, "Test.Raw", true);
                Assert.That(scope.LiveAllocationCount, Is.EqualTo(2));
                Assert.That(scope.LiveBytes, Is.EqualTo(256 * 4 + 1024));
                Assert.That(scope.GetTagStats()[0].Tag, Is.EqualTo("Test.Array"));

                // Deliberate leak: the scope must notice.
                InvalidOperationException leak = Assert.Throws<InvalidOperationException>(scope.AssertNoLeaks);
                StringAssert.Contains("Test.Raw", leak.Message);

                scope.Free(ref array);
                scope.Free(block);
                Assert.That(array.IsCreated, Is.False);
                Assert.DoesNotThrow(scope.AssertNoLeaks);
                Assert.That(scope.PeakBytes, Is.EqualTo(256 * 4 + 1024));

                // Double free and foreign pointers are rejected.
                var freed = (IntPtr)block;
                Assert.Throws<InvalidOperationException>(() => scope.Free((void*)freed));
            }
        }

        [Test]
        public unsafe void NativeScopeTrackUntrack()
        {
            var scope = new NativeScope("Track");
            var external = new NativeArray<byte>(64, Allocator.Persistent);
            void* key = Unity.Collections.LowLevel.Unsafe.NativeArrayUnsafeUtility.GetUnsafeBufferPointerWithoutChecks(external);
            scope.Track(key, 64, Allocator.Persistent, "External");
            Assert.That(scope.LiveBytes, Is.EqualTo(64));
            scope.Untrack(key);
            external.Dispose();
            scope.AssertNoLeaks();
            scope.Dispose();
        }
    }
}
