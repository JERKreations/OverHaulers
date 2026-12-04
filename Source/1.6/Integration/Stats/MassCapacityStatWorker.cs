using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using RimWorld;
using Verse;

namespace OverHaulers
{
    /// <summary>
    /// [INT-03] StatWorker for the native OverHaulers_CaravanMassCapacity stat.
    /// Handles stat evaluation, InfoCard explanation rendering, and hyperlinking when operating
    /// in native standalone presentation mode.
    /// Resides under Source\1.6\Integration\Stats\.
    /// </summary>
    public class MassCapacityStatWorker : StatWorker
    {
        #region 1. ISOLATED SNAPSHOT SOURCE

        private SnapshotTable isolatedSnapshotTable;

        /// <summary>Creates a worker with an isolated initial snapshot read; its fallback remains unchanged.</summary>
        internal static MassCapacityStatWorker CreateWithIsolatedSnapshotTable(SnapshotTable table)
        {
            if (table == null) throw new ArgumentNullException(nameof(table));
            return new MassCapacityStatWorker { isolatedSnapshotTable = table };
        }

        #endregion

        #region 2. STAT VISIBILITY & DEDUPLICATION GATE

        /// <summary>
        /// Determines whether the native mass capacity stat should be displayed on the target's InfoCard.
        /// When an external mod's stat is adopted, this is suppressed to eliminate duplicate rows on pawns.
        /// </summary>
        /// <param name="req">The stat request containing the target thing to evaluate.</param>
        /// <returns>True if the stat should be displayed; otherwise, false.</returns>
        public override bool ShouldShowFor(StatRequest req)
        {
            if (IntegrationPipeline.IsForeignStatAdopted)
            {
                return false;
            }

            if (req.HasThing && req.Thing is Pawn pawn)
            {
                return PawnDataRegistry.CanCarryCaravanMass(pawn);
            }
            return base.ShouldShowFor(req);
        }

        #endregion

        #region 3. NATIVE VALUE CALCULATION

        /// <summary>
        /// Calculates the unfinalized capacity from the registry; background hits use the last published final capacity.
        /// Background snapshot misses retain the existing baseline-resolution fallback.
        /// </summary>
        /// <param name="req">The stat request containing the pawn being evaluated.</param>
        /// <param name="applyPostProcess">Whether post-processing should be applied.</param>
        /// <returns>The calculated unfinalized mass capacity in kilograms.</returns>
        public override float GetValueUnfinalized(StatRequest req, bool applyPostProcess = true)
        {
            if (req.HasThing && req.Thing is Pawn pawn && pawn.thingIDNumber > 0)
            {
                // BREAKPOINT ANCHOR: Background Native Stat Snapshot
                bool isBackground = !UnityData.IsInMainThread;
                if (isBackground && TryReadFinalCapacity(pawn.thingIDNumber, out float finalCapacity))
                {
                    PerformanceTelemetry.RecordNativeStatBackgroundQuery(snapshotHit: true, eligible: true);
                    return finalCapacity;
                }

                bool eligible = PawnDataRegistry.CanCarryCaravanMass(pawn);
                if (isBackground)
                {
                    PerformanceTelemetry.RecordNativeStatBackgroundQuery(snapshotHit: false, eligible: eligible);
                }
                if (!eligible)
                {
                    return 0f;
                }

                // FAST-PATH: Bypass baseline resolution, locks, and BodySize if cache entry is fresh
                if (PawnDataRegistry.TryGetFreshSnapshot(pawn.thingIDNumber, out FreshMassSnapshot cached))
                {
                    return cached.FinalCapacity;
                }

                float baseline = SpeciesBaselineCalibration.ResolveSpeciesBaseline(pawn);
                return PawnDataRegistry.GetCapacity(pawn, baseline);
            }
            return base.GetValueUnfinalized(req, applyPostProcess);
        }

        #endregion

        #region 4. INFOCARD EXPLANATION BREAKDOWN

        /// <summary>
        /// Generates the complete anatomical report breakdown for the pawn's native InfoCard dialog.
        /// Formats vanilla's standard "Base value: N kg" line directly above the OverHaulers anatomical breakdown.
        /// </summary>
        /// <param name="req">The stat request containing the pawn for which the explanation is being generated.</param>
        /// <param name="numberSense">The number sense format requested by the game engine.</param>
        /// <returns>A formatted explanation breakdown detailing all biological systems and modifications.</returns>
        public override string GetExplanationUnfinalized(StatRequest req, ToStringNumberSense numberSense)
        {
            if (req.HasThing && req.Thing is Pawn pawn && pawn.thingIDNumber > 0 && PawnDataRegistry.CanCarryCaravanMass(pawn))
            {
                float baselineCapacity = SpeciesBaselineCalibration.ResolveSpeciesBaseline(pawn);
                string baseValueLine = "StatsReport_BaseValue".Translate() + ": " + this.stat.ValueToString(baselineCapacity, numberSense);

                MassCapacityModel detailedMassModel = DetailedModelRegistry.GetDetailedModel(pawn, baselineCapacity);
                string explanation = detailedMassModel?.Explanation ?? string.Empty;

                return string.IsNullOrEmpty(explanation)
                    ? baseValueLine
                    : baseValueLine + "\n\n" + explanation;
            }

            return base.GetExplanationUnfinalized(req, numberSense);
        }

        #endregion

        #region 5. INFOCARD HYPERLINK DISPATCH

        /// <summary>
        /// Retrieves clickable InfoCard hyperlinks for installed augmentations on the pawn.
        /// </summary>
        /// <param name="req">The stat request containing the target pawn.</param>
        /// <returns>An enumerable of Dialog_InfoCard.Hyperlink objects for installed augmentations.</returns>
        public override IEnumerable<Dialog_InfoCard.Hyperlink> GetInfoCardHyperlinks(StatRequest req)
        {
            return HyperlinkUtility.ResolveHyperlinks(req);
        }

        #endregion

        #region 6. SNAPSHOT READ

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool TryReadFinalCapacity(int pawnId, out float finalCapacity)
        {
            return isolatedSnapshotTable == null
                ? MassSnapshotCache.TryReadFinalCapacity(pawnId, out finalCapacity)
                : isolatedSnapshotTable.TryReadFinalCapacity(pawnId, out finalCapacity);
        }

        #endregion
    }
}