using System.Reflection;
using EFT;
using EFT.Interactive;
using EFT.UI.BattleTimer;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace UntarControl.Client;

internal sealed class RoleGroupPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(WildSpawnTypeExtension), nameof(WildSpawnTypeExtension.Init));

    [PatchPostfix]
    private static void Postfix() => UnRoles.AddGroup();
}

// the game picks a brain in one switch on the role. a soldier wears another role while that runs: rogues hold ground,
// season 1's roaming black division chases, which is what a reaction team is for
internal sealed class BrainPatch : ModulePatch
{
    internal static bool Chaser = true;

    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(StandartBotBrain), nameof(StandartBotBrain.Activate));

    // the backport hands the soldiers raider brains here, ours has to be first
    [PatchPrefix, HarmonyPriority(Priority.First)]
    private static void Prefix(StandartBotBrain __instance, out WildSpawnType __state)
    {
        var settings = __instance._owner.Profile.Info.Settings;
        __state = settings.Role;
        if (UnRoles.Contains(__state)) settings.Role = __state == UnRoles.Qrf && Chaser ? WildSpawnType.pmcBotBlackDivSeason : WildSpawnType.exUsec;
    }

    // before anyone else's postfix reads the role
    [PatchPostfix, HarmonyPriority(Priority.First)]
    private static void Postfix(StandartBotBrain __instance, WildSpawnType __state)
    {
        if (!UnRoles.Contains(__state)) return;
        __instance._owner.Profile.Info.Settings.Role = __state;
        // before ORBIT gets to look at him
        OtherMods.KeepFromOrbit(__instance._owner);
        if (__state == UnRoles.Qrf && Chaser) DropFixedRoute(__instance.BaseBrain, __instance._owner);
    }

    // black division only walks its own points, on the three maps that have them. a team goes where its killer is,
    // and that takes the ordinary walking layers
    private static void DropFixedRoute(BaseBrain brain, BotOwner owner)
    {
        if (brain == null) return;
        int route = -1;
        foreach (var layer in brain._layers)
            if (layer.Value.TryCast<BlackDivisionSeasonsPatrolLayer>() != null) route = layer.Key;
        if (route >= 0) brain.DeactivateLayer(route);
        brain.TryAddLayer(207, new FollowerPatrolLayer(owner, 2), true);
        brain.TryAddLayer(202, new PatrolAssaultLayer(owner, 0), true);
#if TESTING
        var names = new System.Text.StringBuilder();
        foreach (var layer in brain._activeLayers) names.Append(layer.Name()).Append(' ').Append(layer.Priority).Append(", ");
        Plugin.Logger.LogInfo($"[test] team brain {brain.ShortName()}, dropped layer {route}, active: {names}");
#endif
    }

    // the postfix is skipped when the game's own code throws
    [PatchFinalizer]
    private static void Finalizer(StandartBotBrain __instance, WildSpawnType __state)
    {
        if (UnRoles.Contains(__state)) __instance._owner.Profile.Info.Settings.Role = __state;
    }
}

internal sealed class RaidStartPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(GameWorld), nameof(GameWorld.OnGameStarted));

    [PatchPostfix]
    private static void Postfix(GameWorld __instance)
    {
        Plugin.Try("this raid's UN rules", () => UnTicker.Attach(__instance));
        Plugin.Try("this raid's modifiers", () => PerkTicker.Attach(__instance));
    }
}

// a team called in mid raid starts with its leader. the game holds his men back while a player is near their spawn,
// and after that for as long as the map is full, so he could be on his own for minutes
internal sealed class TeamPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(BotBossSpawn), nameof(BotBossSpawn.SpawnBossSupports));

    [PatchPrefix]
    private static void Prefix(BossLocationSpawn wave, ref bool forceSpawn)
    {
        if (wave != null && wave.BossType == UnRoles.Qrf) forceSpawn = true;
    }
}

// a rogue who hears something runs for cover and stays there as long as the noise goes on, on a busy map that's all raid.
// soldiers on duty only do that for real danger or a sound right next to them
internal sealed class HoldPatch : ModulePatch
{

    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(AdvAssaultTargetLayer), nameof(AdvAssaultTargetLayer.ShallUseNow));

    [PatchPostfix]
    private static void Postfix(AdvAssaultTargetLayer __instance, ref bool __result)
    {
        if (!__result || Duties.OnDuty.Count == 0) return;
        try
        {
            var soldier = __instance._owner;
            if (!Duties.OnDuty.Contains(soldier.Pointer)) return;
            var place = soldier.Memory.GoalTarget.GoalTarget;
            if (place != null)
            {
                // the game calls gunfire half a kilometre away danger too
                float reach = place.IsDanger ? 80f : 40f, time = place.IsDanger ? 20f : 8f;
                if (Time.time - place.CreatedTime < time && (place.Position - soldier.Position).sqrMagnitude < reach * reach) return;
            }
            __result = false;
        }
        catch (System.Exception e) { Plugin.Logger.LogError($"Hold check failed: {e}"); }
    }
}

// every way out starts here: the countdown, and paying for a car
internal sealed class ExitPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ExfiltrationPoint), nameof(ExfiltrationPoint.Proceed));

    [PatchPrefix]
    private static bool Prefix(ExfiltrationPoint __instance, Player player)
    {
        try { return UnTicker.Here?.MayLeave(__instance, player) ?? true; }
        catch (System.Exception e)
        {
            Plugin.Logger.LogError($"Exit check failed: {e}");
            return true;
        }
    }
}

internal sealed class ExitListPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ExitTimerPanel), nameof(ExitTimerPanel.UpdateVisitedStatus));

    [PatchPostfix]
    private static void Postfix(ExitTimerPanel __instance)
    {
        try { UnTicker.Here?.Mark(__instance); }
        catch (System.Exception e) { Plugin.Logger.LogError($"Exit list line failed: {e}"); }
    }
}

// the game has the rule for skill exits but no text of its own for it
internal sealed class SkillExitPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ExfiltrationRequirement), nameof(ExfiltrationRequirement.GetLocalizedTip));

    [PatchPostfix]
    private static void Postfix(ExfiltrationRequirement __instance, ref string __result)
    {
        if (__instance.Requirement != ERequirementState.SkillLevel) return;
        try { __result = string.Format("UI/Quests/Conditions/SkillLevel{0}{1}".Localized(), __instance.Id.Localized(), __instance.Count); }
        catch (System.Exception e) { Plugin.Logger.LogError($"Skill exit text failed: {e}"); }
    }
}

// only takes the instance: the damage struct can't cross into a managed patch
internal sealed class HitPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Player), nameof(Player.ApplyDamageInfo));

    [PatchPrefix]
    private static void Prefix(Player __instance)
    {
        try { UnTicker.Raid?.BeforeHit(__instance); }
        catch (System.Exception e) { Plugin.Logger.LogError($"Hit check failed: {e}"); }
    }

    [PatchPostfix]
    private static void Postfix(Player __instance)
    {
        try { UnTicker.Raid?.OnHit(__instance); PerkTicker.Raid?.Hit(__instance); }
        catch (System.Exception e) { Plugin.Logger.LogError($"Hit check failed: {e}"); }
    }
}

// runs once the player has the container open in front of him
internal sealed class UnLootPatch(System.Type player) : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(player, nameof(Player.TryInteractionCallback));

    [PatchPostfix]
    private static void Postfix(Player __instance, LootableContainer container)
    {
        try
        {
            if (container && __instance.IsYourPlayer && UnContainersPatch.IsOurs(container)) UnTicker.Here?.OnLoot(container);
        }
        catch (System.Exception e) { Plugin.Logger.LogError($"UN container check failed: {e}"); }
    }
}
