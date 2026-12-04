using System;
using System.Globalization;
using UnityEngine;
using RimWorld;
using Verse;

namespace OverHaulers
{
    public partial class ToolingDialog
    {
        #region 1. [DIAG-03] BENCHMARK PRESENTATION CACHE

        private const float BenchmarkRowHeight = 18f;

        private static readonly float[] BenchmarkSolverColumns = { 0.30f, 0.12f, 0.15f, 0.14f, 0.17f, 0.12f };
        private static readonly float[] BenchmarkRampColumns = { 0.20f, 0.40f, 0.40f };
        private static readonly float[] BenchmarkSnapshotColumns = { 0.34f, 0.11f, 0.19f, 0.16f, 0.10f, 0.10f };

        // Row strings are rebuilt only when results or the active language change, never per OnGUI event.
        private static int benchmarkCacheVersion = -1;
        private static int benchmarkCacheEpoch = -1;
        private static string benchmarkStartupLine = string.Empty;
        private static string[] benchmarkSolverHeaders;
        private static string[][] benchmarkSolverRows;
        private static string[] benchmarkRampHeaders;
        private static string[][] benchmarkRampRows;
        private static string benchmarkSnapshotBaselineLine = string.Empty;
        private static string benchmarkSnapshotSurgeLine = string.Empty;
        private static string[] benchmarkSnapshotHeaders;
        private static string[][] benchmarkSnapshotRows;

        // Status strings that embed changing values are rebuilt only when those values change.
        private static string benchmarkRunningText = string.Empty;
        private static string benchmarkRunningLabel;
        private static int benchmarkRunningPercent = -1;
        private static string benchmarkFailedText = string.Empty;
        private static string benchmarkFailedMessage;

        /// <summary>
        /// Rebuilds every cached results string if the results or the active language changed since the last build.
        /// </summary>
        private static void RefreshBenchmarkCacheIfStale()
        {
            int epoch = SettingsViewUtilities.TranslationEpoch;
            if (benchmarkCacheVersion == BenchmarkRunner.ResultsVersion && benchmarkCacheEpoch == epoch) return;

            benchmarkCacheVersion = BenchmarkRunner.ResultsVersion;
            benchmarkCacheEpoch = epoch;
            benchmarkRunningLabel = null;
            benchmarkFailedMessage = null;

            benchmarkStartupLine = "OverHaulers_Benchmark_Startup".Translate(
                BenchmarkRunner.TopologyCompileMs.ToString("F2", CultureInfo.InvariantCulture),
                BenchmarkRunner.TopologyBodyDefCount,
                BenchmarkRunner.TopologyMaxPartsBody,
                BenchmarkRunner.TopologyMaxParts).ToString();

            benchmarkSolverHeaders = new[]
            {
                SettingsViewUtilities.CachedText("OverHaulers_Benchmark_ColSubject"),
                SettingsViewUtilities.CachedText("OverHaulers_Benchmark_ColProfile"),
                SettingsViewUtilities.CachedText("OverHaulers_Benchmark_ColMedian"),
                SettingsViewUtilities.CachedText("OverHaulers_Benchmark_ColP95"),
                SettingsViewUtilities.CachedText("OverHaulers_Benchmark_ColRate"),
                SettingsViewUtilities.CachedText("OverHaulers_Benchmark_ColGc")
            };

            benchmarkSolverRows = new string[BenchmarkRunner.Results.Count][];
            for (int i = 0; i < BenchmarkRunner.Results.Count; i++)
            {
                BenchmarkSolverResult r = BenchmarkRunner.Results[i];
                string[] cells = new string[BenchmarkSolverColumns.Length];

                cells[0] = r.SubjectLabel + " (" + r.PartCount + ")";
                cells[1] = BenchmarkRunner.ProfileLabel(r.Profile);

                if (r.Failed)
                {
                    cells[2] = SettingsViewUtilities.CachedText("OverHaulers_Benchmark_RowFailed");
                    cells[3] = cells[4] = cells[5] = "-";
                }
                else
                {
                    cells[2] = r.MedianUs.ToString("F1", CultureInfo.InvariantCulture);
                    cells[3] = r.P95Us.ToString("F1", CultureInfo.InvariantCulture);
                    cells[4] = r.SolvesPerSecond.ToString("F0", CultureInfo.InvariantCulture);
                    cells[5] = r.GcCollections.ToString(CultureInfo.InvariantCulture);
                }

                benchmarkSolverRows[i] = cells;
            }

            benchmarkRampHeaders = new[]
            {
                SettingsViewUtilities.CachedText("OverHaulers_Benchmark_RampColPawns"),
                SettingsViewUtilities.CachedText("OverHaulers_Benchmark_RampColReference"),
                SettingsViewUtilities.CachedText("OverHaulers_Benchmark_RampColWorst")
            };

            double referenceUs = BenchmarkRunner.ReferenceMedianUs();
            double worstUs = BenchmarkRunner.WorstMedianUs();
            benchmarkRampRows = new string[BenchmarkRunner.RampPawnCounts.Length][];
            for (int i = 0; i < BenchmarkRunner.RampPawnCounts.Length; i++)
            {
                int pawnCount = BenchmarkRunner.RampPawnCounts[i];
                benchmarkRampRows[i] = new[]
                {
                    pawnCount.ToString(CultureInfo.InvariantCulture),
                    FormatBenchmarkRampCell(pawnCount * referenceUs / 1000.0),
                    FormatBenchmarkRampCell(pawnCount * worstUs / 1000.0)
                };
            }

            RebuildBenchmarkSnapshotStrings();
        }

        /// <summary>
        /// Builds the cached strings for the background snapshot table results (single-thread cost and contention scenarios).
        /// </summary>
        private static void RebuildBenchmarkSnapshotStrings()
        {
            if (!SnapshotTableBenchmark.HasResults)
            {
                benchmarkSnapshotBaselineLine = string.Empty;
                benchmarkSnapshotSurgeLine = string.Empty;
                benchmarkSnapshotHeaders = new string[0];
                benchmarkSnapshotRows = new string[0][];
                return;
            }

            SnapshotReadResult read = SnapshotTableBenchmark.ReadResult;
            SnapshotTierMetrics baseTier = read.Baseline;
            SnapshotTierMetrics surgeTier = read.Surge;

            benchmarkSnapshotBaselineLine = "OverHaulers_Benchmark_TableBaseline".Translate(
                baseTier.HitNanoseconds.ToString("F1", CultureInfo.InvariantCulture),
                baseTier.MissNanoseconds.ToString("F1", CultureInfo.InvariantCulture),
                baseTier.PawnCount,
                baseTier.TableCapacity).ToString();

            benchmarkSnapshotSurgeLine = "OverHaulers_Benchmark_TableSurge".Translate(
                surgeTier.HitNanoseconds.ToString("F1", CultureInfo.InvariantCulture),
                surgeTier.MissNanoseconds.ToString("F1", CultureInfo.InvariantCulture),
                surgeTier.PawnCount,
                surgeTier.TableCapacity).ToString();

            benchmarkSnapshotHeaders = new[]
            {
                SettingsViewUtilities.CachedText("OverHaulers_Benchmark_TableColScenario"),
                SettingsViewUtilities.CachedText("OverHaulers_Benchmark_TableColReaders"),
                SettingsViewUtilities.CachedText("OverHaulers_Benchmark_TableColReads"),
                SettingsViewUtilities.CachedText("OverHaulers_Benchmark_TableColWrites"),
                SettingsViewUtilities.CachedText("OverHaulers_Benchmark_TableColRetry"),
                SettingsViewUtilities.CachedText("OverHaulers_Benchmark_TableColTimeout")
            };

            benchmarkSnapshotRows = new string[SnapshotTableBenchmark.ContentionResults.Count][];
            for (int i = 0; i < SnapshotTableBenchmark.ContentionResults.Count; i++)
            {
                SnapshotContentionResult r = SnapshotTableBenchmark.ContentionResults[i];
                benchmarkSnapshotRows[i] = new[]
                {
                    r.WritesPerFrame > 0
                        ? "OverHaulers_Benchmark_TableScenarioPaced".Translate(r.WritesPerFrame).ToString()
                        : SettingsViewUtilities.CachedText("OverHaulers_Benchmark_TableScenarioSaturating"),
                    r.ReaderThreads.ToString(CultureInfo.InvariantCulture),
                    r.ReadsPerSecond.ToString("F0", CultureInfo.InvariantCulture),
                    r.WritesPerSecond.ToString("F0", CultureInfo.InvariantCulture),
                    r.RetryPercent.ToString("F2", CultureInfo.InvariantCulture),
                    r.TimeoutPercent.ToString("F2", CultureInfo.InvariantCulture)
                };
            }
        }

        /// <summary>
        /// Formats one estimate cell as milliseconds plus the share of a 60 fps frame it represents.
        /// </summary>
        /// <param name="milliseconds">The estimated cost in milliseconds.</param>
        /// <returns>The formatted cell text.</returns>
        private static string FormatBenchmarkRampCell(double milliseconds)
        {
            double percent = milliseconds / BenchmarkRunner.FrameBudgetMs60Fps * 100.0;
            return "OverHaulers_Benchmark_RampCell".Translate(
                milliseconds.ToString("F2", CultureInfo.InvariantCulture),
                percent.ToString("F1", CultureInfo.InvariantCulture)).ToString();
        }

        #endregion

        #region 2. [DIAG-03] BENCHMARK BLOCK DRAWER

        /// <summary>
        /// Draws the in-game performance benchmark block.
        /// </summary>
        public static float DrawBenchmarkBlock(Rect inner, float localY)
        {
            Text.Font = GameFont.Small;
            GUI.color = Color.white;
            Widgets.Label(new Rect(inner.x, localY, inner.width, 22f), SettingsViewUtilities.CachedText("OverHaulers_Benchmark_Header"));
            localY += 24f;

            localY = SettingsViewUtilities.DrawSectionDescriptionDirect(inner, SettingsViewUtilities.CachedText("OverHaulers_Benchmark_Desc"), localY);
            localY += 2f;

            bool running = BenchmarkRunner.State == BenchmarkState.Running;
            bool hasResults = BenchmarkRunner.HasResults;

            // Action row: Run/Cancel, Copy, Export, Open folder
            float gap = SettingsViewUtilities.ControlGap;
            float minWidth = Math.Min(150f, (inner.width - gap * 3f) / 4f);
            string runLabel = SettingsViewUtilities.CachedText(running ? "OverHaulers_Benchmark_Cancel" : "OverHaulers_Benchmark_Run");
            string copyLabel = SettingsViewUtilities.CachedText("OverHaulers_Benchmark_Copy");
            string exportLabel = SettingsViewUtilities.CachedText("OverHaulers_Benchmark_Export");
            string folderLabel = SettingsViewUtilities.CachedText("OverHaulers_ToolingDialog_DiagnosticsFolder");
            float runWidth = Math.Max(minWidth, Math.Max(
                SettingsViewUtilities.MeasuredTextWidth(SettingsViewUtilities.CachedText("OverHaulers_Benchmark_Run")),
                SettingsViewUtilities.MeasuredTextWidth(SettingsViewUtilities.CachedText("OverHaulers_Benchmark_Cancel"))) + SettingsViewUtilities.ButtonTextPadding);
            float x = inner.x;
            float y = localY;
            float rowHeight = 0f;
            Rect runRect = SettingsViewUtilities.PlaceButton(inner, ref x, ref y, ref rowHeight, runLabel, gap, minWidth: runWidth);
            Rect copyRect = SettingsViewUtilities.PlaceButton(inner, ref x, ref y, ref rowHeight, copyLabel, gap, minWidth: minWidth);
            Rect exportRect = SettingsViewUtilities.PlaceButton(inner, ref x, ref y, ref rowHeight, exportLabel, gap, minWidth: minWidth);
            Rect folderRect = SettingsViewUtilities.PlaceButton(inner, ref x, ref y, ref rowHeight, folderLabel, gap, minWidth: minWidth);

            if (running)
            {
                if (SettingsViewUtilities.DrawButton(runRect, runLabel))
                {
                    BenchmarkRunner.Cancel();
                }
            }
            else if (SettingsViewUtilities.DrawButton(runRect, runLabel))
            {
                BenchmarkRunner.Start();
            }

            bool originalEnabled = GUI.enabled;
            try
            {
                GUI.enabled = originalEnabled && hasResults;

                if (SettingsViewUtilities.DrawButton(copyRect, copyLabel))
                {
                    GUIUtility.systemCopyBuffer = BenchmarkRunner.BuildReport();
                    Messages.Message(SettingsViewUtilities.CachedText("OverHaulers_Benchmark_Copied"), MessageTypeDefOf.PositiveEvent, false);
                }

                if (SettingsViewUtilities.DrawButton(exportRect, exportLabel))
                {
                    ExportBenchmarkReport();
                }

            }
            finally
            {
                GUI.enabled = originalEnabled;
            }

            if (SettingsViewUtilities.DrawButton(folderRect, folderLabel))
            {
                ExportUtilities.OpenExportDirectory();
            }

            localY = y + rowHeight + 8f;

            if (running)
            {
                localY = DrawBenchmarkProgress(inner, localY);
            }
            else if (BenchmarkRunner.State == BenchmarkState.Failed)
            {
                if (benchmarkFailedMessage != BenchmarkRunner.ErrorMessage)
                {
                    benchmarkFailedMessage = BenchmarkRunner.ErrorMessage;
                    benchmarkFailedText = "OverHaulers_Benchmark_Failed".Translate(benchmarkFailedMessage).ToString();
                }
                localY = DrawBenchmarkStatusLine(inner, localY, benchmarkFailedText, SettingsViewUtilities.CriticalColor);
            }
            else if (BenchmarkRunner.State == BenchmarkState.Cancelled)
            {
                localY = DrawBenchmarkStatusLine(inner, localY, SettingsViewUtilities.CachedText("OverHaulers_Benchmark_Cancelled"), SettingsViewUtilities.DescriptionTextColor);
            }

            if (hasResults)
            {
                localY = DrawBenchmarkResults(inner, localY);
            }

            return localY + 6f;
        }

        /// <summary>Exports the benchmark report and surfaces write failures to the user.</summary>
        private static void ExportBenchmarkReport()
        {
            string path;
            try
            {
                path = BenchmarkRunner.ExportReport();
            }
            catch (Exception ex)
            {
                OHLog.Warn("Benchmark.ExportReport", ex, "Failed to export benchmark report.");
                path = null;
            }
            NotifyExportResult(path);
        }

        /// <summary>
        /// Draws the benchmark progress bar, including the current progress percentage and label.
        /// </summary>
        /// <param name="inner">The rectangle defining the drawing area for the progress bar.</param>
        /// <param name="localY">The current Y position for drawing within the progress bar.</param>
        /// <returns>The updated Y position after drawing the progress bar.</returns>
        private static float DrawBenchmarkProgress(Rect inner, float localY)
        {
            Rect barRect = new Rect(inner.x, localY, inner.width, 20f);
            Widgets.FillableBar(barRect, BenchmarkRunner.Progress);

            int percent = (int)(BenchmarkRunner.Progress * 100f);
            if (percent != benchmarkRunningPercent || benchmarkRunningLabel != BenchmarkRunner.CurrentLabel)
            {
                benchmarkRunningPercent = percent;
                benchmarkRunningLabel = BenchmarkRunner.CurrentLabel;
                benchmarkRunningText = "OverHaulers_Benchmark_Running".Translate(benchmarkRunningLabel, percent).ToString();
            }

            Text.Font = GameFont.Tiny;
            Text.Anchor = TextAnchor.MiddleCenter;
            Widgets.Label(barRect, benchmarkRunningText);
            Text.Anchor = TextAnchor.UpperLeft;
            Text.Font = GameFont.Small;
            return localY + 26f;
        }

        /// <summary>
        /// Draws a single line of benchmark status text with the specified color.
        /// </summary>
        /// <param name="inner">The rectangle defining the drawing area for the status line.</param>
        /// <param name="localY">The current Y position for drawing within the status line.</param>
        /// <param name="text">The status text to display.</param>
        /// <param name="color">The color to use for the status text.</param>
        /// <returns>The updated Y position after drawing the status line.</returns>
        private static float DrawBenchmarkStatusLine(Rect inner, float localY, string text, Color color)
        {
            Text.Font = GameFont.Tiny;
            GUI.color = color;
            Widgets.Label(new Rect(inner.x, localY, inner.width, BenchmarkRowHeight), text);
            GUI.color = Color.white;
            Text.Font = GameFont.Small;
            return localY + BenchmarkRowHeight + 6f;
        }

        #endregion

        #region 3. [DIAG-03] BENCHMARK RESULT TABLES

        /// <summary>
        /// Draws the benchmark results, including startup, solver, and ramp sections.
        /// </summary>
        /// <param name="inner">The rectangle defining the drawing area for the benchmark results.</param>
        /// <param name="localY">The current Y position for drawing within the benchmark results area.</param>
        /// <returns>The updated Y position after drawing the benchmark results.</returns>
        private static float DrawBenchmarkResults(Rect inner, float localY)
        {
            RefreshBenchmarkCacheIfStale();
            Text.Font = GameFont.Tiny;

            try
            {
                float startupHeight = Math.Max(BenchmarkRowHeight, SettingsViewUtilities.CalcTextHeight(benchmarkStartupLine, inner.width, GameFont.Tiny));
                Widgets.Label(new Rect(inner.x, localY, inner.width, startupHeight), benchmarkStartupLine);
                localY += startupHeight + 4f;

                GUI.color = SettingsViewUtilities.DescriptionTextColor;
                DrawBenchmarkRow(inner, localY, BenchmarkSolverColumns, benchmarkSolverHeaders);
                GUI.color = Color.white;
                localY += BenchmarkRowHeight;

                for (int i = 0; i < benchmarkSolverRows.Length; i++)
                {
                    DrawBenchmarkRow(inner, localY, BenchmarkSolverColumns, benchmarkSolverRows[i]);
                    localY += BenchmarkRowHeight;
                }

                localY += 8f;

                string rampHeader = SettingsViewUtilities.CachedText("OverHaulers_Benchmark_RampHeader");
                float rampHeaderHeight = Math.Max(BenchmarkRowHeight, SettingsViewUtilities.CalcTextHeight(rampHeader, inner.width, GameFont.Tiny));
                Widgets.Label(new Rect(inner.x, localY, inner.width, rampHeaderHeight), rampHeader);
                localY += rampHeaderHeight;

                GUI.color = SettingsViewUtilities.DescriptionTextColor;
                DrawBenchmarkRow(inner, localY, BenchmarkRampColumns, benchmarkRampHeaders);
                GUI.color = Color.white;
                localY += BenchmarkRowHeight;

                for (int i = 0; i < benchmarkRampRows.Length; i++)
                {
                    DrawBenchmarkRow(inner, localY, BenchmarkRampColumns, benchmarkRampRows[i]);
                    localY += BenchmarkRowHeight;
                }

                if (SnapshotTableBenchmark.HasResults)
                {
                    localY = DrawBenchmarkSnapshotTable(inner, localY + 8f);
                }

                localY += 6f;
                localY = SettingsViewUtilities.DrawSectionDescriptionDirect(inner, SettingsViewUtilities.CachedText("OverHaulers_Benchmark_Notes"), localY);
                if (SnapshotTableBenchmark.HasResults)
                {
                    localY = SettingsViewUtilities.DrawSectionDescriptionDirect(inner, SettingsViewUtilities.CachedText("OverHaulers_Benchmark_TableNotes"), localY);
                }
            }
            finally
            {
                Text.Anchor = TextAnchor.UpperLeft;
                Text.Font = GameFont.Small;
                GUI.color = Color.white;
            }

            return localY;
        }

        /// <summary>
        /// Draws the benchmark snapshot table, including the header, baseline, surge, and individual snapshot rows.
        /// </summary>
        /// <param name="inner">The rectangle defining the drawing area for the snapshot table.</param>
        /// <param name="localY">The current Y position for drawing within the snapshot table.</param>
        /// <returns>The updated Y position after drawing the snapshot table.</returns>
        private static float DrawBenchmarkSnapshotTable(Rect inner, float localY)
        {
            string tableHeader = SettingsViewUtilities.CachedText("OverHaulers_Benchmark_TableHeader");
            float headerH = Math.Max(BenchmarkRowHeight, SettingsViewUtilities.CalcTextHeight(tableHeader, inner.width, GameFont.Tiny));
            Widgets.Label(new Rect(inner.x, localY, inner.width, headerH), tableHeader);
            localY += headerH;

            float baseH = Math.Max(BenchmarkRowHeight, SettingsViewUtilities.CalcTextHeight(benchmarkSnapshotBaselineLine, inner.width, GameFont.Tiny));
            Widgets.Label(new Rect(inner.x, localY, inner.width, baseH), benchmarkSnapshotBaselineLine);
            localY += baseH;

            float surgeH = Math.Max(BenchmarkRowHeight, SettingsViewUtilities.CalcTextHeight(benchmarkSnapshotSurgeLine, inner.width, GameFont.Tiny));
            Widgets.Label(new Rect(inner.x, localY, inner.width, surgeH), benchmarkSnapshotSurgeLine);
            localY += surgeH + 2f;

            GUI.color = SettingsViewUtilities.DescriptionTextColor;
            DrawBenchmarkRow(inner, localY, BenchmarkSnapshotColumns, benchmarkSnapshotHeaders);
            GUI.color = Color.white;
            localY += BenchmarkRowHeight;

            for (int i = 0; i < benchmarkSnapshotRows.Length; i++)
            {
                DrawBenchmarkRow(inner, localY, BenchmarkSnapshotColumns, benchmarkSnapshotRows[i]);
                localY += BenchmarkRowHeight;
            }

            return localY;
        }

        /// <summary>
        /// Draws a single row of the benchmark table with the specified column fractions and cell contents.
        /// </summary>
        /// <param name="inner">The rectangle defining the drawing area for the row.</param>
        /// <param name="y">The Y position for drawing the row.</param>
        /// <param name="fractions">The column width fractions for the row.</param>
        /// <param name="cells">The cell contents for the row.</param>
        /// <remarks>
        /// The first column is left-aligned, while subsequent columns are right-aligned.
        /// </remarks>
        private static void DrawBenchmarkRow(Rect inner, float y, float[] fractions, string[] cells)
        {
            float x = inner.x;
            for (int c = 0; c < fractions.Length; c++)
            {
                float width = inner.width * fractions[c];
                Text.Anchor = c == 0 ? TextAnchor.MiddleLeft : TextAnchor.MiddleRight;
                Widgets.Label(new Rect(x, y, width - 6f, BenchmarkRowHeight), cells[c]);
                x += width;
            }
            Text.Anchor = TextAnchor.UpperLeft;
        }

        #endregion
    }
}