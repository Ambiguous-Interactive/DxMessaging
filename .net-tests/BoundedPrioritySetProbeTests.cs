namespace DxMessaging.Tests.Runtime.Core
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using NUnit.Framework;

    /// <summary>
    /// Research probe for #503: a 64-bit word covers priorities 0..63, and a sorted set carries
    /// every other int. The probe is test-only; it measures the bounded path and the general
    /// fallback without changing production priority storage.
    /// </summary>
    public sealed class BoundedPrioritySetProbeTests
    {
        private const int BitsetLimit = 64;

        [Test]
        public void BoundedPrioritiesStayAllocationFree()
        {
            PrioritySet set = new();
            for (int warmup = 0; warmup < 2; ++warmup)
            {
                for (int priority = 0; priority < BitsetLimit; ++priority)
                {
                    set.Add(priority);
                }
                for (int priority = 0; priority < BitsetLimit; ++priority)
                {
                    set.Remove(priority);
                }
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int priority = 0; priority < BitsetLimit; ++priority)
            {
                set.Add(priority);
            }
            int contained = 0;
            for (int priority = 0; priority < BitsetLimit; ++priority)
            {
                if (set.Contains(priority))
                {
                    ++contained;
                }
            }
            int boundedCount = set.BoundedCount;
            for (int priority = 0; priority < BitsetLimit; ++priority)
            {
                set.Remove(priority);
            }
            long after = GC.GetAllocatedBytesForCurrentThread();

            Assert.AreEqual(0, after - before, "The bounded bitset path must not allocate.");
            Assert.AreEqual(BitsetLimit, contained);
            Assert.AreEqual(BitsetLimit, boundedCount);
            Assert.AreEqual(0, set.Count);
        }

        [Test]
        public void FallbackHandlesOutsidePrioritiesInAscendingOrder()
        {
            PrioritySet set = new();
            int[] values = { int.MaxValue, -1, 64, int.MinValue, 0 };
            foreach (int value in values)
            {
                set.Add(value);
            }

            Assert.AreEqual(values.Length, set.Count);
            foreach (int value in values)
            {
                Assert.IsTrue(set.Contains(value));
            }
            CollectionAssert.AreEqual(new[] { int.MinValue, -1, 0, 64, int.MaxValue }, new List<int>(set));

            set.Remove(64);
            set.Remove(64);
            set.Remove(-1);
            Assert.IsFalse(set.Contains(64));
            Assert.IsFalse(set.Contains(-1));
            Assert.AreEqual(3, set.Count);
        }

        [Test]
        public void DuplicateBoundedAndFallbackAddsAreIdempotent()
        {
            PrioritySet set = new();
            set.Add(0);
            set.Add(0);
            set.Add(63);
            set.Add(63);
            set.Add(-2);
            set.Add(-2);
            set.Add(100);
            set.Add(100);
            Assert.AreEqual(4, set.Count);

            set.Remove(0);
            set.Remove(0);
            Assert.AreEqual(3, set.Count);
            Assert.IsFalse(set.Contains(0));
        }

        private sealed class PrioritySet : IEnumerable<int>
        {
            private ulong _bits;
            private SortedSet<int> _fallback;

            internal int Count { get; private set; }

            internal int BoundedCount
            {
                get
                {
                    int count = 0;
                    ulong bits = _bits;
                    while (bits != 0)
                    {
                        bits &= bits - 1;
                        ++count;
                    }
                    return count;
                }
            }

            internal void Add(int priority)
            {
                if ((uint)priority < BitsetLimit)
                {
                    ulong mask = 1UL << priority;
                    if ((_bits & mask) == 0)
                    {
                        _bits |= mask;
                        ++Count;
                    }
                    return;
                }

                _fallback ??= new SortedSet<int>();
                if (_fallback.Add(priority))
                {
                    ++Count;
                }
            }

            internal void Remove(int priority)
            {
                if ((uint)priority < BitsetLimit)
                {
                    ulong mask = 1UL << priority;
                    if ((_bits & mask) != 0)
                    {
                        _bits &= ~mask;
                        --Count;
                    }
                    return;
                }

                if (_fallback != null && _fallback.Remove(priority))
                {
                    --Count;
                }
            }

            internal bool Contains(int priority)
            {
                if ((uint)priority < BitsetLimit)
                {
                    return (_bits & (1UL << priority)) != 0;
                }
                return _fallback != null && _fallback.Contains(priority);
            }

            public IEnumerator<int> GetEnumerator()
            {
                if (_fallback != null)
                {
                    foreach (int priority in _fallback)
                    {
                        if (priority < 0)
                        {
                            yield return priority;
                        }
                    }
                }
                for (int priority = 0; priority < BitsetLimit; ++priority)
                {
                    if ((_bits & (1UL << priority)) != 0)
                    {
                        yield return priority;
                    }
                }
                if (_fallback != null)
                {
                    foreach (int priority in _fallback)
                    {
                        if (BitsetLimit <= priority)
                        {
                            yield return priority;
                        }
                    }
                }
            }

            IEnumerator IEnumerable.GetEnumerator()
            {
                return GetEnumerator();
            }
        }
    }
}
