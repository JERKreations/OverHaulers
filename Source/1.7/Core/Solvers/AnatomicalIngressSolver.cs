using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using RimWorld;
using Verse;

namespace OverHaulers
{
    /// <summary>
    /// [PASS-01] UNIFIED INGRESS TRANSLATION &amp; TOPOLOGICAL SWEEP SOLVER
    /// Single source of truth translating Pawn HediffSets onto contiguous SoA workspace arrays.
    /// Executes unified graph sweeps to handle prosthetic efficiency inheritance, missing part cascading,
    /// and normalized injury health fractions using reusable workspace buffers.
    /// Resides under Source/Core/Solvers/.
    /// </summary>
    /// <remarks>
    /// ARCHITECTURAL DESIGN RATIONALE (INGRESS PIPELINE):
    /// Ingress executes in two deterministic stages:
    /// 1. Stage 1 (Hediff Translation): Sweeps live HediffSet, mapping direct wounds, added parts, and organ implants
    ///    into primitive SoA lanes (HealthFractions, EfficiencyRatings, and Flags bitmasks).
    ///    Cold metadata (Def references) is only recorded when explicitly requested for UI presentation.
    /// 2. Stage 2 (Topological Sweeps):
    ///    - Sweep 1: Normalizes direct injury HP loss against part maximum health.
    ///    - Sweep 2: Propagates state top-down in topological depth order. Limb slots without a directly added part
    ///      inherit their parent's prosthetic efficiency; non-limb descendants without a directly added part are neutralized.
    ///
    /// Inherited limb slots are solver bookkeeping, not restored body parts or vanilla hediff state. Their precompiled
    /// weights let a replacement affect the covered limb budget without changing the pawn's anatomy or hediffs.
    /// The sweep propagates the parent replacement's efficiency and normalized health fraction while clearing missing, direct injury and
    /// local ailment state in those inherited slots; a descendant with its own added-part hediff keeps its directly recorded state instead.
    /// * This model does not establish how vanilla or third-party mods handle damage and other hediffs on covered or missing parts.
    /// </remarks>
    public static class AnatomicalIngressSolver
    {
        #region 1. STATIC SCRATCHPADS & POOLS

        [ThreadStatic]
        private static List<PawnCapacityUtility.CapacityImpactor> threadPooledImpactors;

        /// <summary>
        /// Acquires the current thread's reusable capacity-impactor scratch list.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static List<PawnCapacityUtility.CapacityImpactor> GetThreadImpactors()
        {
            List<PawnCapacityUtility.CapacityImpactor> impactors = threadPooledImpactors;
            if (impactors == null)
            {
                impactors = new List<PawnCapacityUtility.CapacityImpactor>(16);
                threadPooledImpactors = impactors;
            }
            return impactors;
        }

        #endregion

        #region 2. [PASS-01] PUBLIC INGRESS ENTRY POINTS

        /// <summary>
        /// [PASS-01] Canonical generic ingress entry point translating a pawn's live hediff set into the workspace
        /// and executing unified topological graph sweeps without boxing value-type <see cref="IAnatomicalDataSource"/> adapters.
        /// </summary>
        /// <typeparam name="TSource">The concrete struct data source implementing <see cref="IAnatomicalDataSource"/>.</typeparam>
        /// <param name="pawn">The pawn whose hediff set is being translated.</param>
        /// <param name="safeHediffs">The list of hediffs considered safe for translation.</param>
        /// <param name="workspace">The anatomical workspace to be updated.</param>
        /// <param name="populateColdMetadata">Indicates whether UI properties should be compiled during translation.</param>
        /// <param name="source">Concrete anatomical data source providing contextual part efficiencies and health caps.</param>
        public static void IngressSourcePathology<TSource>(
            Pawn pawn,
            List<Hediff> safeHediffs,
            AnatomicalWorkspace workspace,
            bool populateColdMetadata,
            TSource source) where TSource : struct, IAnatomicalDataSource
        {
            if (pawn == null || safeHediffs == null || workspace == null) return;

            // Stage 1: Hediff Pathology Stamping & Systemic Ailment Extraction
            StampLiveHediffs(pawn, safeHediffs, workspace, populateColdMetadata, source);

            // Stage 2: Unified Topological Graph Sweeps
            FinalizeTopologicalSweeps(workspace, populateColdMetadata, source);
        }

        /// <summary>
        /// Secondary entry point for raw <see cref="Pawn"/> inspection without a pre-built data source.
        /// Thin inlined hand-off wrapping the pawn in a stack <see cref="PawnAnatomicalSource"/>.
        /// </summary>
        /// <param name="pawn">The pawn whose hediff set is being translated.</param>
        /// <param name="safeHediffs">The list of hediffs considered safe for translation.</param>
        /// <param name="workspace">The anatomical workspace to be updated.</param>
        /// <param name="populateColdMetadata">Indicates whether UI properties should be compiled during translation.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void IngressLivePawnPathology(
            Pawn pawn,
            List<Hediff> safeHediffs,
            AnatomicalWorkspace workspace,
            bool populateColdMetadata = false)
        {
            IngressSourcePathology(pawn, safeHediffs, workspace, populateColdMetadata, new PawnAnatomicalSource(pawn));
        }

        #endregion

        #region 3. [PASS-01-A] STAGE 1: HEDIFF TRANSLATION

        /// <summary>
        /// Translates a pawn's live hediff set into the anatomical workspace, updating part states, efficiencies, and systemic ailments.
        /// </summary>
        private static void StampLiveHediffs<TSource>(
            Pawn pawn,
            List<Hediff> safeHediffs,
            AnatomicalWorkspace workspace,
            bool populateColdMetadata,
            TSource source) where TSource : struct, IAnatomicalDataSource
        {
            int partCount = workspace.PartCount;
            float[] injuryScratchBuffer = workspace.FloatScratchBuffer;
            Array.Clear(injuryScratchBuffer, 0, partCount);

            // Scratch buffers for workspace data
            var healths = workspace.HealthFractions;
            var effs = workspace.EfficiencyRatings;
            var coldStates = workspace.PartStatesColdArray;

            float consciousness = source.GetCapacityLevel(PawnCapacityDefOf.Consciousness);

            workspace.CachedConsciousness = consciousness;
            bool consciousnessIsDropped = consciousness < 1.0f - PawnDataRegistry.EfficiencyEpsilon;

            // Ingress Native Consciousness Impactors at the translation boundary
            if (populateColdMetadata && consciousnessIsDropped && pawn.health?.hediffSet != null)
            {
                List<PawnCapacityUtility.CapacityImpactor> impactors = GetThreadImpactors();
                impactors.Clear();
                try
                {
                    PawnCapacityUtility.CalculateCapacityLevel(
                        pawn.health.hediffSet,
                        PawnCapacityDefOf.Consciousness,
                        impactors
                    );

                    // Ingress each native consciousness impactor
                    for (int j = 0; j < impactors.Count; j++)
                    {
                        workspace.AddSystemicAilmentUnique(impactors[j].Readable(pawn));
                    }
                }
                catch (Exception ex)
                {
                    // Avoid pawn.LabelShortCap here: it can itself throw from third-party label patches while already handling an exception.
                    string pawnLabel = pawn.def?.label ?? "Unknown";
                    OHLog.Warn("Solver.StampLiveHediffs", ex, $"An error occurred while extracting systemic ailment impactors for {pawnLabel}");
                }
                finally
                {
                    // Memory leak guard: immediately release references to pawns and hediffs from static list
                    impactors.Clear();
                }
            }

            // Ingress each safe hediff
            for (int i = 0; i < safeHediffs.Count; i++)
            {
                Hediff hediff = safeHediffs[i];
                if (hediff?.def == null) continue;

                // Branch A: Whole-Body Systemic Hediffs (Part == null)
                if (hediff.Part == null)
                {
                    if (populateColdMetadata && MedicalClassifier.IsActivePathologyOrSubstance(hediff, consciousnessIsDropped))
                    {
                        workspace.AddSystemicAilmentUnique(hediff.LabelCap);
                    }
                    continue;
                }

                // Branch B: Part-Specific Hediffs (Part != null)
                int partIndex = workspace.GetPartIndex(hediff.Part);
                if (partIndex < 0 || partIndex >= partCount) continue;

                ref PartStateCold coldState = ref coldStates[partIndex];

                // 1. Missing Part
                if (hediff is Hediff_MissingPart)
                {
                    workspace.SetFlag(partIndex, PartFlags.IsMissing, true);
                    healths[partIndex] = 0f;
                }
                // 2. Added Artificial Part (Bionic / Prosthetic / Utility Limb) - Query native final efficiency
                else if (hediff is Hediff_AddedPart addedPart)
                {
                    float ratedEfficiency = addedPart.def?.addedPartProps?.partEfficiency ?? 1.0f;
                    float liveEfficiency = source.GetPartEfficiency(hediff.Part, ratedEfficiency);

                    ImplantCharacteristics characteristics = MedicalClassifier.EvaluateHediffCapacities(addedPart.def);

                    workspace.SetFlag(partIndex, PartFlags.HasAddedPart, true);
                    effs[partIndex] = liveEfficiency;

                    // Record athletic impact flag for presentation relevance
                    if (characteristics.AffectsAthletics)
                    {
                        workspace.SetFlag(partIndex, PartFlags.HasAthleticImplant, true);
                    }

                    // Record Def references for presentation without formatting names here.
                    if (populateColdMetadata)
                    {
                        coldState.ProstheticDef = addedPart.def;

                        if (characteristics.AffectsAthletics)
                        {
                            coldState.AthleticImplantDef = addedPart.def;
                        }
                    }
                }
                // 3. Organ / Tissue Implant
                else if (hediff is Hediff_Implant implant)
                {
                    ImplantCharacteristics characteristics = MedicalClassifier.EvaluateHediffCapacities(implant.def);

                    if (populateColdMetadata)
                    {
                        workspace.Implants.Add(new PartImplantCold
                        {
                            PartIndex = partIndex,
                            Def = implant.def,
                            AffectsAthletics = characteristics.AffectsAthletics
                        });
                    }

                    // Record athletic impact flag and cold metadata for presentation relevance
                    if (characteristics.AffectsAthletics || Math.Abs(characteristics.EfficiencyModifier - 1.0f) >= PawnDataRegistry.EfficiencyEpsilon)
                    {
                        workspace.SetFlag(partIndex, PartFlags.HasAthleticImplant, true);

                        // Record biological Def reference for UI presentation
                        if (populateColdMetadata)
                        {
                            coldState.AthleticImplantDef = implant.def;
                        }
                    }
                }
                // 4. Physical Injury / Direct Wound
                else if (hediff is Hediff_Injury injury)
                {
                    workspace.SetFlag(partIndex, PartFlags.HasDirectDamage, true);
                    injuryScratchBuffer[partIndex] += injury.Severity;
                }
                // 5. Localized Medical Pathology / Infection on a specific part (cold presentation metadata only)
                else if (populateColdMetadata && MedicalClassifier.IsActivePathologyOrSubstance(hediff, consciousnessIsDropped))
                {
                    coldState.LocalAilmentDef = hediff.def;
                }
            }
        }

        #endregion

        #region 4. [PASS-01-B] STAGE 2: TOPOLOGICAL GRAPH SWEEPS

        /// <summary>
        /// Finalizes the topological sweeps of the anatomical workspace, updating part states and efficiencies based on the pawn's current condition.
        /// </summary>
        /// <param name="workspace">The anatomical workspace to be updated.</param>
        /// <param name="populateColdMetadata">Indicates whether UI properties should be compiled during translation.</param>
        /// <param name="source">The anatomical data source providing part health and efficiency information.</param>
        private static void FinalizeTopologicalSweeps<TSource>(
            AnatomicalWorkspace workspace,
            bool populateColdMetadata,
            TSource source) where TSource : struct, IAnatomicalDataSource
        {
            int partCount = workspace.PartCount;
            var healths = workspace.HealthFractions;
            var effs = workspace.EfficiencyRatings;
            var coldStates = workspace.PartStatesColdArray;
            int[] parentIndices = workspace.ParentIndices;
            int[] depthSorted = workspace.DepthSortedIndices;

            // =========================================================================
            // Sweep 1: Injury Health Fraction Normalization
            // =========================================================================
            float[] injuryScratchBuffer = workspace.FloatScratchBuffer;

            for (int i = 0; i < partCount; i++)
            {
                if (workspace.HasFlag(i, PartFlags.HasDirectDamage))
                {
                    BodyPartRecord part = workspace.GetPartRecord(i);

                    // Normalize injury health fraction
                    if (part != null)
                    {
                        float maxHp = source.GetPartMaxHealth(part);

                        if (maxHp > 0f)
                        {
                            float lostHp = injuryScratchBuffer[i];
                            float currentHp = Math.Max(0f, maxHp - lostHp);
                            healths[i] = Math.Min(1f, Math.Max(0f, currentHp / maxHp));
                        }
                        else
                        {
                            healths[i] = 1.0f;
                        }
                    }

                }
            }

            // =========================================================================
            // Sweep 2: Unified Top-Down Graph State Propagation
            // =========================================================================
            // BREAKPOINT ANCHOR: Top-Down Graph State Propagation (Prosthetic & Amputation Inheritance)
            for (int d = 0; d < partCount; d++)
            {
                int i = depthSorted != null ? depthSorted[d] : d;
                int parentIdx = parentIndices[i];

                // Propagate state from parent to child
                if (parentIdx >= 0 && parentIdx < partCount)
                {
                    bool parentAdded = workspace.HasFlag(parentIdx, PartFlags.HasAddedPart);
                    bool parentMissing = workspace.HasFlag(parentIdx, PartFlags.IsMissing);

                    // Case A: Parent is replaced by a Prosthetic
                    if (parentAdded)
                    {
                        PartType type = workspace.PartTypes[i];
                        bool isLimb = (type == PartType.ManipulationPart || type == PartType.MovingPart || type == PartType.DualLimb);

                        // Case A-i: Parent is a prosthetic and the current part is a limb
                        if (isLimb)
                        {
                            if (!workspace.HasFlag(i, PartFlags.HasAddedPart))
                            {
                                workspace.SetFlag(i, PartFlags.HasAddedPart, true);
                                workspace.SetFlag(i, PartFlags.ProstheticIsInherited, true);
                                effs[i] = effs[parentIdx];
                                healths[i] = healths[parentIdx];
                                workspace.SetFlag(i, PartFlags.IsMissing, false);
                                workspace.SetFlag(i, PartFlags.HasDirectDamage, false);
                                workspace.SetFlag(i, PartFlags.IsNeutralized, false);

                                // Copy the replacement definition into the inherited presentation slot.
                                if (populateColdMetadata)
                                {
                                    coldStates[i].ProstheticDef = coldStates[parentIdx].ProstheticDef;
                                    coldStates[i].LocalAilmentDef = null;
                                }
                            }
                        }
                        // Case A-ii: Parent is a prosthetic but the current part is not a limb (e.g. Clavicle)
                        else
                        {
                            if (!workspace.HasFlag(i, PartFlags.HasAddedPart))
                            {
                                workspace.SetFlag(i, PartFlags.IsMissing, true);
                                workspace.SetFlag(i, PartFlags.IsNeutralized, true);
                                workspace.SetFlag(i, PartFlags.HasDirectDamage, false);
                                healths[i] = 0f;

                                if (populateColdMetadata)
                                {
                                    coldStates[i].LocalAilmentDef = null;
                                }
                            }
                        }
                    }
                    // Case B: Parent is genuinely Missing (Amputated)
                    else if (parentMissing)
                    {
                        if (!workspace.HasFlag(i, PartFlags.HasAddedPart))
                        {
                            workspace.SetFlag(i, PartFlags.IsMissing, true);
                            healths[i] = 0f;
                        }
                    }
                }
            }
        }

        #endregion
    }
}