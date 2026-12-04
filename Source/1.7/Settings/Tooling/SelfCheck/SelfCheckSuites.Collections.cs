using System.Collections.Concurrent;
using System.Collections.Generic;
using RimWorld;

namespace OverHaulers
{
    internal static partial class SelfCheckSuites
    {
        #region 1. COLLECTION CHECKS

        /// <summary>Verifies factor restoration order across repeated removals and foreign list changes.</summary>
        private static void CheckNeutralizedFactorRestoration(SelfCheckContext ctx)
        {
            PawnCapacityFactor a = new PawnCapacityFactor();
            PawnCapacityFactor b = new PawnCapacityFactor();
            PawnCapacityFactor c = new PawnCapacityFactor();
            PawnCapacityFactor d = new PawnCapacityFactor();
            PawnCapacityFactor foreign = new PawnCapacityFactor();
            List<PawnCapacityFactor> factors = new List<PawnCapacityFactor> { a, b, c, d };
            List<IntegrationPipeline.NeutralizedFactor> removed = new List<IntegrationPipeline.NeutralizedFactor>();

            IntegrationPipeline.RemoveNeutralizedFactor(factors, 3, removed);
            IntegrationPipeline.RemoveNeutralizedFactor(factors, 1, removed);
            IntegrationPipeline.RestoreNeutralizedFactors(factors, removed);
            Expect.True(factors.Count == 4 && ReferenceEquals(factors[0], a) && ReferenceEquals(factors[1], b) &&
                ReferenceEquals(factors[2], c) && ReferenceEquals(factors[3], d), "original factor order must be restored");

            IntegrationPipeline.RemoveNeutralizedFactor(factors, 1, removed);
            factors.Insert(0, foreign);
            IntegrationPipeline.RemoveNeutralizedFactor(factors, 2, removed);
            IntegrationPipeline.RestoreNeutralizedFactors(factors, removed);
            Expect.True(factors.Count == 5 && ReferenceEquals(factors[0], foreign) && ReferenceEquals(factors[1], a) &&
                ReferenceEquals(factors[2], b) && ReferenceEquals(factors[3], c) && ReferenceEquals(factors[4], d),
                "repeated neutralization must preserve foreign additions and original factor order");

            factors.Clear();
            factors.Add(a);
            factors.Add(b);
            factors.Add(c);
            IntegrationPipeline.RemoveNeutralizedFactor(factors, 1, removed);
            factors.Clear();
            factors.Add(foreign);
            IntegrationPipeline.RestoreNeutralizedFactors(factors, removed);
            Expect.True(factors.Count == 2 && ReferenceEquals(factors[0], foreign) && ReferenceEquals(factors[1], b),
                "missing anchors must not resurrect factors removed by another mod");

            factors.Clear();
            factors.Add(a);
            factors.Add(b);
            factors.Add(a);
            factors.Add(c);
            IntegrationPipeline.RemoveNeutralizedFactor(factors, 1, removed);
            IntegrationPipeline.RemoveNeutralizedFactor(factors, 2, removed);
            IntegrationPipeline.RestoreNeutralizedFactors(factors, removed);
            Expect.True(factors.Count == 4 && ReferenceEquals(factors[0], a) && ReferenceEquals(factors[1], b) &&
                ReferenceEquals(factors[2], a) && ReferenceEquals(factors[3], c),
                "repeated factor references must retain their original positions");
        }

        /// <summary>Verifies reset accounting when an invalidation producer has reserved a slot but not yet enqueued.</summary>
        private static void CheckDeferredInvalidationReset(SelfCheckContext ctx)
        {
            ConcurrentQueue<int> queue = new ConcurrentQueue<int>();
            queue.Enqueue(1);
            int reservations = 2;

            PawnDataRegistry.DiscardDeferredInvalidations(queue, ref reservations);
            Expect.Equal(1, reservations, "reset must retain the in-flight reservation");
            Expect.True(queue.IsEmpty, "reset must discard queued invalidations");

            queue.Enqueue(2);
            PawnDataRegistry.DiscardDeferredInvalidations(queue, ref reservations);
            Expect.Equal(0, reservations, "a late enqueue must be counted until it is discarded");
            Expect.True(queue.IsEmpty, "late invalidation must be discarded");
        }

        /// <summary>
        /// Verifies the unique list rejects nulls and duplicates, preserves insertion order, merges, clears and enumerates correctly.
        /// </summary>
        /// <param name="ctx">Receives skip reasons and informative notes for this check.</param>
        private static void CheckUniqueList(SelfCheckContext ctx)
        {
            UniqueList<string> list = new UniqueList<string>();
            Expect.True(list.Add("b"), "first add");
            Expect.True(list.Add("a"), "second add");
            Expect.True(!list.Add("b"), "duplicate add must be rejected");
            Expect.True(!list.Add(null), "null add must be rejected");
            Expect.Equal(2, list.Count, "count after adds");
            Expect.Equal("b", list[0], "insertion order [0]");
            Expect.Equal("a", list[1], "insertion order [1]");

            UniqueList<int> target = new UniqueList<int>();
            target.Add(1);
            target.Add(2);
            UniqueList<int> source = new UniqueList<int>();
            source.Add(2);
            source.Add(3);
            target.AddRangeFromUniqueList(source);
            target.AddRangeFromUniqueList(null);
            Expect.Equal(3, target.Count, "count after AddRangeFromUniqueList");

            List<int> seen = new List<int>();
            foreach (int value in target) seen.Add(value);
            Expect.True(seen.Count == 3 && seen[0] == 1 && seen[1] == 2 && seen[2] == 3, "enumeration order");

            target.Clear();
            Expect.Equal(0, target.Count, "count after clear");
            Expect.True(target.Add(2), "re-adding after clear");

            UniqueList<int> expanded = new UniqueList<int>();
            for (int i = 0; i < 32; i++)
            {
                Expect.True(expanded.Add(i), "add beyond initial capacity at index " + i);
            }

            Expect.Equal(32, expanded.Count, "count after automatic backing storage growth");
            Expect.True(!expanded.Add(0), "duplicate rejection after backing storage growth");
            Expect.Equal(31, expanded[31], "insertion order after backing storage growth");
        }

        #endregion
    }
}
