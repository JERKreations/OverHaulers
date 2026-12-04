using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace OverHaulers
{
    /// <summary>
    /// [SEC-10] Linear presentation layout for Tab 3 (Accessibility &amp; UI).
    /// Provides independent controls for Breakdown Icon Scaling, the Medical Health color palette,
    /// and the Prosthetic &amp; Implant color palette, each with a dedicated reset, dropdown preset selector,
    /// live 3-stop gradient preview, and RGB channel customization.
    /// Resides under Source/Settings/Views/.
    /// </summary>
    public static partial class SettingsView
    {
        #region 1. STATIC PRESET TABLE

        private static readonly PalettePreset[] SelectablePalettePresets =
        {
            PalettePreset.Default,
            PalettePreset.Deuteranopia,
            PalettePreset.Tritanopia,
            PalettePreset.HighContrast,
            PalettePreset.Custom
        };

        #endregion

        #region 2. CANONICAL TAB ENTRY POINT

        /// <summary>
        /// Renders the contents of the Accessibility tab across three independent sections:
        /// icon scaling, medical health palette, and prosthetic efficiency palette.
        /// </summary>
        /// <param name="ui">The settings layout context for positioning and rendering UI elements.</param>
        /// <param name="settings">The settings object containing the current accessibility and UI preferences.</param>
        public static void DrawAccessibilityTabContents(ref SettingsLayout ui, Settings settings)
        {
            // 1. Breakdown Icon Scale
            ui.HeaderWithResetKey("OverHaulers_IconScaleHeader", settings.ResetIconScale, SettingMutationScope.Presentation);
            string scaleReadout = settings.iconScalePercent.ToString("P0");
            string scaleLabel = "OverHaulers_IconScaleLabel".Translate(scaleReadout).ToString();
            ui.Slider(
                scaleLabel,
                ref settings.iconScalePercent,
                PresentationDefaults.IconScalePercentMin,
                PresentationDefaults.IconScalePercentMax,
                step: 0.01f,
                mutationScope: SettingMutationScope.Presentation
            );
            ui.DescriptionKey("OverHaulers_IconScale_Desc");
            ui.Divider();

            // 2. Medical Health Color Palette (Independent)
            ui.HeaderWithResetKey("OverHaulers_ColorPaletteHeader", settings.ResetHealthPalette, SettingMutationScope.Presentation);
            ui.DescriptionKey("OverHaulers_Accessibility_Desc");
            ui.Gap(SettingsViewUtilities.CompactGap);

            DrawPaletteEditor(
                ref ui,
                ref settings.activePalettePreset,
                settings.ApplyHealthPreset,
                ref settings.colorCritical,
                ref settings.colorHealthy,
                ref settings.colorBoosted,
                "OverHaulers_ColorCriticalLabel",
                "OverHaulers_ColorHealthyLabel",
                "OverHaulers_ColorBoostedLabel",
                prosthetic: false);

            ui.Divider();

            // 3. Prosthetic & Implant Color Palette (Independent)
            ui.HeaderWithResetKey("OverHaulers_ProstheticPaletteHeader", settings.ResetProstheticPalette, SettingMutationScope.Presentation);
            ui.DescriptionKey("OverHaulers_ProstheticPalette_Desc");
            ui.ToggleKey("OverHaulers_ProstheticPalette_Enable", ref settings.prostheticColorOverride, mutationScope: SettingMutationScope.Presentation);
            ui.Gap(SettingsViewUtilities.CompactGap);

            bool guiEnabled = GUI.enabled;
            try
            {
                GUI.enabled = guiEnabled && settings.prostheticColorOverride;
                DrawPaletteEditor(
                    ref ui,
                    ref settings.prostheticPalettePreset,
                    settings.ApplyProstheticPreset,
                    ref settings.prostheticColorCritical,
                    ref settings.prostheticColorHealthy,
                    ref settings.prostheticColorBoosted,
                    "OverHaulers_ProstheticColorCriticalLabel",
                    "OverHaulers_ProstheticColorHealthyLabel",
                    "OverHaulers_ProstheticColorBoostedLabel",
                    prosthetic: true);
            }
            finally
            {
                GUI.enabled = guiEnabled;
            }

            ui.Gap(SettingsViewUtilities.GroupGap);
        }

        #endregion

        #region 3. SHARED PALETTE EDITOR, DROPDOWN & GRADIENT PREVIEW

        /// <summary>
        /// Renders a complete palette editor block consisting of a preset dropdown selector,
        /// a 32-segment gradient preview, and three RGB customizer rows.
        /// </summary>
        /// <param name="ui">The layout context for drawing the palette editor.</param>
        /// <param name="activePreset">The currently active palette preset.</param>
        /// <param name="applyPreset">The action to apply a new palette preset.</param>
        /// <param name="critical">The color representing the critical state.</param>
        /// <param name="healthy">The color representing the healthy state.</param>
        /// <param name="boosted">The color representing the boosted state.</param>
        /// <param name="criticalLabelKey">The localization key for the critical color label.</param>
        /// <param name="healthyLabelKey">The localization key for the healthy color label.</param>
        /// <param name="boostedLabelKey">The localization key for the boosted color label.</param>
        /// <param name="prosthetic">Whether the palette editor is for prosthetic colors.</param>
        private static void DrawPaletteEditor(
            ref SettingsLayout ui,
            ref PalettePreset activePreset,
            Action<PalettePreset> applyPreset,
            ref Color critical,
            ref Color healthy,
            ref Color boosted,
            string criticalLabelKey,
            string healthyLabelKey,
            string boostedLabelKey,
            bool prosthetic)
        {
            DrawPresetDropdownRow(ref ui, activePreset, applyPreset);
            ui.Gap(SettingsViewUtilities.CompactGap);

            DrawLiveGradientPreview(ref ui, critical, healthy, boosted, prosthetic);
            ui.Gap(SettingsViewUtilities.CompactGap);

            bool anyChannelChanged = false;
            anyChannelChanged |= DrawColorCustomizerRow(ref ui, SettingsViewUtilities.CachedText(criticalLabelKey), ref critical);
            ui.Gap(SettingsViewUtilities.CompactGap);
            anyChannelChanged |= DrawColorCustomizerRow(ref ui, SettingsViewUtilities.CachedText(healthyLabelKey), ref healthy);
            ui.Gap(SettingsViewUtilities.CompactGap);
            anyChannelChanged |= DrawColorCustomizerRow(ref ui, SettingsViewUtilities.CachedText(boostedLabelKey), ref boosted);

            if (anyChannelChanged)
            {
                activePreset = PalettePreset.Custom;
                SettingsViewUtilities.OnSettingMutated(SettingMutationScope.Presentation);
            }
        }

        /// <summary>
        /// Draws a single-row dropdown selector collapsing all palette presets into a FloatMenu.
        /// </summary>
        /// <param name="ui">The layout context for drawing the row.</param>
        /// <param name="currentPreset">The currently selected palette preset.</param>
        /// <param name="applyPreset">The action to apply a new palette preset.</param>
        private static void DrawPresetDropdownRow(
            ref SettingsLayout ui,
            PalettePreset currentPreset,
            Action<PalettePreset> applyPreset)
        {
            string label = SettingsViewUtilities.CachedText("OverHaulers_PalettePresetLabel");
            string buttonText = GetPresetLabel(currentPreset) + " ▼";

            float maxButtonWidth = ui.Width > 500f ? 354f : ui.Width * 0.55f;
            Vector2 btnSize = SettingsViewUtilities.ButtonSize(
                buttonText,
                maxButtonWidth,
                minWidth: Math.Min(260f, maxButtonWidth),
                minHeight: 26f);

            float labelWidth = Math.Max(1f, ui.Width - btnSize.x - SettingsViewUtilities.ControlGap);
            float rowHeight = Math.Max(btnSize.y, SettingsViewUtilities.CalcTextHeight(label, labelWidth, GameFont.Small));

            Rect labelRect = new Rect(ui.X, ui.Y + Math.Max(0f, (rowHeight - 22f) * 0.5f), labelWidth, rowHeight);
            Rect buttonRect = new Rect(ui.X + ui.Width - btnSize.x, ui.Y + Math.Max(0f, (rowHeight - btnSize.y) * 0.5f), btnSize.x, btnSize.y);

            Widgets.Label(labelRect, label);
            if (SettingsViewUtilities.DrawButton(buttonRect, buttonText))
            {
                OpenPresetDropdownMenu(currentPreset, applyPreset);
            }

            ui.Y += rowHeight + SettingsViewUtilities.CompactGap;
        }

        /// <summary>
        /// Opens a FloatMenu allowing selection of any configured palette preset.
        /// </summary>
        /// <param name="currentPreset">The currently selected palette preset.</param>
        /// <param name="applyPreset">The action to apply a new palette preset.</param>
        private static void OpenPresetDropdownMenu(PalettePreset currentPreset, Action<PalettePreset> applyPreset)
        {
            List<FloatMenuOption> options = new List<FloatMenuOption>(SelectablePalettePresets.Length);
            for (int i = 0; i < SelectablePalettePresets.Length; i++)
            {
                PalettePreset candidate = SelectablePalettePresets[i];
                string text = candidate == currentPreset
                    ? "✓ " + GetPresetLabel(candidate)
                    : GetPresetLabel(candidate);
                options.Add(new FloatMenuOption(text, () => applyPreset(candidate)));
            }

            Find.WindowStack.Add(new FloatMenu(options));
        }

        /// <summary>
        /// Resolves the cached localized display label for a palette preset.
        /// </summary>
        private static string GetPresetLabel(PalettePreset preset)
        {
            switch (preset)
            {
                case PalettePreset.Default: return SettingsViewUtilities.CachedText("OverHaulers_PresetDefault");
                case PalettePreset.Deuteranopia: return SettingsViewUtilities.CachedText("OverHaulers_PresetDeuteranopia");
                case PalettePreset.Tritanopia: return SettingsViewUtilities.CachedText("OverHaulers_PresetTritanopia");
                case PalettePreset.HighContrast: return SettingsViewUtilities.CachedText("OverHaulers_PresetHighContrast");
                default: return SettingsViewUtilities.CachedText("OverHaulers_PresetCustom");
            }
        }

        /// <summary>
        /// Draws a live 32-segment preview bar for the supplied three-stop color gradient.
        /// </summary>
        /// <param name="ui">The layout context for drawing the preview.</param>
        /// <param name="critical">The color representing the critical state.</param>
        /// <param name="healthy">The color representing the healthy state.</param>
        /// <param name="boosted">The color representing the boosted state.</param>
        /// <param name="prosthetic">Whether the preview is for prosthetic colors.</param>
        private static void DrawLiveGradientPreview(ref SettingsLayout ui, Color critical, Color healthy, Color boosted, bool prosthetic)
        {
            GameFont origFont = Text.Font;
            Color origColor = GUI.color;
            TextAnchor origAnchor = Text.Anchor;

            try
            {
                Text.Font = GameFont.Tiny;
                GUI.color = SettingsLayout.MutedTextColor;
                string headerKey = prosthetic ? "OverHaulers_ProstheticGradientPreviewHeader" : "OverHaulers_GradientPreviewHeader";
                Widgets.Label(new Rect(ui.X, ui.Y, ui.Width, 20f), SettingsViewUtilities.CachedText(headerKey));
                ui.Y += 22f;

                const float barHeight = 16f;
                Rect barRect = new Rect(ui.X, ui.Y, ui.Width, barHeight);
                Widgets.DrawBoxSolid(barRect.ExpandedBy(1f), Color.black);

                const int segments = 32;
                float segmentWidth = ui.Width / segments;
                for (int i = 0; i < segments; i++)
                {
                    float t = (float)i / (segments - 1);
                    Color segColor = t <= 0.5f
                        ? Color.Lerp(critical, healthy, t / 0.5f)
                        : Color.Lerp(healthy, boosted, (t - 0.5f) / 0.5f);

                    Widgets.DrawBoxSolid(new Rect(barRect.x + (i * segmentWidth), barRect.y, segmentWidth + 0.5f, barHeight), segColor);
                }
                ui.Y += barHeight + 3f;

                Rect tickRect = new Rect(ui.X, ui.Y, ui.Width, 16f);
                GUI.color = SettingsLayout.MutedTextColor;
                Widgets.Label(tickRect.LeftPart(0.20f), (prosthetic ? 0.5f : 0f).ToString("P0"));
                Text.Anchor = TextAnchor.UpperCenter;
                Widgets.Label(tickRect, 1f.ToString("P0"));
                Text.Anchor = TextAnchor.UpperRight;
                Widgets.Label(tickRect.RightPart(0.20f), (prosthetic ? 1.5f : 2f).ToString("P0") + "+");
                ui.Y += 20f;
            }
            finally
            {
                Text.Anchor = origAnchor;
                GUI.color = origColor;
                Text.Font = origFont;
            }
        }

        #endregion

        #region 4. RGB COLOR CHANNEL CUSTOMIZATION ROWS

        /// <summary>
        /// Draws a row for customizing an RGB color with live swatch preview and individual channel sliders.
        /// Returns true when any color channel mutated.
        /// </summary>
        /// <param name="ui">The layout context for drawing the row.</param>
        /// <param name="label">The label for the color customizer row.</param>
        /// <param name="color">The color value to be customized.</param>
        /// <returns>True if any color channel was changed, false otherwise.</returns>
        private static bool DrawColorCustomizerRow(ref SettingsLayout ui, string label, ref Color color)
        {
            // 1. Label and Live Color Swatch Box
            Rect labelRect = new Rect(ui.X, ui.Y, ui.Width - 36f, 22f);
            Rect swatchRect = new Rect(ui.X + ui.Width - 30f, ui.Y, 30f, 20f);

            Widgets.Label(labelRect, label);
            Widgets.DrawBoxSolid(swatchRect.ExpandedBy(1f), Color.black);
            Widgets.DrawBoxSolid(swatchRect, color);
            ui.Y += 24f;

            // 2. 3-Column RGB Sliders with Manual Entry Fields
            float gap = SettingsViewUtilities.ControlGap;
            float colWidth = (ui.Width - (gap * 2f)) / 3f;

            Rect rRect = new Rect(ui.X, ui.Y, colWidth, 26f);
            Rect gRect = new Rect(ui.X + colWidth + gap, ui.Y, colWidth, 26f);
            Rect bRect = new Rect(ui.X + (colWidth * 2f) + (gap * 2f), ui.Y, colWidth, 26f);

            bool rChanged = ui.DrawSliderInputUnit(rRect, SettingsViewUtilities.CachedText("OverHaulers_Channel_R"), ref color.r, 0f, 1f, step: 0.01f);
            bool gChanged = ui.DrawSliderInputUnit(gRect, SettingsViewUtilities.CachedText("OverHaulers_Channel_G"), ref color.g, 0f, 1f, step: 0.01f);
            bool bChanged = ui.DrawSliderInputUnit(bRect, SettingsViewUtilities.CachedText("OverHaulers_Channel_B"), ref color.b, 0f, 1f, step: 0.01f);

            ui.Y += 30f;
            return rChanged || gChanged || bChanged;
        }

        #endregion
    }
}