using UnityEngine;
using Verse;

namespace OverHaulers
{
    public partial class Settings
    {
        #region 1. [SEC-10] ACCESSIBILITY & COLOR FIELDS

        public float iconScalePercent = PresentationDefaults.IconScalePercent;

        public PalettePreset activePalettePreset = PresentationDefaults.DefaultPalettePreset;
        public Color colorHealthy = PresentationDefaults.ColorHealthyDefault;
        public Color colorCritical = PresentationDefaults.ColorCriticalDefault;
        public Color colorBoosted = PresentationDefaults.ColorBoostedDefault;

        public bool prostheticColorOverride = PresentationDefaults.ProstheticColorOverride;
        public PalettePreset prostheticPalettePreset = PresentationDefaults.DefaultPalettePreset;
        public Color prostheticColorCritical = PresentationDefaults.ProstheticColorCriticalDefault;
        public Color prostheticColorHealthy = PresentationDefaults.ProstheticColorHealthyDefault;
        public Color prostheticColorBoosted = PresentationDefaults.ProstheticColorBoostedDefault;

        #endregion

        #region 2. [SEC-10] PALETTE APPLICATION & DEDICATED RESETS

        /// <summary>
        /// Applies a colour preset to the medical health palette and notifies listeners.
        /// </summary>
        /// <param name="preset">The preset to apply.</param>
        public void ApplyHealthPreset(PalettePreset preset)
        {
            ApplyHealthPresetValues(preset);
            NotifyValuesReset();
            NotifyPresentationMutated();
        }

        /// <summary>
        /// Applies a colour preset to the prosthetic efficiency palette and notifies listeners.
        /// </summary>
        /// <param name="preset">The preset to apply.</param>
        public void ApplyProstheticPreset(PalettePreset preset)
        {
            ApplyProstheticPresetValues(preset);
            NotifyValuesReset();
            NotifyPresentationMutated();
        }

        /// <summary>Resets only the breakdown icon scale to its factory default.</summary>
        public void ResetIconScale()
        {
            iconScalePercent = PresentationDefaults.IconScalePercent;
        }

        /// <summary>Resets only the medical health colour palette to its independent factory default.</summary>
        public void ResetHealthPalette()
        {
            ApplyHealthPresetValues(PresentationDefaults.DefaultPalettePreset);
        }

        /// <summary>Resets only the prosthetic efficiency override and colour palette to its independent factory default.</summary>
        public void ResetProstheticPalette()
        {
            prostheticColorOverride = PresentationDefaults.ProstheticColorOverride;
            ApplyProstheticPresetValues(PresentationDefaults.DefaultPalettePreset);
        }

        /// <summary>Resets all accessibility sections (icon scale, medical health palette, and prosthetic palette).</summary>
        public void ResetAccessibility()
        {
            ResetIconScale();
            ResetHealthPalette();
            ResetProstheticPalette();
        }

        /// <summary>
        /// Updates the medical health palette fields for the specified preset without emitting change notifications.
        /// </summary>
        /// <param name="preset">The preset to apply.</param>
        private void ApplyHealthPresetValues(PalettePreset preset)
        {
            activePalettePreset = preset;
            if (preset == PalettePreset.Custom) return;

            PresentationDefaults.ResolveHealthPresetColors(
                preset,
                out colorCritical,
                out colorHealthy,
                out colorBoosted);
        }

        /// <summary>
        /// Updates the prosthetic palette fields for the specified preset without emitting change notifications.
        /// </summary>
        /// <param name="preset">The preset to apply.</param>
        private void ApplyProstheticPresetValues(PalettePreset preset)
        {
            prostheticPalettePreset = preset;
            if (preset == PalettePreset.Custom) return;

            PresentationDefaults.ResolveProstheticPresetColors(
                preset,
                out prostheticColorCritical,
                out prostheticColorHealthy,
                out prostheticColorBoosted);
        }

        #endregion

        #region 3. [SEC-10] SERIALIZATION & SANITISATION

        /// <summary>Exposes the accessibility settings for serialization.</summary>
        private void ExposeAccessibility()
        {
            Scribe_Values.Look(ref iconScalePercent, "iconScalePercent", PresentationDefaults.IconScalePercent);
            Scribe_Values.Look(ref activePalettePreset, "activePalettePreset", PresentationDefaults.DefaultPalettePreset);
            Scribe_Values.Look(ref colorHealthy, "colorHealthy", PresentationDefaults.ColorHealthyDefault);
            Scribe_Values.Look(ref colorCritical, "colorCritical", PresentationDefaults.ColorCriticalDefault);
            Scribe_Values.Look(ref colorBoosted, "colorBoosted", PresentationDefaults.ColorBoostedDefault);
            Scribe_Values.Look(ref prostheticColorOverride, "prostheticColorOverride", PresentationDefaults.ProstheticColorOverride);
            Scribe_Values.Look(ref prostheticPalettePreset, "prostheticPalettePreset", PresentationDefaults.DefaultPalettePreset);
            Scribe_Values.Look(ref prostheticColorCritical, "prostheticColorCritical", PresentationDefaults.ProstheticColorCriticalDefault);
            Scribe_Values.Look(ref prostheticColorHealthy, "prostheticColorHealthy", PresentationDefaults.ProstheticColorHealthyDefault);
            Scribe_Values.Look(ref prostheticColorBoosted, "prostheticColorBoosted", PresentationDefaults.ProstheticColorBoostedDefault);
        }

        /// <summary>Sanitizes the accessibility settings to ensure they are within valid bounds and defaults.</summary>
        private void SanitizeAccessibility()
        {
            if (!System.Enum.IsDefined(typeof(PalettePreset), activePalettePreset)) activePalettePreset = PresentationDefaults.DefaultPalettePreset;
            if (!System.Enum.IsDefined(typeof(PalettePreset), prostheticPalettePreset)) prostheticPalettePreset = PresentationDefaults.DefaultPalettePreset;

            iconScalePercent = ConfigBounds.ClampFloatUntracked(iconScalePercent, PresentationDefaults.IconScalePercent, PresentationDefaults.IconScalePercentMin, PresentationDefaults.IconScalePercentMax);
            colorHealthy = SaneColor(colorHealthy, PresentationDefaults.ColorHealthyDefault);
            colorCritical = SaneColor(colorCritical, PresentationDefaults.ColorCriticalDefault);
            colorBoosted = SaneColor(colorBoosted, PresentationDefaults.ColorBoostedDefault);
            prostheticColorCritical = SaneColor(prostheticColorCritical, PresentationDefaults.ProstheticColorCriticalDefault);
            prostheticColorHealthy = SaneColor(prostheticColorHealthy, PresentationDefaults.ProstheticColorHealthyDefault);
            prostheticColorBoosted = SaneColor(prostheticColorBoosted, PresentationDefaults.ProstheticColorBoostedDefault);
        }

        #endregion
    }
}