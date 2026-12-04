using System;
using System.Globalization;
using Verse;

namespace OverHaulers
{
    #region 1. [SEC-00] SCHEMA VERSION & NOTICE MODELS

    /// <summary>
    /// [SEC-00] Comparable Major.Minor settings schema version avoiding floating-point and lexical comparison bugs.
    /// </summary>
    public readonly struct SettingsSchemaVersion : IComparable<SettingsSchemaVersion>, IEquatable<SettingsSchemaVersion>
    {
        public readonly int Major;
        public readonly int Minor;

        /// <summary>
        /// Initializes a new instance of the <see cref="SettingsSchemaVersion"/> struct.
        /// </summary>
        /// <param name="major">The major schema version number.</param>
        /// <param name="minor">The minor sub-version number.</param>
        public SettingsSchemaVersion(int major, int minor)
        {
            Major = major;
            Minor = minor;
        }

        /// <summary>Compares this schema version against <paramref name="other"/>.</summary>
        public int CompareTo(SettingsSchemaVersion other)
        {
            int majorCmp = Major.CompareTo(other.Major);
            return majorCmp != 0 ? majorCmp : Minor.CompareTo(other.Minor);
        }

        /// <summary>Returns true when both major and minor version numbers match.</summary>
        public bool Equals(SettingsSchemaVersion other) => Major == other.Major && Minor == other.Minor;

        /// <inheritdoc />
        public override bool Equals(object obj) => obj is SettingsSchemaVersion other && Equals(other);

        /// <inheritdoc />
        public override int GetHashCode()
        {
            unchecked { return (Major * 397) ^ Minor; }
        }

        /// <inheritdoc />
        public override string ToString() =>
            Major.ToString(CultureInfo.InvariantCulture) + "." + Minor.ToString(CultureInfo.InvariantCulture);

        public static bool operator ==(SettingsSchemaVersion left, SettingsSchemaVersion right) => left.Equals(right);
        public static bool operator !=(SettingsSchemaVersion left, SettingsSchemaVersion right) => !left.Equals(right);
        public static bool operator <(SettingsSchemaVersion left, SettingsSchemaVersion right) => left.CompareTo(right) < 0;
        public static bool operator <=(SettingsSchemaVersion left, SettingsSchemaVersion right) => left.CompareTo(right) <= 0;
        public static bool operator >(SettingsSchemaVersion left, SettingsSchemaVersion right) => left.CompareTo(right) > 0;
        public static bool operator >=(SettingsSchemaVersion left, SettingsSchemaVersion right) => left.CompareTo(right) >= 0;
    }

    #endregion

    public partial class Settings
    {
        #region 2. [SEC-00] MIGRATION TABLE & NOTICE TYPES

        private enum SchemaNoticeKind : byte
        {
            None = 0,
            Migrated = 1,
            NewerSchema = 2
        }

        private readonly struct MigrationStep
        {
            public readonly SettingsSchemaVersion TargetVersion;
            public readonly Action<Settings> Apply;

            public MigrationStep(SettingsSchemaVersion targetVersion, Action<Settings> apply)
            {
                TargetVersion = targetVersion;
                Apply = apply;
            }
        }

        private struct PendingSchemaNotice
        {
            public SchemaNoticeKind Kind;
            public SettingsSchemaVersion LoadedSchema;
        }

        /// <summary>
        /// Ordered declarative migration steps executed in ascending order whenever loaded schema &lt; current schema.
        /// Minor 1–5 field renames can use <see cref="MigrateRenamedValue{T}"/> inline without creating dedicated per-version methods.
        /// </summary>
        private static readonly MigrationStep[] MigrationSteps =
        {
            new MigrationStep(new SettingsSchemaVersion(1, 0), s => s.ApplyAccessibilityDecouplingV1_0())
        };

        /// <summary>Current major.minor schema version compiled into this build.</summary>
        public static SettingsSchemaVersion CurrentSchemaVersion =>
            new SettingsSchemaVersion(CurrentSettingsVersion, CurrentSettingsSubVersion);

        /// <summary>True when the loaded settings file belongs to a newer schema and must not be overwritten.</summary>
        public bool IsSettingsWriteProtected => isSettingsWriteProtected;

        #endregion

        #region 3. [SEC-00] PUBLIC MIGRATION & JOURNAL EMISSION API

        /// <summary>
        /// Executes all registered forward migration steps strictly within <c>(fromVersion, toVersion]</c>.
        /// Must run during <see cref="LoadSaveMode.LoadingVars"/> while legacy XML nodes remain readable via Scribe.
        /// </summary>
        /// <param name="fromVersion">The loaded source schema version.</param>
        /// <param name="toVersion">The target schema version to migrate up to.</param>
        public void Migrate(SettingsSchemaVersion fromVersion, SettingsSchemaVersion toVersion)
        {
            if (fromVersion >= toVersion) return;

            for (int i = 0; i < MigrationSteps.Length; i++)
            {
                MigrationStep step = MigrationSteps[i];
                if (step.TargetVersion > fromVersion && step.TargetVersion <= toVersion)
                {
                    step.Apply?.Invoke(this);
                }
            }
        }

        /// <summary>
        /// Emits any deferred friendly schema migration or rollback notice once Keyed XMLs are loaded,
        /// and persists forward migrations automatically without touching newer-schema files on disk.
        /// </summary>
        public void EmitPendingSchemaNotices()
        {
            PendingSchemaNotice notice = pendingSchemaNotice;
            pendingSchemaNotice = default(PendingSchemaNotice);

            if (notice.Kind == SchemaNoticeKind.Migrated)
            {
                OHLog.Event(
                    "OverHaulers_Event_Settings_Migrated",
                    notice.LoadedSchema.ToString(),
                    CurrentSchemaVersion.ToString());

                try
                {
                    Write();
                }
                catch (Exception ex)
                {
                    OHLog.Warn("Settings.MigrationWrite", ex, "Could not persist migrated mod settings automatically.");
                }
            }
            else if (notice.Kind == SchemaNoticeKind.NewerSchema)
            {
                OHLog.Event(
                    "OverHaulers_Event_Settings_SchemaNewerProtected",
                    notice.LoadedSchema.ToString(),
                    CurrentSchemaVersion.ToString());
            }
        }

        /// <summary>
        /// Verifies that all registered <see cref="MigrationSteps"/> are strictly ascending
        /// and do not exceed <see cref="CurrentSchemaVersion"/>.
        /// </summary>
        /// <param name="errorDetail">Outputs the first ordering violation if invalid; otherwise null.</param>
        /// <returns>True when the migration table is valid; otherwise, false.</returns>
        internal static bool AreMigrationStepsOrdered(out string errorDetail)
        {
            SettingsSchemaVersion current = CurrentSchemaVersion;
            for (int i = 0; i < MigrationSteps.Length; i++)
            {
                SettingsSchemaVersion target = MigrationSteps[i].TargetVersion;
                if (target.Major < 0 || target.Minor < 0)
                {
                    errorDetail = "Migration step " + i + " has a negative schema version (" + target + ").";
                    return false;
                }
                if (target > current)
                {
                    errorDetail = "Migration step " + i + " (" + target + ") exceeds CurrentSchemaVersion (" + current + ").";
                    return false;
                }
                if (MigrationSteps[i].Apply == null)
                {
                    errorDetail = "Migration step " + i + " (" + target + ") has a null delegate.";
                    return false;
                }
                if (i > 0 && target <= MigrationSteps[i - 1].TargetVersion)
                {
                    errorDetail = "Migration step " + i + " (" + target + ") is not strictly greater than previous step (" + MigrationSteps[i - 1].TargetVersion + ").";
                    return false;
                }
            }

            errorDetail = null;
            return true;
        }

        #endregion

        #region 4. [SEC-00] LOAD ORCHESTRATION

        /// <summary>
        /// Evaluates loaded settings schema version, executing forward migrations or recording
        /// a non-destructive rollback notice when a newer schema is encountered.
        /// </summary>
        internal void EvaluateSchemaState()
        {
            int safeMajor = settingsVersion < 0 ? 0 : settingsVersion;
            int safeMinor = settingsSubVersion < 0 ? 0 : settingsSubVersion;

            SettingsSchemaVersion loadedSchema = new SettingsSchemaVersion(safeMajor, safeMinor);
            SettingsSchemaVersion currentSchema = CurrentSchemaVersion;
            isSettingsWriteProtected = loadedSchema > currentSchema;

            if (loadedSchema < currentSchema)
            {
                Migrate(loadedSchema, currentSchema);
                settingsVersion = CurrentSettingsVersion;
                settingsSubVersion = CurrentSettingsSubVersion;

                pendingSchemaNotice = new PendingSchemaNotice
                {
                    Kind = SchemaNoticeKind.Migrated,
                    LoadedSchema = loadedSchema
                };
            }
            else if (isSettingsWriteProtected)
            {
                pendingSchemaNotice = new PendingSchemaNotice
                {
                    Kind = SchemaNoticeKind.NewerSchema,
                    LoadedSchema = loadedSchema
                };
            }
        }

        #endregion

        #region 5. [SEC-00] SCHEMA STEP IMPLEMENTATIONS

        /// <summary>
        /// Migrates pre-versioned (v0.0) accessibility settings to independent Health and Prosthetic palettes (v1.0).
        /// </summary>
        private void ApplyAccessibilityDecouplingV1_0()
        {
            TryReadLegacyValue("customProstheticPalette", false, out bool legacyCustomProsthetic);

            if (legacyCustomProsthetic)
            {
                // Preserve user's explicit custom prosthetic RGB sliders as Custom preset.
                prostheticPalettePreset = PalettePreset.Custom;
            }
            else if (prostheticColorOverride)
            {
                // Preserve exact visual output for users who had prosthetic coloring enabled mirroring Health.
                prostheticPalettePreset = activePalettePreset;
                prostheticColorCritical = colorCritical;
                prostheticColorHealthy = colorHealthy;
                prostheticColorBoosted = colorBoosted;
            }
            else
            {
                // Users who never enabled prosthetic coloring receive the new independent Brown/White/Purple defaults.
                ResetProstheticPalette();
            }
        }

        #endregion

        #region 6. [SEC-00] PRIVATE SCRIBE PRIMITIVES

        /// <summary>
        /// Returns true when the currently loading XML settings parent contains <paramref name="key"/>.
        /// </summary>
        /// <param name="key">The XML element name to inspect.</param>
        /// <returns>True if present during <see cref="LoadSaveMode.LoadingVars"/>; otherwise, false.</returns>
        private static bool HasSavedKey(string key)
        {
            return Scribe.mode == LoadSaveMode.LoadingVars &&
                Scribe.loader?.curXmlParent != null &&
                !string.IsNullOrEmpty(key) &&
                Scribe.loader.curXmlParent[key] != null;
        }

        /// <summary>
        /// Reads a retired or legacy XML scalar/value key during <see cref="LoadSaveMode.LoadingVars"/> only if present in the saved XML.
        /// Supports <see cref="Scribe_Values"/>-compatible types (primitives, strings, enums, <see cref="UnityEngine.Color"/>); does not support collections.
        /// </summary>
        /// <typeparam name="T">A scalar, string, enum, or Color type supported by <see cref="Scribe_Values.Look{T}"/>.</typeparam>
        /// <param name="key">The legacy XML element name.</param>
        /// <param name="fallback">Fallback value returned when the key is absent.</param>
        /// <param name="value">Outputs the parsed legacy value if present; otherwise <paramref name="fallback"/>.</param>
        /// <returns>True if the key was present in the loaded XML; otherwise, false.</returns>
        private static bool TryReadLegacyValue<T>(string key, T fallback, out T value)
        {
            if (!HasSavedKey(key))
            {
                value = fallback;
                return false;
            }

            value = fallback;
            Scribe_Values.Look(ref value, key, fallback);
            return true;
        }

        /// <summary>
        /// Migrates a renamed XML scalar/value setting into <paramref name="targetField"/> when <paramref name="oldKey"/>
        /// was saved and <paramref name="newKey"/> is not yet present.
        /// Supports <see cref="Scribe_Values"/>-compatible types (primitives, strings, enums, <see cref="UnityEngine.Color"/>); does not support collections.
        /// </summary>
        /// <typeparam name="T">A scalar, string, enum, or Color type supported by <see cref="Scribe_Values.Look{T}"/>.</typeparam>
        /// <param name="oldKey">The legacy XML element name.</param>
        /// <param name="newKey">The current XML element name.</param>
        /// <param name="targetField">The current settings field to populate when a legacy value is found.</param>
        /// <returns>True if a legacy value was read into <paramref name="targetField"/>; otherwise, false.</returns>
        private static bool MigrateRenamedValue<T>(string oldKey, string newKey, ref T targetField)
        {
            if (HasSavedKey(newKey)) return false;

            if (TryReadLegacyValue(oldKey, targetField, out T legacyValue))
            {
                targetField = legacyValue;
                return true;
            }

            return false;
        }

        #endregion
    }
}