using UnityEngine;
using Verse;

namespace OverHaulers
{
    /// <summary>
    /// [VIEW-06] Static texture registry holding custom bundled UI icons and vanilla fallback handles.
    /// Resolves bundled icons first, with vanilla and placeholder fallbacks.
    /// Target: Caravan Mass Capacity InfoCard breakdown icons ([P], [A], [I]).
    /// </summary>
    [StaticConstructorOnStartup]
    public static class Textures
    {
        #region 1. ICON HANDLES & LAZY RESOLUTION

        private static Texture2D prostheticIcon;
        private static Texture2D athleticIcon;
        private static Texture2D bandageIcon;

        /// <summary>UI icon for prosthetics/bionics ([P]).</summary>
        public static Texture2D ProstheticIcon => prostheticIcon ?? (prostheticIcon = ResolveProstheticIcon());

        /// <summary>UI icon for athletics/stamina ([A]).</summary>
        public static Texture2D AthleticIcon => athleticIcon ?? (athleticIcon = ResolveAthleticIcon());

        /// <summary>UI icon for injuries/deficits ([I]).</summary>
        public static Texture2D BandageIcon => bandageIcon ?? (bandageIcon = ResolveBandageIcon());

        /// <summary>
        /// Resolves the appropriate texture for the prosthetics/bionics UI icon ([P]).
        /// </summary>
        /// <returns>The resolved texture for the prosthetics/bionics UI icon.</returns>
        private static Texture2D ResolveProstheticIcon()
        {
            try
            {
                // 1. Try bundled mod texture
                Texture2D tex = ContentFinder<Texture2D>.Get("UI/Icons/Prosthetic", false);
                if (tex != null) return tex;

                // 2. Try vanilla medical prosthetic icon
                tex = ContentFinder<Texture2D>.Get("UI/Icons/Medical/Prosthetics", false);
                if (tex != null) return tex;

                // 3. Fallback to industrial component icon
                ThingDef componentDef = DefDatabase<ThingDef>.GetNamedSilentFail("ComponentIndustrial");
                if (componentDef?.uiIcon != null) return componentDef.uiIcon;
            }
            catch { }

            return BaseContent.WhiteTex;
        }

        /// <summary>
        /// Resolves the appropriate texture for the athletics/stamina UI icon ([A]).
        /// </summary>
        /// <returns>The resolved texture for the athletics/stamina UI icon.</returns>
        private static Texture2D ResolveAthleticIcon()
        {
            try
            {
                // 1. Try bundled mod texture
                Texture2D tex = ContentFinder<Texture2D>.Get("UI/Icons/Athletics", false);
                if (tex != null) return tex;

                // 2. Try vanilla hostility flee boot icon
                tex = ContentFinder<Texture2D>.Get("UI/Icons/HostilityResponse/Flee", false);
                if (tex != null) return tex;
            }
            catch { }

            return BaseContent.WhiteTex;
        }

        /// <summary>
        /// Resolves the appropriate texture for the injuries/deficits UI icon ([I]).
        /// </summary>
        /// <returns>The resolved texture for the injuries/deficits UI icon.</returns>
        private static Texture2D ResolveBandageIcon()
        {
            try
            {
                // 1. Try bundled mod texture
                Texture2D tex = ContentFinder<Texture2D>.Get("UI/Icons/Injury", false);
                if (tex != null) return tex;

                // 2. Try vanilla medical bandage icons
                tex = ContentFinder<Texture2D>.Get("UI/Icons/Medical/BandageWell", false);
                if (tex != null) return tex;

                tex = ContentFinder<Texture2D>.Get("UI/Icons/Medical/Bleeding", false);
                if (tex != null) return tex;
            }
            catch { }

            return BaseContent.WhiteTex;
        }

        #endregion
    }
}