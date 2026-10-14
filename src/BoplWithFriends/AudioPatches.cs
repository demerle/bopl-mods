using System.Text.RegularExpressions;
using HarmonyLib;

namespace BoplWithFriends;

/// <summary>
/// Some sounds are looked up per player id: "beamCharge1".."beamCharge4", "slimeJump1".."4",
/// "slimeLand1".."4". Players 5+ ask for e.g. "beamCharge7", which doesn't exist.
/// For Beam that is fatal: PlayInterruptable returns index -1, Beam's OnEnter throws before
/// creating its orb, and every peer's simulation then throws (round aborted for everyone).
/// Map ids above 4 back onto 1..4 so they reuse an existing sound.
/// </summary>
public static class AudioPatches
{
    static readonly Regex PerPlayerSound = new(@"^(beamCharge|slimeJump|slimeLand)(\d+)$", RegexOptions.Compiled);

    internal static string Remap(string name)
    {
        if (name == null)
            return null;
        Match m = PerPlayerSound.Match(name);
        if (!m.Success || !int.TryParse(m.Groups[2].Value, out int id) || id <= 4)
            return name;
        return m.Groups[1].Value + ((id - 1) % 4 + 1);
    }

    [HarmonyPatch(typeof(AudioManager), nameof(AudioManager.PlayInterruptable))]
    static class PlayInterruptable_Remap_Patch
    {
        static void Prefix(ref string name) => name = Remap(name);
    }

    [HarmonyPatch(typeof(AudioManager), nameof(AudioManager.Play), typeof(string), typeof(float))]
    static class Play2_Remap_Patch
    {
        static void Prefix(ref string name) => name = Remap(name);
    }

    [HarmonyPatch(typeof(AudioManager), nameof(AudioManager.Play), typeof(string), typeof(float), typeof(float))]
    static class Play3_Remap_Patch
    {
        static void Prefix(ref string name) => name = Remap(name);
    }
}
