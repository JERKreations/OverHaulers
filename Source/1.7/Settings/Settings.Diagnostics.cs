using RimWorld;
using Verse;

namespace OverHaulers
{
    public partial class Settings
    {
        #region 1. [SEC-09] DIAGNOSTICS & DEVELOPER FIELDS

        public bool verboseBreakdown = PresentationDefaults.VerboseBreakdown;

        /// <summary>
        /// High-load population stress-test benchmark toggle forcing 100% of biological fauna
        /// (livestock, wild animals, vermin, predators) through the solver and dynamic cache.
        /// </summary>
        public bool devStressTestAllFauna = CoreDefaults.DevStressTestAllFauna;

        public int reportMetricsIntervalHours = CoreDefaults.ReportMetricsIntervalHours;

        public bool logQueryMetrics = CoreDefaults.LogQueryMetrics;
        public bool logCacheMetrics = CoreDefaults.LogCacheMetrics;
        public bool logSnapshotTableMetrics = CoreDefaults.LogSnapshotTableMetrics;
        public bool logPresentationMetrics = CoreDefaults.LogPresentationMetrics;
        public bool logLifecycleMetrics = CoreDefaults.LogLifecycleMetrics;
        public bool logWorkspaceMetrics = CoreDefaults.LogWorkspaceMetrics;
        public bool logSafetyFloorClamps = CoreDefaults.LogSafetyFloorClamps;
        public bool logPawnEvictions = CoreDefaults.LogPawnEvictions;

        public int pawnEvictionTimeframeHours = CoreDefaults.PawnEvictionTimeframeHours;

        /// <summary>Converts hours to ticks without losing direction before runtime bounds are applied.</summary>
        public int PawnEvictionTimeframeTicks
        {
            get
            {
                long ticks = (long)pawnEvictionTimeframeHours * GenDate.TicksPerHour;
                return ticks > int.MaxValue ? int.MaxValue : ticks < int.MinValue ? int.MinValue : (int)ticks;
            }
        }

        #endregion

        #region 2. [SEC-09] RESET

        /// <summary>
        /// Resets telemetry logging and population stress-test settings exposed on the Tooling Telemetry tab.
        /// </summary>
        public void ResetTelemetrySettings()
        {
            devStressTestAllFauna = CoreDefaults.DevStressTestAllFauna;
            reportMetricsIntervalHours = CoreDefaults.ReportMetricsIntervalHours;
            logQueryMetrics = CoreDefaults.LogQueryMetrics;
            logCacheMetrics = CoreDefaults.LogCacheMetrics;
            logSnapshotTableMetrics = CoreDefaults.LogSnapshotTableMetrics;
            logPresentationMetrics = CoreDefaults.LogPresentationMetrics;
            logLifecycleMetrics = CoreDefaults.LogLifecycleMetrics;
            logWorkspaceMetrics = CoreDefaults.LogWorkspaceMetrics;
            logSafetyFloorClamps = CoreDefaults.LogSafetyFloorClamps;
            logPawnEvictions = CoreDefaults.LogPawnEvictions;
            pawnEvictionTimeframeHours = CoreDefaults.PawnEvictionTimeframeHours;
        }

        #endregion

        #region 3. [SEC-09] SERIALIZATION & SANITISATION

        /// <summary>Exposes the diagnostics settings for serialization.</summary>
        private void ExposeDiagnostics()
        {
            Scribe_Values.Look(ref verboseBreakdown, "verboseBreakdown", PresentationDefaults.VerboseBreakdown);
            Scribe_Values.Look(ref devStressTestAllFauna, "devStressTestAllFauna", CoreDefaults.DevStressTestAllFauna);
            Scribe_Values.Look(ref reportMetricsIntervalHours, "reportMetricsIntervalHours", CoreDefaults.ReportMetricsIntervalHours);
            Scribe_Values.Look(ref logQueryMetrics, "logQueryMetrics", CoreDefaults.LogQueryMetrics);
            Scribe_Values.Look(ref logCacheMetrics, "logCacheMetrics", CoreDefaults.LogCacheMetrics);
            Scribe_Values.Look(ref logSnapshotTableMetrics, "logSnapshotTableMetrics", CoreDefaults.LogSnapshotTableMetrics);
            Scribe_Values.Look(ref logPresentationMetrics, "logPresentationMetrics", CoreDefaults.LogPresentationMetrics);
            Scribe_Values.Look(ref logLifecycleMetrics, "logLifecycleMetrics", CoreDefaults.LogLifecycleMetrics);
            Scribe_Values.Look(ref logWorkspaceMetrics, "logWorkspaceMetrics", CoreDefaults.LogWorkspaceMetrics);
            Scribe_Values.Look(ref logSafetyFloorClamps, "logSafetyFloorClamps", CoreDefaults.LogSafetyFloorClamps);
            Scribe_Values.Look(ref logPawnEvictions, "logPawnEvictions", CoreDefaults.LogPawnEvictions);
            Scribe_Values.Look(ref pawnEvictionTimeframeHours, "pawnEvictionTimeframeHours", CoreDefaults.PawnEvictionTimeframeHours);
        }

        /// <summary>Sanitizes the diagnostics settings to ensure they are within valid bounds and defaults.</summary>
        private void SanitizeDiagnostics(in RuntimeConfiguration runtime)
        {
            reportMetricsIntervalHours = runtime.ReportMetricsIntervalHours;
            pawnEvictionTimeframeHours = runtime.PawnEvictionTimeframeTicks / GenDate.TicksPerHour;
        }

        #endregion
    }
}
