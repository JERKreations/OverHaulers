using System;
using System.Collections.Generic;
using System.Reflection;
using RimWorld;
using UnityEngine;
using Verse;

namespace OverHaulers
{
    internal static partial class SelfCheckSuites
    {
        #region 1. TEST BENCH CHECKS

        private static HediffDef visibilityActiveImplant;
        private static HediffDef visibilityInactiveImplant;

        /// <summary>Checks synthetic compact and verbose relevance fixtures, including implants sharing a part.</summary>
        private static void CheckPartVisibility(SelfCheckContext ctx)
        {
            Settings settings = OverHaulers.settings;
            Color healthy = settings != null ? settings.colorHealthy : PresentationDefaults.ColorHealthyDefault;
            Color critical = settings != null ? settings.colorCritical : PresentationDefaults.ColorCriticalDefault;
            Color boosted = settings != null ? settings.colorBoosted : PresentationDefaults.ColorBoostedDefault;
            bool originalVerbose = settings != null ? settings.verboseBreakdown : PresentationDefaults.VerboseBreakdown;

            if (visibilityActiveImplant == null)
            {
                visibilityActiveImplant = new HediffDef
                {
                    defName = "FixtureActiveImplant",
                    label = "fixture active implant",
                    stages = new List<HediffStage>
                    {
                        new HediffStage
                        {
                            capMods = new List<PawnCapacityModifier>
                            {
                                new PawnCapacityModifier { capacity = PawnCapacityDefOf.Moving, offset = 0.1f }
                            }
                        }
                    }
                };
                visibilityInactiveImplant = new HediffDef { defName = "FixtureInactiveImplant", label = "fixture inactive implant" };
            }
            HediffDef active = visibilityActiveImplant;
            HediffDef inactive = visibilityInactiveImplant;
            PartViewNode arm = new PartViewNode
            {
                Record = new BodyPartRecord(), Label = "fixture arm", IsStructural = true,
                HealthFraction = 1f, EfficiencyRating = 1f, HasProsthetic = true, ProstheticName = "fixture arm replacement"
            };
            PartViewNode eye = new PartViewNode
            {
                Record = new BodyPartRecord(), Label = "fixture eye", IsOrgan = true,
                HealthFraction = 1f, EfficiencyRating = 1f, HasProsthetic = true, ProstheticName = "fixture eye replacement"
            };
            PartViewNode heart = new PartViewNode
            {
                Record = new BodyPartRecord(), Label = "fixture heart", IsOrgan = true, IsCapacitySource = true,
                HealthFraction = 1f, EfficiencyRating = 1f, HasProsthetic = true, ProstheticName = "fixture heart replacement"
            };
            eye.AddImplant(new PartImplantCold { Def = active, AffectsAthletics = true });
            eye.AddImplant(new PartImplantCold { Def = inactive, AffectsAthletics = false });

            MassCapacityModel model = new MassCapacityModel();
            for (int i = 0; i < model.CapacityLevels.Length; i++) model.CapacityLevels[i] = 1f;
            PartViewNode group = new PartViewNode { Label = "fixture group", HealthFraction = 1f, EfficiencyRating = 1f };
            group.AddSubPart(arm);
            group.AddSubPart(eye);
            group.AddSubPart(heart);
            group.AddSubPart(new PartViewNode
            {
                Label = "fixture natural", IsStructural = true, HealthFraction = 1f, EfficiencyRating = 1f, TotalOffset = 1f
            });
            PartViewNode inherited = new PartViewNode
            {
                Record = new BodyPartRecord(), Label = "fixture inherited", IsStructural = true,
                HealthFraction = 1f, EfficiencyRating = 1f, HasProsthetic = true, IsInherited = true,
                ProstheticName = arm.ProstheticName
            };
            inherited.AddImplant(new PartImplantCold { Def = active, AffectsAthletics = true });
            arm.AddSubPart(inherited);
            PartViewNode separatelyInstalled = new PartViewNode
            {
                Record = new BodyPartRecord(), Label = "fixture separately installed", IsStructural = true,
                HealthFraction = 1f, EfficiencyRating = 1f, HasProsthetic = true,
                ProstheticName = arm.ProstheticName
            };
            model.EvaluatedParts.Add(group);

            try
            {
                ReportFormatter.SetPalette(healthy, critical, boosted, false);
                string compact = ReportFormatter.BuildExplanation(model);
                Expect.True(compact.Contains("fixture arm replacement") && compact.Contains("fixture heart replacement"),
                    "neutral structural and capacity-source replacements must appear");
                Expect.True(compact.Contains(active.LabelCap.ToString()) && !compact.Contains(inactive.LabelCap.ToString()),
                    "only the relevant implant on a shared part must appear");
                Expect.True(!compact.Contains("fixture eye replacement") && !compact.Contains("fixture natural"),
                    "irrelevant replacements and natural parts must remain hidden");
                int firstReplacement = compact.IndexOf("fixture arm replacement", StringComparison.Ordinal);
                Expect.True(compact.Contains("fixture inherited") &&
                    compact.IndexOf("fixture arm replacement", firstReplacement + 1, StringComparison.Ordinal) < 0,
                    "relevant implants on inherited parts must not duplicate the parent replacement");
                arm.AddSubPart(separatelyInstalled);
                compact = ReportFormatter.BuildExplanation(model);
                Expect.True(compact.Contains("fixture separately installed") &&
                    compact.IndexOf("fixture arm replacement", firstReplacement + 1, StringComparison.Ordinal) >= 0,
                    "separately installed replacements must not be suppressed as inherited");

                Hediff activeHediff = new Hediff_Implant { def = active };
                Hediff inactiveHediff = new Hediff_Implant { def = inactive };
                Expect.True(HyperlinkUtility.IsRelevantHediff(eye, activeHediff) &&
                    !HyperlinkUtility.IsRelevantHediff(eye, inactiveHediff),
                    "implant links must be filtered individually");
                Expect.True(HyperlinkUtility.IsRelevantHediff(arm, new Hediff_AddedPart { def = inactive }) &&
                    !HyperlinkUtility.IsRelevantHediff(eye, new Hediff_AddedPart { def = inactive }),
                    "neutral structural replacements must link but unrelated organ replacements must not");

                ReportFormatter.SetPalette(healthy, critical, boosted, true);
                string verbose = ReportFormatter.BuildExplanation(model);
                Expect.True(verbose.Contains("<i>- fixture natural") && verbose.Contains("fixture eye replacement") &&
                    verbose.Contains(inactive.LabelCap.ToString()), "verbose output must retain and mute irrelevant details");
                Expect.True(verbose.Contains(active.LabelCap.ToString()) && verbose.Contains("fixture arm replacement"),
                    "verbose output must retain relevant details");
            }
            finally
            {
                ReportFormatter.SetPalette(healthy, critical, boosted, originalVerbose);
            }
        }

        /// <summary>Checks bulk replacement against real recipes and changing sandbox anatomy.</summary>
        private static void CheckBulkReplacementAncestry(SelfCheckContext ctx)
        {
            TestSubjectEntry subject = TestSubjectRegistry.GetDefaultSubject();
            if (subject?.BodyDef == null)
            {
                ctx.Skip("OverHaulers_SelfCheck_Skip_NoSubject".Translate().ToString());
                return;
            }

            using (HeadlessPawnShell.EnterSafetyFallbackScope())
            using (SandboxPawnHarness harness = CreateHarness(subject, wounded: false))
            {
                Pawn pawn = harness.SandboxPawn;
                List<BodyPartRecord> parts = subject.BodyDef.AllParts;
                BodyPartRecord parent = null;
                BodyPartRecord child = null;
                BodyPartRecord independent = null;
                RecipeDef childRecipe = null;
                bool checkedOperationIndexReadOnly = false;
                RecipeDef vgeElephantLeg = DefDatabase<RecipeDef>.GetNamedSilentFail("GR_InstallThrumboLeg");

                if (vgeElephantLeg != null && subject.RaceDef?.race != null &&
                    subject.RaceDef.race.Humanlike)
                {
                    for (int i = 0; i < parts.Count; i++)
                    {
                        IReadOnlyList<MedicalOperationEntry> pawnReplacements =
                            MedicalCatalog.GetReplacementsForPawnPart(pawn, parts[i]);
                        if (pawnReplacements == null) continue;
                        for (int j = 0; j < pawnReplacements.Count; j++)
                        {
                            Expect.True(
                                pawnReplacements[j].Recipe != vgeElephantLeg,
                                "animal-owned VGE leg replacement must not enter a human operation list");
                        }
                    }
                }

                for (int i = 0; i < parts.Count && parent == null; i++)
                {
                    BodyPartRecord candidate = parts[i];
                    IReadOnlyList<MedicalOperationEntry> replacements =
                        MedicalCatalog.GetReplacementsForPawnPart(pawn, candidate);
                    if (replacements == null) continue;
                    if (!checkedOperationIndexReadOnly)
                    {
                        ICollection<MedicalOperationEntry> operationCollection =
                            replacements as ICollection<MedicalOperationEntry>;
                        Expect.True(operationCollection != null && operationCollection.IsReadOnly,
                            "operation indexes must not expose mutable catalog collections");
                        checkedOperationIndexReadOnly = true;
                    }

                    bool available = false;
                    for (int j = 0; j < replacements.Count; j++)
                    {
                        if (ToolingDialog.CanInstallReplacement(pawn, candidate, replacements[j].Recipe))
                        {
                            available = true;
                            break;
                        }
                    }
                    if (!available) continue;

                    for (int j = 0; j < parts.Count && parent == null; j++)
                    {
                        BodyPartRecord descendant = parts[j];
                        BodyPartRecord ancestor = descendant.parent;
                        while (ancestor != null && ancestor != candidate) ancestor = ancestor.parent;
                        if (ancestor == null) continue;

                        IReadOnlyList<MedicalOperationEntry> childReplacements =
                            MedicalCatalog.GetReplacementsForPawnPart(pawn, descendant);
                        if (childReplacements == null) continue;
                        for (int k = 0; k < childReplacements.Count; k++)
                        {
                            if (!ToolingDialog.CanInstallReplacement(pawn, descendant, childReplacements[k].Recipe)) continue;
                            parent = candidate;
                            child = descendant;
                            childRecipe = childReplacements[k].Recipe;
                            break;
                        }
                    }
                }

                if (parent == null)
                {
                    ctx.Skip("OverHaulers_SelfCheck_Skip_NoNestedReplacements".Translate().ToString());
                    return;
                }

                Expect.True(MedicalCatalog.HasAnyOperationsForPawnPart(pawn, parent),
                    "an operable body part must report pawn-scoped operations");
                Expect.True(!MedicalCatalog.HasAnyOperationsForPawnPart(null, parent) &&
                    !MedicalCatalog.HasAnyOperationsForPawnPart(pawn, null),
                    "null inputs must safely report no pawn-scoped operations");

                for (int i = 0; i < parts.Count; i++)
                {
                    BodyPartRecord candidate = parts[i];
                    if (candidate == parent || candidate.def != parent.def) continue;
                    BodyPartRecord ancestor = candidate.parent;
                    while (ancestor != null && ancestor != parent) ancestor = ancestor.parent;
                    if (ancestor != null) continue;
                    ancestor = parent.parent;
                    while (ancestor != null && ancestor != candidate) ancestor = ancestor.parent;
                    if (ancestor != null) continue;

                    IReadOnlyList<MedicalOperationEntry> replacements =
                        MedicalCatalog.GetReplacementsForPawnPart(pawn, candidate);
                    for (int j = 0; j < replacements.Count; j++)
                    {
                        if (!ToolingDialog.CanInstallReplacement(pawn, candidate, replacements[j].Recipe)) continue;
                        independent = candidate;
                        break;
                    }
                    if (independent != null) break;
                }

                List<BodyPartRecord> targets = new List<BodyPartRecord> { parent, child };
                if (independent != null) targets.Add(independent);
                Expect.True(SandboxPawnHarness.CanApplyConditionToPart(pawn, parent),
                    "a present natural part must remain eligible for a condition");
                ToolingDialog.ApplyBulkReplacementTier(targets, harness, pickHighest: true);
                Expect.True(harness.ReplacementDeltas.ContainsKey(parent), "bulk replacement must install the parent");
                Expect.True(!SandboxPawnHarness.CanApplyConditionToPart(pawn, parent) &&
                    !SandboxPawnHarness.CanApplyConditionToPart(pawn, child),
                    "a replacement and its covered descendants must be ineligible for part conditions");
                Expect.True(!ToolingDialog.CanInstallReplacement(pawn, child, childRecipe),
                    "a replaced ancestor must disable descendant replacements");
                Expect.True(!harness.ReplacementDeltas.ContainsKey(child),
                    "bulk replacement must not install a descendant beneath the replaced parent");
                if (independent != null)
                {
                    Expect.True(harness.ReplacementDeltas.ContainsKey(independent),
                        "bulk replacement must still install an eligible independent branch");
                }

                harness.ResetToSource();
                harness.SimulatePartRemoval(parent);
                Expect.True(pawn.health.hediffSet.PartIsMissing(parent), "the target must be missing for the replacement check");
                IReadOnlyList<MedicalOperationEntry> missingReplacements =
                    MedicalCatalog.GetReplacementsForPawnPart(pawn, parent);
                for (int i = 0; i < missingReplacements.Count; i++)
                {
                    RecipeDef recipe = missingReplacements[i].Recipe;
                    if (!recipe.Worker.AvailableOnNow(pawn, parent)) continue;
                    Expect.True(ToolingDialog.CanInstallReplacement(pawn, parent, recipe),
                        "an eligible missing target must remain replaceable");
                    break;
                }
            }
        }

        /// <summary>Checks direct branch actions and live-plan boundaries on isolated pawns.</summary>
        private static void CheckDirectRestoration(SelfCheckContext ctx)
        {
            TestSubjectEntry subject = TestSubjectRegistry.GetDefaultSubject();
            BodyPartRecord parent = null;
            BodyPartRecord child = null;
            List<BodyPartRecord> parts = subject?.BodyDef?.AllParts;
            if (parts != null)
            {
                for (int i = 0; i < parts.Count; i++)
                {
                    if (parts[i].def?.defName == "Arm" && parts[i].parts != null && parts[i].parts.Count > 0)
                    {
                        parent = parts[i];
                        child = parent.parts[0];
                        break;
                    }
                }
            }
            if (parent == null)
            {
                ctx.Skip("OverHaulers_SelfCheck_Skip_NoRestorationFixture".Translate().ToString());
                return;
            }

            using (HeadlessPawnShell.EnterSafetyFallbackScope())
            using (SandboxPawnHarness source = CreateHarness(subject, wounded: false))
            {
                Pawn pawn = source.SandboxPawn;
                Expect.True(SandboxPawnHarness.CanRemoveNaturalBranch(pawn, parent),
                    "a present arm must be directly removable");
                BodyPartTagDef consciousness = BodyPartTagDefOf.ConsciousnessSource;
                Expect.True(consciousness != null, "the native consciousness-source tag must be available");
                BodyPartRecord consciousnessPart = null;
                for (int i = 0; i < parts.Count; i++)
                {
                    if (parts[i].def?.tags == null || !parts[i].def.tags.Contains(consciousness)) continue;
                    consciousnessPart = parts[i];
                    break;
                }
                Expect.True(consciousnessPart != null, "the human fixture must include a consciousness source");
                Expect.True(!TestBench.EvaluateImmediateDeathRisk(null).HasValue,
                    "an unavailable death check must not be reported as safe");
                Expect.True(!SandboxPawnHarness.CanRemoveNaturalBranch(pawn, new BodyPartRecord()),
                    "a foreign body part must not be a removal target");

                source.SimulatePartRemoval(parent);
                Expect.True(!SandboxPawnHarness.CanRemoveNaturalBranch(pawn, parent),
                    "an already missing part must not be directly removed again");
                Expect.True(!SandboxPawnHarness.CanRemoveNaturalBranch(pawn, child),
                    "a missing ancestor must block direct descendant removal");
                Expect.True(!SandboxPawnHarness.CanRestoreNaturalBranch(pawn, child),
                    "a missing ancestor must block direct descendant restoration");
                Expect.True(!SandboxPawnHarness.CanRestoreNaturalBranch(pawn, new BodyPartRecord()),
                    "a foreign body part must not be a restoration target");

                TestSubjectEntry liveSubject = new TestSubjectEntry(
                    subject.Label, subject.BodyDef, subject.RaceDef, subject.ModName,
                    subject.CategoryName, subject.FleshTypeName, pawn);
                using (SandboxPawnHarness sandbox = CreateHarness(liveSubject, wounded: false))
                {
                    Expect.True(sandbox.SandboxPawn.health.hediffSet.PartIsMissing(parent),
                        "the sandbox must begin with the source branch missing");
                    sandbox.SimulateDirectNaturalRestoration(parent, "fixture direct restoration");
                    Expect.True(!sandbox.SandboxPawn.health.hediffSet.PartIsMissing(parent) &&
                        pawn.health.hediffSet.PartIsMissing(parent),
                        "direct simulation must restore the sandbox without changing its source");
                    Expect.True(sandbox.GetEffectivePartEfficiency(parent, 1f) > 0f,
                        "a restored branch must not reuse the source's missing-part efficiency");
                    sandbox.SimulateDirectNaturalRestoration(child, "fixture child restoration");

                    MedicalLiveChangePlan plan = MedicalLiveChangePlanCompiler.Build(sandbox);
                    Expect.Equal(2, plan.ReadyCount, "parent and descendant restorations must be reviewable in order");
                    MedicalLiveChange first = plan.Changes[0];
                    MedicalLiveChange second = plan.Changes[1];
                    Expect.True(first.Intent.Kind == MedicalLiveChangeKind.RestoreNaturalBranchDirectly &&
                        first.Intent.Part == parent && first.Intent.Recipe == null &&
                        second.Intent.Part == child,
                        "direct restorations must remain distinct from recipes and execute parent first");
                    Expect.True(MedicalLiveChangePlanCompiler.Revalidate(pawn, second.Intent).Status !=
                        MedicalLiveChangeStatus.Ready, "a missing ancestor must block immediate live revalidation");

                    MethodInfo apply = typeof(MedicalLiveOutcomeExecutor).GetMethod(
                        "ApplyOne", BindingFlags.Static | BindingFlags.NonPublic);
                    Expect.True(apply != null, "the vetted live outcome dispatcher must exist");
                    apply.Invoke(null, new object[] { pawn, first });
                    Expect.True(!pawn.health.hediffSet.PartIsMissing(parent) &&
                        MedicalLiveChangePlanCompiler.Revalidate(pawn, second.Intent).Status ==
                        MedicalLiveChangeStatus.Ready,
                        "the direct adapter must restore the isolated source and unblock the descendant");

                    sandbox.SimulateDirectPartRemoval(child, "fixture direct removal");
                    Expect.True(sandbox.SandboxPawn.health.hediffSet.PartIsMissing(child) &&
                        !pawn.health.hediffSet.PartIsMissing(child) &&
                        plan.IntentGeneration != sandbox.LiveIntentGeneration,
                        "direct removal must affect only the sandbox and invalidate the old plan");
                    MedicalLiveChangePlan removalPlan = MedicalLiveChangePlanCompiler.Build(sandbox);
                    Expect.Equal(2, removalPlan.ReadyCount, "restoration and subsequent removal must be reviewable");
                    MedicalLiveChange removal = removalPlan.Changes[1];
                    Expect.True(removal.Intent.Kind == MedicalLiveChangeKind.RemoveBodyPart &&
                        removal.Intent.Recipe == null && removal.Intent.Part == child &&
                        MedicalLiveChangePlanCompiler.Revalidate(pawn, removal.Intent).Status ==
                        MedicalLiveChangeStatus.Ready,
                        "direct removal must be distinct from surgery and revalidated");
                    MedicalLiveChangeIntent coreRemoval = new MedicalLiveChangeIntent(
                        MedicalLiveChangeKind.RemoveBodyPart, subject.BodyDef.corePart, null, null, null, 0f, "core");
                    Expect.True(MedicalLiveChangePlanCompiler.Revalidate(pawn, coreRemoval).Status ==
                        MedicalLiveChangeStatus.Ready, "live revalidation must allow core removal");
                    apply.Invoke(null, new object[] { pawn, removal });
                    Expect.True(pawn.health.hediffSet.PartIsMissing(child) &&
                        !pawn.health.hediffSet.PartIsMissing(parent),
                        "the direct live adapter must remove only the selected isolated branch");
                }

                CheckVitalBranchRemoval(subject, consciousnessPart);
                if (consciousnessPart.parent != null && consciousnessPart.parent != subject.BodyDef.corePart)
                    CheckVitalBranchRemoval(subject, consciousnessPart.parent);
                CheckVitalBranchRemoval(subject, subject.BodyDef.corePart);
            }
        }

        /// <summary>Checks lethal-branch simulation and its live adapter using isolated pawn shells.</summary>
        private static void CheckVitalBranchRemoval(TestSubjectEntry subject, BodyPartRecord part)
        {
            using (SandboxPawnHarness source = CreateHarness(subject, wounded: false))
            {
                Pawn pawn = source.SandboxPawn;
                TestSubjectEntry liveSubject = new TestSubjectEntry(
                    subject.Label, subject.BodyDef, subject.RaceDef, subject.ModName,
                    subject.CategoryName, subject.FleshTypeName, pawn);
                using (SandboxPawnHarness sandbox = CreateHarness(liveSubject, wounded: false))
                {
                    sandbox.SimulateDirectPartRemoval(part, "fixture vital removal");
                    Expect.True(sandbox.SandboxPawn.health.hediffSet.PartIsMissing(part) &&
                        !pawn.health.hediffSet.PartIsMissing(part) && !sandbox.SandboxPawn.Dead,
                        "vital branch removal must remain isolated without killing the sandbox shell");
                    bool? risk = TestBench.EvaluateImmediateDeathRisk(sandbox.SandboxPawn);
                    Expect.True(risk.HasValue && risk.Value == sandbox.SandboxPawn.health.ShouldBeDead(),
                        "the death check must evaluate the current sandbox state");
                    MedicalLiveChangePlan plan = MedicalLiveChangePlanCompiler.Build(sandbox);
                    Expect.Equal(1, plan.ReadyCount, "vital branch removal must be reviewable");
                    MedicalLiveChange removal = plan.Changes[0];
                    Expect.True(MedicalLiveChangePlanCompiler.Revalidate(pawn, removal.Intent).Status ==
                        MedicalLiveChangeStatus.Ready, "vital branch removal must pass live revalidation");
                    MethodInfo apply = typeof(MedicalLiveOutcomeExecutor).GetMethod(
                        "ApplyOne", BindingFlags.Static | BindingFlags.NonPublic);
                    Expect.True(apply != null, "the vetted live outcome dispatcher must exist");
                    apply.Invoke(null, new object[] { pawn, removal });
                    Expect.True(pawn.health.hediffSet.PartIsMissing(part) && !pawn.Dead,
                        "the live adapter must apply vital removal to the isolated shell");
                    Expect.True(MedicalLiveChangePlanCompiler.Revalidate(pawn, removal.Intent).Status !=
                        MedicalLiveChangeStatus.Ready, "a removed vital branch must fail subsequent revalidation");
                }
            }
        }

        /// <summary>Checks independent part conditions and preservation of an existing condition.</summary>
        private static void CheckPartConditions(SelfCheckContext ctx)
        {
            TestSubjectEntry subject = TestSubjectRegistry.GetDefaultSubject();
            HediffDef asthma = DefDatabase<HediffDef>.GetNamedSilentFail("Asthma");
            if (subject?.BodyDef == null || asthma == null)
            {
                ctx.Skip("OverHaulers_SelfCheck_Skip_NoConditionFixture".Translate().ToString());
                return;
            }

            using (HeadlessPawnShell.EnterSafetyFallbackScope())
            using (SandboxPawnHarness harness = CreateHarness(subject, wounded: false))
            {
                Pawn pawn = harness.SandboxPawn;
                BodyPartRecord first = null;
                BodyPartRecord second = null;
                List<BodyPartRecord> parts = subject.BodyDef.AllParts;
                for (int i = 0; i < parts.Count; i++)
                {
                    if (parts[i].def.defName != "Lung" || !SandboxPawnHarness.CanApplyConditionToPart(pawn, parts[i]))
                        continue;
                    if (first == null) first = parts[i];
                    else { second = parts[i]; break; }
                }

                if (second == null)
                {
                    ctx.Skip("OverHaulers_SelfCheck_Skip_NoConditionFixture".Translate().ToString());
                    return;
                }

                Expect.True(MedicalCatalog.TryGetConditionEntry(asthma, out MedicalConditionEntry asthmaEntry),
                    "the catalog must include part-specific asthma");
                ICollection<MedicalConditionTarget> asthmaTargets =
                    asthmaEntry.Targets as ICollection<MedicalConditionTarget>;
                Expect.True(asthmaTargets != null && asthmaTargets.IsReadOnly,
                    "condition target metadata must not expose its builder collection");
                IReadOnlyList<MedicalConditionEntry> localizedEntries =
                    MedicalCatalog.GetConditionEntries(MedicalConditionCategory.LocalizedMedical);
                ICollection<MedicalConditionEntry> localizedCollection =
                    localizedEntries as ICollection<MedicalConditionEntry>;
                Expect.True(localizedCollection != null && localizedCollection.IsReadOnly,
                    "condition category indexes must not expose mutable catalog collections");
                List<BodyPartRecord> eligible = ToolingDialog.GetConditionTargetParts(pawn, asthmaEntry);
                Expect.True(eligible.Contains(first) && eligible.Contains(second),
                    "both natural lungs must be offered as asthma targets");
                HediffDef organDecay = DefDatabase<HediffDef>.GetNamedSilentFail("OrganDecay");
                if (organDecay != null)
                {
                    bool hasOrganDecayEntry = MedicalCatalog.TryGetConditionEntry(organDecay, out MedicalConditionEntry organDecayEntry);
                    Expect.True(hasOrganDecayEntry, "the catalog must include impactful organ decay");
                    if (hasOrganDecayEntry && organDecay.onlyLifeThreateningTo != null)
                    {
                        for (int p = 0; p < organDecay.onlyLifeThreateningTo.Count; p++)
                        {
                            BodyPartDef lifeThreateningPart = organDecay.onlyLifeThreateningTo[p];
                            for (int t = 0; t < organDecayEntry.Targets.Count; t++)
                            {
                                MedicalConditionTarget target = organDecayEntry.Targets[t];
                                Expect.True(
                                    target.Source != MedicalConditionSource.ConditionDefinition ||
                                    target.Kind != MedicalConditionTargetKind.SpecificPart ||
                                    target.Part != lifeThreateningPart,
                                    "onlyLifeThreateningTo must not be interpreted as an application target");
                            }
                        }
                    }
                }
                HediffDef gutWorms = DefDatabase<HediffDef>.GetNamedSilentFail("GutWorms");
                if (gutWorms != null)
                {
                    bool hasGutWormsEntry = MedicalCatalog.TryGetConditionEntry(gutWorms, out MedicalConditionEntry gutWormsEntry);
                    Expect.True(hasGutWormsEntry, "the catalog must include impactful gut worms");
                    if (hasGutWormsEntry)
                    {
                        bool hasStomachTarget = false;
                        bool hasAnyLivePartTarget = false;
                        for (int t = 0; t < gutWormsEntry.Targets.Count; t++)
                        {
                            MedicalConditionTarget target = gutWormsEntry.Targets[t];
                            hasStomachTarget |= target.Kind == MedicalConditionTargetKind.SpecificPart &&
                                target.Part != null && target.Part.defName == "Stomach";
                            hasAnyLivePartTarget |= target.Kind == MedicalConditionTargetKind.AnyLivePart;
                        }
                        Expect.True(
                            hasStomachTarget && !hasAnyLivePartTarget,
                            "gut worms must use their incident's stomach target rather than all live parts");
                        Expect.True(
                            (gutWormsEntry.Categories & MedicalConditionCategory.LocalizedMedical) != 0 &&
                            (gutWormsEntry.Categories & MedicalConditionCategory.SystemicMedical) == 0,
                            "gut worms must be categorized by their localized target");

                        List<BodyPartRecord> gutWormTargets = ToolingDialog.GetConditionTargetParts(pawn, gutWormsEntry);
                        Expect.True(
                            gutWormTargets.Count == 1 && gutWormTargets[0].def.defName == "Stomach",
                            "the human sandbox must offer only the stomach for gut worms");
                    }
                }
                ThingDef otherRace = DefDatabase<ThingDef>.GetNamedSilentFail("Cow");
                if (otherRace != null && otherRace != pawn.def)
                {
                    MedicalConditionTarget otherRaceTarget = new MedicalConditionTarget(
                        MedicalConditionTargetKind.SpecificPart, first.def,
                        MedicalConditionSource.SpeciesHediffGiver, otherRace, null, null);
                    MedicalConditionEntry otherRaceEntry = new MedicalConditionEntry(
                        asthma, asthma.LabelCap.ToString(), MedicalConditionCategory.LocalizedMedical,
                        MedicalConditionSource.SpeciesHediffGiver, false, true,
                        new List<MedicalConditionTarget> { otherRaceTarget });
                    Expect.Equal(0, ToolingDialog.GetConditionTargetParts(pawn, otherRaceEntry).Count,
                        "another species' giver must not authorize condition targets");
                    Expect.True(!ToolingDialog.ConditionTargetMatchesPawn(pawn, otherRaceTarget),
                        "species-specific target provenance must match the subject");
                }
                HediffDef cataract = DefDatabase<HediffDef>.GetNamedSilentFail("Cataract");
                if (cataract != null && MedicalCatalog.TryGetConditionEntry(cataract, out MedicalConditionEntry cataractEntry))
                {
                    Expect.Equal(0, ToolingDialog.GetConditionTargetParts(pawn, cataractEntry).Count,
                        "eye-only efficiency effects must not be offered as modeled capacity conditions");
                }
                HediffDef penoxycyline = DefDatabase<HediffDef>.GetNamedSilentFail("PenoxycylineHigh");
                if (penoxycyline != null)
                    Expect.True(!MedicalCatalog.TryGetConditionEntry(penoxycyline, out _),
                        "an ingestible with no relevant effect must not enter the condition catalog");
                HediffDef psychicAnesthesia = DefDatabase<HediffDef>.GetNamedSilentFail("PsychicAnesthesia");
                if (psychicAnesthesia != null)
                {
                    Expect.True(!MedicalCatalog.TryGetConditionEntry(psychicAnesthesia, out _) &&
                        !MedicalCatalog.TryGetMedicalConditionEntry(psychicAnesthesia, out _),
                        "psychic anesthesia must be excluded from both condition catalogs");
                }

                Hediff original = HediffMaker.MakeHediff(asthma, pawn, first);
                original.Severity = 0.3f;
                pawn.health.AddHediff(original, first);
                harness.SimulateCondition(asthma, first);
                Expect.True(harness.SimulatedConditions[0].Hediff == original,
                    "an existing condition on the target must be reused");
                Expect.True(SandboxPawnHarness.TryGetConditionSeverityRange(harness.SimulatedConditions[0], out float min, out float max) &&
                    min <= 0.1f && max >= 0.45f, "asthma must expose its defined severity range");
                harness.SetConditionSeverity(harness.SimulatedConditions[0], 0.45f);
                Expect.True(original.Severity == 0.45f && original.CurStage == asthma.stages[2],
                    "severity changes must select the actual asthma stage");
                harness.RemoveSimulatedCondition(harness.SimulatedConditions[0]);
                Expect.True(pawn.health.hediffSet.hediffs.Contains(original) && original.Severity == 0.3f,
                    "removing the simulation must restore the existing condition");

                HediffDef flu = DefDatabase<HediffDef>.GetNamedSilentFail("Flu");
                if (flu != null && flu.stages != null && flu.stages.Count > 1 && flu.maxSeverity == float.MaxValue)
                {
                    Expect.True(MedicalCatalog.TryGetConditionEntry(flu, out MedicalConditionEntry fluEntry),
                        "the catalog must include whole-body flu");
                    Expect.True(
                        (fluEntry.Categories & MedicalConditionCategory.SystemicMedical) != 0 &&
                        (fluEntry.Categories & MedicalConditionCategory.LocalizedMedical) == 0,
                        "flu must be categorized by its whole-body target");
                    bool wholeBody = false;
                    for (int i = 0; i < fluEntry.Targets.Count; i++)
                    {
                        if (fluEntry.Targets[i].Kind == MedicalConditionTargetKind.WholeBody) wholeBody = true;
                    }
                    Expect.True(wholeBody, "flu must have a verified whole-body target");
                    harness.SimulateCondition(flu, null);
                    SimulatedCondition simulatedFlu = harness.SimulatedConditions[0];
                    Expect.True(!SandboxPawnHarness.TryGetConditionSeverityRange(simulatedFlu, out _, out _),
                        "an unbounded condition must not invent slider bounds");
                    Expect.True(SandboxPawnHarness.TryGetConditionStageSeverity(simulatedFlu, 1, out float fluSeverity),
                        "an unbounded condition must support its defined stages");
                    harness.SetConditionSeverity(simulatedFlu, fluSeverity);
                    Expect.True(simulatedFlu.Hediff.CurStage == flu.stages[1],
                        "selecting a defined stage must update the active condition");
                    harness.RemoveSimulatedCondition(simulatedFlu);
                }

                HediffDef bloodLoss = DefDatabase<HediffDef>.GetNamedSilentFail("BloodLoss");
                if (bloodLoss != null && bloodLoss.lethalSeverity > 0f)
                {
                    harness.SimulateCondition(bloodLoss, null);
                    SimulatedCondition simulatedBloodLoss = harness.SimulatedConditions[0];
                    harness.SetConditionSeverity(simulatedBloodLoss, bloodLoss.lethalSeverity);
                    Expect.True(TestBench.EvaluateImmediateDeathRisk(pawn) == true && !pawn.Dead,
                        "the immediate death predicate must identify lethal sandbox severity without killing the shell");
                    harness.RemoveSimulatedCondition(simulatedBloodLoss);
                }

                harness.SimulateCondition(asthma, first);
                harness.SimulateCondition(asthma, second);
                Expect.Equal(2, harness.SimulatedConditions.Count, "each target must have its own simulation");
                harness.SimulatePartRemoval(first);
                Expect.Equal(1, harness.SimulatedConditions.Count, "removing a part must discard its simulation");
                Expect.True(harness.SimulatedConditions[0].Hediff.Part == second &&
                    !SandboxPawnHarness.CanApplyConditionToPart(pawn, first),
                    "an independent condition must survive and the missing part must be ineligible");
                eligible = ToolingDialog.GetConditionTargetParts(pawn, asthmaEntry);
                Expect.True(!eligible.Contains(first) && eligible.Contains(second),
                    "a missing lung must not be offered as an asthma target");
            }
        }

        #endregion
    }
}
