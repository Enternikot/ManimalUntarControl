using System;
using System.Reflection;
using EFT;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace UntarControl.Client;

// the game rolls hostility once per player and raid, so a 50% chance means every pmc squad or none.
// this rolls it per squad
internal sealed class SquadOddsPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(BackendAdditionalHostilityMainCheckHostilityRule),
        nameof(BackendAdditionalHostilityMainCheckHostilityRule.EvaluateHostility), [typeof(BotGroupInnerHostilityData), typeof(PlayerHostilityData)]);

    [PatchPostfix]
    private static void Postfix(BotGroupInnerHostilityData botGroupHostilityData, PlayerHostilityData playerHostilityData, ref BotHostilityStatus __result)
    {
        try
        {
            var squad = botGroupHostilityData;
            if (__result is not (BotHostilityStatus.Enemy or BotHostilityStatus.Undefined) || squad.InitialBotRole is not (WildSpawnType.pmcUSEC or WildSpawnType.pmcBEAR) || !SeasonRaid.Is()) return;
            var side = playerHostilityData.Player?.Side;
            if (side is not (EPlayerSide.Usec or EPlayerSide.Bear)) return;
            var behaviour = side == EPlayerSide.Usec ? squad.BackendUsecBehaviour : squad.BackendBearBehaviour;
            if (behaviour != EWarnBehaviour.ChancedEnemies) return;
            // undefined leaves it to the later rules, so shooting at a friendly squad still turns it
            __result = Roll(squad) < (side == EPlayerSide.Usec ? squad.UsecEnemyChance : squad.BearEnemyChance) ? BotHostilityStatus.Enemy : BotHostilityStatus.Undefined;
        }
        catch (Exception e) { Plugin.Logger.LogError($"Squad odds failed: {e}"); }
    }

    // asked again and again, so the answer has to stay the same for a squad. the seed is the whole raid's
    internal static int Roll(BotGroupInnerHostilityData squad)
    {
        uint x = ((uint)squad.Seed ^ (uint)(squad.Pointer.ToInt64() >> 4)) * 2654435761u;
        x ^= x >> 15;
        x *= 2246822519u;
        x ^= x >> 13;
        return (int)(x % 100);
    }
}

// the stock "too close" routine shouts the scav line and shows the finger. Warnings does it for UN soldiers
internal sealed class StockWarningPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(BotGroupWarnData), nameof(BotGroupWarnData.UpdateDistToScavsPlayersAndWarnIntruders));

    [PatchPrefix]
    private static bool Prefix(BotGroupWarnData __instance)
    {
        try { return !UnRoles.Contains(__instance._group.InitialBotType); }
        catch { return true; }
    }
}
