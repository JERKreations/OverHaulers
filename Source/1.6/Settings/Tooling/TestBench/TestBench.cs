using System;
using System.Text;
using System.Runtime.CompilerServices;
using UnityEngine;
using RimWorld;
using Verse;

namespace OverHaulers
{
    #region 1. [TEST-01] VIEW MODES

    /// <summary>
    /// [TEST-01] Defines the view modes available for the Test Bench section of the OverHaulers settings, including the InfoCard mode for detailed
    /// explanations and the TopologyXRay mode for visualizing anatomical topology and part weight distributions.
    /// </summary>
    public enum TestBenchViewMode
    {
        InfoCard = 0,
        TopologyXRay = 1
    }

    #endregion

    /// <summary>
    /// [TEST-02] Central facade orchestrator for the Mod Settings Interactive Test Bench.
    /// Operates entirely against the unified <see cref="SandboxPawnHarness"/> with 100% native RimWorld capacity evaluation.
    /// Supports live developer hot-recompilation of all skeletal topologies, medical catalogs, and test subjects.
    /// Resides under Source/Settings/Tooling/TestBench/.
    /// </summary>
    public static class TestBench
    {
        #region 2. [TEST-02] STATIC STATE & SCRATCH BUFFERS

        public static TestSubjectEntry activeSubject;
        public static GroupingDimension activeGroupingDimension = GroupingDimension.Mod;
        public static TestBenchViewMode activeViewMode = TestBenchViewMode.InfoCard;

        public static float lastCalculatedFinalMass = 0.0f;
        public static float lastCalculatedDelta = 0.0f;

        private static SandboxPawnHarness activeHarness;
        private static bool isDirty = true;
        private static int cachedTranslationEpoch = -1;
        private static string cachedExplanation = string.Empty;
        private static string cachedPrintableExplanation = string.Empty;
        private static float cachedPrintableIconScale = -1f;
        private static float cachedSpeciesBaseline = 0.0f;
        private static readonly MassCapacityModel cachedModel = new MassCapacityModel();
        private static readonly StringBuilder pooledXRayBuilder = new StringBuilder(2048);
        private static bool isInitialized = false;

        #endregion

        #region 3. [TEST-02] PROPERTIES & ENCAPSULATED ACCESSORS

        /// <summary>Result of the engine's immediate death check, or null if it could not be evaluated.</summary>
        public static bool? ImmediateDeathRisk { get; private set; }

        /// <summary>[TEST-05] Active headless sandbox harness managing 1:1 pawn simulations for all subjects.</summary>
        public static SandboxPawnHarness Harness
        {
            get
            {
                if (activeHarness == null)
                {
                    activeHarness = new SandboxPawnHarness();
                }

                return activeHarness;
            }
        }

        /// <summary>
        /// Gets or sets the currently active test subject entry for the Test Bench.
        /// </summary>
        public static TestSubjectEntry ActiveSubject
        {
            get
            {
                EnsureInitialized();
                return activeSubject;
            }
            set
            {
                EnsureInitialized();
                if (activeSubject != value)
                {
                    activeSubject = value;
                    Harness.BindSubject(activeSubject);
                    MarkDirty();
                }
            }
        }

        #endregion

        #region 4. [TEST-02] LIFECYCLE, INITIALIZATION & RESET

        static TestBench()
        {
            // Downward event subscription: automatically invalidate preview whenever Core caches are flushed
            PawnDataRegistry.OnCacheCleared += MarkDirty;
            SpeciesBaselineCalibration.WorldLoadSweepCompleted += MarkDirty;
        }

        /// <summary>
        /// [TEST-02] Ensures the Test Bench orchestrator, medical recipe catalog, test subject registry,
        /// and species baseline calibrations are fully initialized and bound.
        /// Idempotent; executes in 1 CPU cycle once initialized.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void EnsureInitialized()
        {
            if (isInitialized) return;
            InitializeInternal();
        }

        /// <summary>
        /// Resets the Test Bench to its default state, ensuring the sandbox harness is unconditionally re-bound and rebuilt.
        /// </summary>
        public static void ResetTestBench()
        {
            activeGroupingDimension = GroupingDimension.Mod;
            activeViewMode = TestBenchViewMode.InfoCard;

            TestSubjectEntry defaultSubject = TestSubjectRegistry.GetDefaultSubject();
            activeSubject = defaultSubject;

            if (activeHarness != null)
            {
                activeHarness.Dispose();
                activeHarness = null;
            }

            // Unconditionally bind the default subject to guarantee the sandbox pawn is instantiated
            Harness.BindSubject(defaultSubject);
            MarkDirty();
        }

        /// <summary>
        /// Releases active Test Bench subject, sandbox harness, and cached preview state across game session transitions
        /// without eagerly initializing lazy Test Bench catalogs when the workspace has not been opened.
        /// </summary>
        public static void ClearSessionState()
        {
            if (!isInitialized && activeHarness == null && activeSubject == null)
            {
                return;
            }

            if (activeHarness != null)
            {
                activeHarness.Dispose();
                activeHarness = null;
            }

            activeSubject = null;
            if (activeGroupingDimension == GroupingDimension.Colony)
            {
                activeGroupingDimension = GroupingDimension.Mod;
            }

            cachedModel.ResetPool();

            cachedExplanation = string.Empty;
            cachedPrintableExplanation = string.Empty;
            cachedPrintableIconScale = -1f;
            cachedSpeciesBaseline = 0.0f;
            cachedTranslationEpoch = -1;
            lastCalculatedFinalMass = 0.0f;
            lastCalculatedDelta = 0.0f;
            ImmediateDeathRisk = null;
            isDirty = true;
            isInitialized = false;
        }

        /// <summary>
        /// [TEST-02] Triggers a full live re-compilation of all engine registries and refreshes the local Test Bench session.
        /// Hot-reloads Core and Integration systems via <see cref="OverHaulersLifecycle.ReinitializeRuntime"/>,
        /// then rebuilds the medical catalog, local test subjects and sandbox pawn for rapid developer turnaround.
        /// </summary>
        public static void RecompileAll()
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            OHLog.ActivityJournal.BeginSession("OverHaulers_Journal_RecompileHeader".Translate("...").ToString());
            bool completedSuccessfully = false;

            try
            {
                bool onlyCaravan = OverHaulers.settings == null || !OverHaulers.settings.devStressTestAllFauna;

                // 1. Hot-recompile Core and Integration systems, then the Test Bench medical catalog
                OverHaulersLifecycle.ReinitializeRuntime(onlyCaravan);
                MedicalCatalog.ClearAndReinitialize();

                // 2. Re-index subject entries
                TestSubjectRegistry.ClearCache();
                TestSubjectRegistry.EnsureCacheInitialized();

                // 3. Rebuild local testbench harness & subject bindings
                if (activeHarness != null)
                {
                    activeHarness.Dispose();
                    activeHarness = null;
                }

                if (activeSubject != null)
                {
                    TestSubjectEntry updatedSubject = null;

                    if (activeSubject.IsLivePawn && activeSubject.LivePawn != null && !activeSubject.LivePawn.Destroyed)
                    {
                        var colonyGroups = TestSubjectRegistry.GetFilteredGroups(GroupingDimension.Colony, null, caravanCapableOnly: false);
                        for (int g = 0; g < colonyGroups.Count && updatedSubject == null; g++)
                        {
                            var entries = colonyGroups[g].Entries;
                            for (int i = 0; i < entries.Count; i++)
                            {
                                if (entries[i].LivePawn == activeSubject.LivePawn)
                                {
                                    updatedSubject = entries[i];
                                    break;
                                }
                            }
                        }
                    }

                    if (updatedSubject == null)
                    {
                        updatedSubject = TestSubjectRegistry.AllSubjects.Find(s =>
                            s.RaceDef == activeSubject.RaceDef && s.BodyDef == activeSubject.BodyDef);
                    }

                    activeSubject = updatedSubject ?? TestSubjectRegistry.GetDefaultSubject();
                    Harness.BindSubject(activeSubject);
                }
                else
                {
                    activeSubject = TestSubjectRegistry.GetDefaultSubject();
                    if (activeSubject != null)
                    {
                        Harness.BindSubject(activeSubject);
                    }
                }

                isInitialized = true;

                // 4. Flush UI layout caches and mark Test Bench dirty for immediate recalculation
                SettingsLayout.ClearAllInputBuffers();
                MarkDirty();
                completedSuccessfully = true;
            }
            finally
            {
                watch.Stop();
                if (completedSuccessfully)
                {
                    OHLog.ActivityJournal.SetHeader("OverHaulers_Journal_RecompileHeader".Translate(watch.Elapsed.TotalMilliseconds.ToString("F1")).ToString());
                    OHLog.ActivityJournal.Dispatch();
                }
                else
                {
                    OHLog.ActivityJournal.Discard();
                }
            }
        }

        #endregion

        #region 5. [TEST-02] PUBLIC PREVIEW & DIAGNOSTIC API

        /// <summary>
        /// Marks the Test Bench as dirty, indicating that cached calculations and explanations need to be refreshed.
        /// </summary>
        public static void MarkDirty()
        {
            isDirty = true;
        }

        /// <summary>
        /// Retrieves the pre-calculated MassCapacityModel for passive, zero-calculation UI drawing.
        /// </summary>
        /// <param name="settings">The current Test Bench settings used for model calculation.</param>
        /// <param name="speciesBaseline">Outputs the baseline mass capacity for the species.</param>
        /// <remarks>
        /// This method ensures that the cached MassCapacityModel is up-to-date before returning it.
        /// The species baseline is also output for reference in UI calculations.
        /// </remarks>
        public static MassCapacityModel GetCachedModel(Settings settings, out float speciesBaseline)
        {
            EnsureModelFresh(settings);
            speciesBaseline = cachedSpeciesBaseline;
            return cachedModel;
        }

        /// <summary>
        /// Retrieves the cached explanation for the current Test Bench settings.
        /// </summary>
        /// <param name="settings">The current Test Bench settings used for explanation generation.</param>
        /// <param name="speciesBaseline">Outputs the baseline mass capacity for the species.</param>
        /// <returns>The cached explanation string.</returns>
        public static string GetCachedExplanation(Settings settings, out float speciesBaseline)
        {
            EnsureModelFresh(settings);
            speciesBaseline = cachedSpeciesBaseline;
            return cachedExplanation;
        }

        /// <summary>
        /// Returns the cached explanation stripped of inline overlay sentinel/icon tokens at the active icon scale
        /// for zero-allocation IMGUI layout height measurement.
        /// </summary>
        public static string GetCachedPrintableExplanation(Settings settings)
        {
            EnsureModelFresh(settings);
            return cachedPrintableExplanation;
        }

        /// <summary>
        /// Retrieves the localized display tag for a given body part type, optionally considering the specific body part.
        /// </summary>
        /// <param name="type">The type of the body part.</param>
        /// <param name="part">The specific body part record (optional).</param>
        /// <returns>A localized string representing the body part type.</returns>
        public static string GetLocalizedPartTypeTag(PartType type, BodyPartRecord part = null)
        {
            if (part != null && part.coverageAbs <= 0f && part != part.body?.corePart)
            {
                return "OverHaulers_PartType_VirtualAnchor".Translate().ToString();
            }

            switch (type)
            {
                case PartType.None: return "OverHaulers_PartType_Organ".Translate().ToString();
                case PartType.HeadPart: return "OverHaulers_PartType_Head".Translate().ToString();
                case PartType.CorePart: return "OverHaulers_PartType_Core".Translate().ToString();
                case PartType.ManipulationPart: return "OverHaulers_PartType_Manipulation".Translate().ToString();
                case PartType.MovingPart: return "OverHaulers_PartType_Moving".Translate().ToString();
                case PartType.DualLimb: return "OverHaulers_PartType_DualLimb".Translate().ToString();
                default: return type.ToString();
            }
        }

        #endregion

        #region 6. [TEST-02] PRIVATE INITIALIZATION & EXPLANATION PIPELINE

        /// <summary>
        /// Initializes the internal state of the Test Bench, including the active harness and subject.
        /// Records the initialization duration in the activity journal for performance tracking.
        /// </summary>
        private static void InitializeInternal()
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            OHLog.ActivityJournal.BeginSession("OverHaulers_Journal_TestBenchHeader".Translate("...").ToString());

            TopologyLayoutCompiler.EnsureInitialized();
            SpeciesBaselineCalibration.EnsureInitialized();
            MedicalCatalog.EnsureInitialized();
            TestSubjectRegistry.EnsureCacheInitialized();

            if (activeSubject == null)
            {
                activeSubject = TestSubjectRegistry.GetDefaultSubject();
            }

            if (activeHarness == null)
            {
                activeHarness = new SandboxPawnHarness();
                if (activeSubject != null)
                {
                    activeHarness.BindSubject(activeSubject);
                }
            }

            isInitialized = true;
            watch.Stop();

            OHLog.ActivityJournal.SetHeader("OverHaulers_Journal_TestBenchHeader".Translate(watch.Elapsed.TotalMilliseconds.ToString("F1")).ToString());
            OHLog.ActivityJournal.Dispatch();
        }

        /// <summary>
        /// Ensures that the cached MassCapacityModel and explanation are up-to-date for the given settings.
        /// </summary>
        /// <param name="settings">The current Test Bench settings used for model validation and potential recalculation.</param>
        private static void EnsureModelFresh(Settings settings)
        {
            int epoch = SettingsViewUtilities.TranslationEpoch;
            float iconScale = settings != null ? settings.iconScalePercent : PresentationDefaults.IconScalePercent;

            if (isDirty || epoch != cachedTranslationEpoch)
            {
                using (HeadlessPawnShell.EnterSafetyFallbackScope())
                {
                    cachedExplanation = GenerateTestExplanation(settings, out cachedSpeciesBaseline);
                    cachedPrintableExplanation = BuildPrintableExplanation(cachedExplanation, iconScale);
                    cachedPrintableIconScale = iconScale;
                    cachedTranslationEpoch = epoch;
                    ImmediateDeathRisk = EvaluateImmediateDeathRisk(Harness.SandboxPawn);
                    isDirty = false;
                }
            }
            else if (Math.Abs(iconScale - cachedPrintableIconScale) > 0.001f)
            {
                cachedPrintableExplanation = BuildPrintableExplanation(cachedExplanation, iconScale);
                cachedPrintableIconScale = iconScale;
            }
        }

        /// <summary>Evaluates the current sandbox state, returning null when the check is unavailable.</summary>
        internal static bool? EvaluateImmediateDeathRisk(Pawn pawn)
        {
            if (pawn?.health == null) return null;
            try
            {
                using (HeadlessPawnShell.EnterSafetyFallbackScope())
                    return pawn.health.ShouldBeDead();
            }
            catch (Exception ex)
            {
                OHLog.Warn("TestBench.ImmediateDeathCheck", ex, "Could not evaluate the sandbox death predicate.");
                return null;
            }
        }

        /// <summary>
        /// Strips sentinel and icon marker tokens from <paramref name="explanation"/> using the active icon spacing width.
        /// </summary>
        private static string BuildPrintableExplanation(string explanation, float iconScalePercent)
        {
            if (string.IsNullOrEmpty(explanation)) return string.Empty;
            string tagReplacement = InfoCardOverlay.GetTagReplacement(iconScalePercent);
            return explanation
                .Replace(InfoCardOverlay.TagSentinel, string.Empty)
                .Replace(InfoCardOverlay.TagProsthetic, tagReplacement)
                .Replace(InfoCardOverlay.TagAthletic, tagReplacement)
                .Replace(InfoCardOverlay.TagInjury, tagReplacement);
        }

        /// <summary>
        /// Generates a detailed explanation for the current Test Bench settings, including mass capacity calculations and topology analysis.
        /// </summary>
        /// <param name="settings">The current Test Bench settings used for explanation generation.</param>
        /// <param name="speciesBaseline">Outputs the baseline mass capacity for the species.</param>
        /// <returns>A detailed explanation string for the current Test Bench settings.</returns>
        private static string GenerateTestExplanation(Settings settings, out float speciesBaseline)
        {
            speciesBaseline = 0.0f;

            try
            {
                TestSubjectEntry subject = ActiveSubject;
                if (subject?.BodyDef == null || !Harness.IsValid) return string.Empty;

                // =========================================================================
                // Unified Ingress: Evaluates via SandboxAnatomicalSource
                // Reflects authentic live colonist state when unmodified and native current efficiency after simulation.
                // =========================================================================
                SandboxAnatomicalSource dataSource = Harness.CreateDataSource();
                speciesBaseline = dataSource.ResolveBaselineCapacity();

                MassCapacityEvaluationResult result = ViewProjection.InspectAndProjectWithStatus(
                    dataSource, speciesBaseline, cachedModel, out ProjectionStatus status, diagnosticPrecision: true);

                if (status == ProjectionStatus.Failed)
                {
                    throw new InvalidOperationException("Failed to build the Test Bench presentation model.");
                }

                lastCalculatedDelta = result.SolvedOffset;
                lastCalculatedFinalMass = result.FinalCapacity;

                if (activeViewMode == TestBenchViewMode.TopologyXRay)
                {
                    SpeciesTopologyTemplate template = TopologyLayoutCompiler.GetOrCreateTopologyTemplate(subject.BodyDef);
                    return GenerateTopologyXRayReport(template, settings, subject);
                }

                return cachedModel.Explanation ?? string.Empty;
            }
            catch (Exception ex)
            {
                OHLog.Warn("TestBench.GenerateTestExplanation", ex, "An error occurred while generating the test explanation.");
                return string.Empty;
            }
        }

        /// <summary>
        /// Generates an X-Ray style report for the anatomical topology of the given species template.
        /// </summary>
        /// <param name="template">The species topology template to generate the X-Ray report for.</param>
        /// <param name="settings">The current Test Bench settings used for report generation.</param>
        /// <param name="subject">The test subject entry associated with the report.</param>
        /// <returns>A formatted X-Ray style report string for the anatomical topology of the species template.</returns>
        private static string GenerateTopologyXRayReport(SpeciesTopologyTemplate template, Settings settings, TestSubjectEntry subject)
        {
            if (template == null) return "OverHaulers_XRay_NoTemplate".Translate().ToString();

            pooledXRayBuilder.Clear();

            try
            {
                // X-Ray contains zero icons and renders purely as rich text; no sentinel tag required
                pooledXRayBuilder.AppendLine("OverHaulers_XRay_Header".Translate(subject.BodyDef.defName, template.PartCount).ToString().Colorize(Color.cyan));
                pooledXRayBuilder.AppendLine();

                PartCounts counts = template.Counts;
                SolverConfiguration solverConfig = settings.ToSolverConfiguration();
                SystemicEvaluationContext.ResolveNormalizedBudgets(
                    in counts,
                    in solverConfig,
                    out float normTorso,
                    out float normArm,
                    out float normLeg);

                pooledXRayBuilder.AppendLine("OverHaulers_XRay_RegionalBudgets".Translate().ToString());
                pooledXRayBuilder.AppendLine("OverHaulers_XRay_RegionalBudgetsValues".Translate(
                    ReportFormatter.FormatPercentage(normTorso, true),
                    ReportFormatter.FormatPercentage(normArm, true),
                    ReportFormatter.FormatPercentage(normLeg, true)
                ).ToString());
                pooledXRayBuilder.AppendLine();

                pooledXRayBuilder.AppendLine("OverHaulers_XRay_AnatomicalTopology".Translate().ToString());
                string defaultParent = "OverHaulers_ParentRoot".Translate().ToString();

                for (int c = 0; c < template.PartCount; c++)
                {
                    int i = template.CanonicalDisplayIndices != null ? template.CanonicalDisplayIndices[c] : c;

                    BodyPartRecord part = template.IndexedParts[i];
                    PartType type = template.PartTypes[i];

                    float weightFactor = template.StaticWeightFactors[i];
                    string typeTag = GetLocalizedPartTypeTag(type, part);
                    string weightPct = ReportFormatter.FormatPercentage(weightFactor, true);
                    int parentIdx = template.ParentIndices[i];
                    string parentName = parentIdx != -1 ? template.IndexedParts[parentIdx].Label : defaultParent;

                    bool isVirtual = part.coverageAbs <= 0f && part != part.body?.corePart;
                    Color weightColor = (type == PartType.HeadPart || type == PartType.None || isVirtual) 
                        ? SettingsViewUtilities.DescriptionTextColor 
                        : (weightFactor > 0f ? Color.green : Color.white);

                    pooledXRayBuilder.AppendLine("OverHaulers_XRay_PartEntry".Translate(
                        part.LabelCap, weightPct.Colorize(weightColor), parentName, typeTag.Colorize(SettingsViewUtilities.DescriptionTextColor)
                    ).ToString());
                }

                return pooledXRayBuilder.ToString();
            }
            finally
            {
                pooledXRayBuilder.Clear();
            }
        }

        #endregion
    }
}