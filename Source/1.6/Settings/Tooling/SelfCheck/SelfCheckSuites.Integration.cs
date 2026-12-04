using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using RimWorld;
using Verse;

namespace OverHaulers
{
    internal static partial class SelfCheckSuites
    {
        #region 1. INTEGRATION CHECKS

        /// <summary>Checks projection failure signaling without touching the live presentation or snapshot caches.</summary>
        private static void CheckProjectionFailureSafety(SelfCheckContext ctx)
        {
            Expect.True(UnityData.IsInMainThread, "projection fixture must run on the main thread");
            FieldInfo projecting = typeof(ViewProjection).GetField("isProjectingView", BindingFlags.Static | BindingFlags.NonPublic);
            Expect.True(projecting != null && !(bool)projecting.GetValue(null), "projection must not already be active");

            MassCapacityModel model = new MassCapacityModel();
            model.EvaluatedParts.Add(new PartViewNode());
            model.Offset = 17f;
            try
            {
                projecting.SetValue(null, true);
                ViewProjection.InspectAndProjectWithStatus(new PawnAnatomicalSource(null), 40f, model, out ProjectionStatus reentrantStatus);
                Expect.True(reentrantStatus == ProjectionStatus.Failed, "reentrant projection must fail");
                Expect.True(model.EvaluatedParts.Count == 1 && model.Offset == 17f,
                    "reentrant projection must not mutate an active model");
            }
            finally
            {
                projecting.SetValue(null, false);
            }

            ViewProjection.InspectAndProjectWithStatus(new PawnAnatomicalSource(null), 40f, model, out ProjectionStatus invalidStatus);
            Expect.True(invalidStatus == ProjectionStatus.Failed, "invalid source must fail projection");
            Expect.True(model.EvaluatedParts.Count == 0 && model.Offset == 0f,
                "invalid projection must clear stale model data");

            TestSubjectEntry subject = TestSubjectRegistry.GetDefaultSubject();
            if (subject?.BodyDef == null)
            {
                ctx.Skip("OverHaulers_SelfCheck_Skip_NoSubject".Translate().ToString());
                return;
            }

            using (HeadlessPawnShell.EnterSafetyFallbackScope())
            using (SandboxPawnHarness harness = CreateHarness(subject, wounded: false))
            {
                SandboxAnatomicalSource source = harness.CreateDataSource();
                float baseline = source.ResolveBaselineCapacity();
                if (baseline <= 0f)
                {
                    ctx.Skip("OverHaulers_SelfCheck_Skip_ProjectionZeroBaseline".Translate().ToString());
                    return;
                }

                MassCapacityEvaluationResult expected = MassCapacitySolver.EvaluateMassCapacity(source, baseline);
                MassCapacityEvaluationResult actual = ViewProjection.InspectAndProjectWithStatus(source, baseline, model, out ProjectionStatus validStatus);
                Expect.True(validStatus == ProjectionStatus.Complete, "valid source must produce a complete projection");
                Expect.Equal(expected.SolvedOffset, actual.SolvedOffset, "projection must preserve the solved offset");
                Expect.Equal(expected.FinalCapacity, actual.FinalCapacity, "projection must preserve the final capacity");
            }
        }

        /// <summary>Exercises the native stat worker on a background thread without writing to the live snapshot table.</summary>
        private static void CheckNativeStatBackground(SelfCheckContext ctx)
        {
            Expect.True(UnityData.IsInMainThread, "native stat fixture must be prepared on the main thread");

            const int firstCandidate = 2000000000;
            int fixtureId = firstCandidate;
            while (fixtureId < firstCandidate + 1000 &&
                (MassSnapshotCache.TryReadState(fixtureId + 2, out _, out _) ||
                 MassSnapshotCache.TryReadState(fixtureId + 3, out _, out _)))
            {
                fixtureId += 4;
            }
            Expect.True(fixtureId < firstCandidate + 1000, "could not find unused live snapshot IDs for native stat fallback");

            SnapshotTable table = new SnapshotTable(forwardTelemetry: false);
            table.WriteCompleteState(fixtureId, -100f, false, 37.25f);
            table.WriteCompleteState(fixtureId + 1, -100f, false, 0f);
            table.WriteState(fixtureId + 2, 500f);

            MassCapacityStatWorker worker = MassCapacityStatWorker.CreateWithIsolatedSnapshotTable(table);
            bool testIneligible = !PawnDataRegistry.ActiveConfiguration.DevStressTestAllFauna;
            ThingDef ineligibleDef = new ThingDef { race = new RaceProperties() };
            Pawn hitPawn = new Pawn { def = ineligibleDef, thingIDNumber = fixtureId };
            Pawn zeroPawn = new Pawn { def = ineligibleDef, thingIDNumber = fixtureId + 1 };
            Pawn ineligiblePawn = new Pawn { def = ineligibleDef, thingIDNumber = fixtureId + 4 };
            if (testIneligible)
            {
                Expect.True(!PawnDataRegistry.CanCarryCaravanMass(ineligiblePawn), "synthetic pawn must be ineligible");
            }

            Pawn legacyPawn = CreateNativeStatHumanFixture(fixtureId + 2);
            Pawn missingPawn = CreateNativeStatHumanFixture(fixtureId + 3);
            Dictionary<Pawn, int> fixtureKeys = new Dictionary<Pawn, int>
            {
                { hitPawn, fixtureId },
                { zeroPawn, fixtureId + 1 },
                { legacyPawn, fixtureId + 2 },
                { missingPawn, fixtureId + 3 },
                { ineligiblePawn, fixtureId + 4 }
            };
            StatRequest hitRequest = StatRequest.For(hitPawn);
            StatRequest zeroRequest = StatRequest.For(zeroPawn);
            StatRequest legacyRequest = StatRequest.For(legacyPawn);
            StatRequest missingRequest = StatRequest.For(missingPawn);
            StatRequest ineligibleRequest = StatRequest.For(ineligiblePawn);
            using (HeadlessPawnShell.EnterSafetyFallbackScope())
            {
                Expect.True(PawnDataRegistry.CanCarryCaravanMass(legacyPawn) &&
                    PawnDataRegistry.CanCarryCaravanMass(missingPawn), "human fixtures must be eligible");
                float legacyBodySize = legacyPawn.BodySize;
                float missingBodySize = missingPawn.BodySize;
                Expect.True(legacyBodySize > 0f && !float.IsInfinity(legacyBodySize) &&
                    missingBodySize > 0f && !float.IsInfinity(missingBodySize),
                    "human fixtures must support the patched BodySize getter");
                float legacyBaseline = SpeciesBaselineCalibration.ResolveSpeciesBaseline(legacyPawn);
                float missingBaseline = SpeciesBaselineCalibration.ResolveSpeciesBaseline(missingPawn);
                float expectedLegacy = MassCapacitySolver.EnforceHardCompatibilitySafetyFloorForPawn(legacyBaseline, legacyPawn);
                float expectedMissing = MassCapacitySolver.EnforceHardCompatibilitySafetyFloorForPawn(missingBaseline, missingPawn);
                Expect.True(!float.IsNaN(expectedLegacy) && !float.IsInfinity(expectedLegacy) &&
                    !float.IsNaN(expectedMissing) && !float.IsInfinity(expectedMissing), "human fixture baselines must be finite");
                if (expectedLegacy <= 0f || expectedMissing <= 0f)
                {
                    ctx.Skip("OverHaulers_SelfCheck_Skip_NativeStatZeroBaseline".Translate().ToString());
                    return;
                }

                float[] results = new float[5];
                Exception failure = null;
                Thread thread = new Thread(() =>
                {
                    try
                    {
                        using (HeadlessPawnShell.EnterSafetyFallbackScope())
                        {
                            Expect.True(!UnityData.IsInMainThread, "native stat worker did not run on a background thread");
                            results[0] = worker.GetValueUnfinalized(hitRequest);
                            results[1] = worker.GetValueUnfinalized(zeroRequest);
                            results[2] = worker.GetValueUnfinalized(legacyRequest);
                            results[3] = worker.GetValueUnfinalized(missingRequest);
                            if (testIneligible) results[4] = worker.GetValueUnfinalized(ineligibleRequest);
                        }
                    }
                    catch (Exception ex)
                    {
                        failure = ex;
                    }
                });
                thread.IsBackground = true;
                thread.Start();
                Expect.True(thread.Join(5000), "native stat background worker did not stop");
                if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();

                Expect.Equal(37.25f, results[0], "published native stat capacity");
                Expect.Equal(0f, results[1], "published zero native stat capacity");
                Expect.Equal(expectedLegacy, results[2], "legacy snapshot without final capacity must use fallback");
                Expect.Equal(expectedMissing, results[3], "missing snapshot must use fallback");
                if (testIneligible) Expect.Equal(0f, results[4], "ineligible pawn on snapshot miss");
                foreach (KeyValuePair<Pawn, int> pair in fixtureKeys)
                {
                    Expect.True(pair.Key.thingIDNumber == pair.Value && fixtureKeys.ContainsKey(pair.Key),
                        "native stat fixture pawn identity must remain stable");
                }
            }

            ctx.Note((testIneligible
                ? "OverHaulers_SelfCheck_Note_NativeStatBackground"
                : "OverHaulers_SelfCheck_Note_NativeStatBackgroundAllFauna").Translate().ToString());
        }

        /// <summary>Creates a detached human fixture with a fixed identity and minimal health and age trackers.</summary>
        private static Pawn CreateNativeStatHumanFixture(int pawnId)
        {
            Expect.True(ThingDefOf.Human?.race?.lifeStageAges != null && ThingDefOf.Human.race.lifeStageAges.Count > 0,
                "human fixture needs a life stage");
            Pawn pawn = new Pawn { def = ThingDefOf.Human, thingIDNumber = pawnId };
            pawn.health = new Pawn_HealthTracker(pawn);
            pawn.ageTracker = new Pawn_AgeTracker(pawn);
            FieldInfo lifeStageIndex = typeof(Pawn_AgeTracker).GetField("cachedLifeStageIndex", BindingFlags.Instance | BindingFlags.NonPublic);
            Expect.True(lifeStageIndex != null, "could not resolve human fixture life stage index");
            lifeStageIndex.SetValue(pawn.ageTracker, pawn.RaceProps.lifeStageAges.Count - 1);
            return pawn;
        }

        #endregion
    }
}
