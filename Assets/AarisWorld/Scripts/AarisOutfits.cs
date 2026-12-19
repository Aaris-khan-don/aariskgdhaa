using UnityEngine;

namespace Aaris.MapReview
{
    // These values are stored on device. Keep existing IDs stable.
    internal enum AarisOutfit { Vanguard, Firebrand, Ranger, Frostline }

    internal static class AarisOutfits
    {
        private const string Preference = "aaris.hero.outfit.v1";
        private static readonly string[] Names = { "VANGUARD", "FIREBRAND", "RANGER", "FROSTLINE" };
        internal static int Count => Names.Length;
        internal static string Name(AarisOutfit outfit) => Names[(int)outfit];

        internal static AarisOutfit Current
        {
            get
            {
                int value = PlayerPrefs.GetInt(Preference, 0);
                return (uint)value < Count ? (AarisOutfit)value : AarisOutfit.Vanguard;
            }
        }

        internal static AarisOutfit Step(AarisOutfit current, int direction) =>
            (AarisOutfit)(((int)current + Count + direction) % Count);

        internal static void Select(AarisOutfit outfit)
        {
            // SetInt updates memory immediately. Only flush at a lifecycle
            // boundary, never on each tap while comparing outfits.
            PlayerPrefs.SetInt(Preference, (int)outfit);
        }
    }
}
