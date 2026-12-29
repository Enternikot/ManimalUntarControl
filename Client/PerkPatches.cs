using System;
using System.Collections.Generic;
using System.Reflection;
using Comfort.Common;
using CommonAssets.Scripts.Game;
using EFT;
using EFT.HealthSystem;
using EFT.Interactive;
using EFT.InventoryLogic;
using EFT.SeasonalPerks;
using EFT.UI;
using EFT.UI.Insurance;
using EFT.UI.Matchmaker;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using SPTushonka.Reflection.Patching;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace UntarControl.Client;

internal static class PerkPatches
{
    internal static IEnumerable<ModulePatch> All() =>
    [
        new ShotPatch(), new RocketPatch(), new GrenadePatch(), new HurtPatch(), new LootPatch(), new MagazinePatch(), new CheckPatch(),
        new ReloadPatch(), new CarryPatch(), new FriendPatch(), new NoScavPatch(), new InsurerPatch(), new EuroPatch(), new EuroRowPatch(), new WalletPatch(), new PadlockPatch()
    ];

    internal static void Tell(string what, Player person, string action, Item item = null)
    {
        try
        {
            if (PerkTicker.Raid is { } raid && person && person.Pointer == raid.Me.Pointer) raid.Happened(action, item);
        }
        catch (Exception e) { Plugin.Logger.LogError($"{what} check failed: {e}"); }
    }
}

internal sealed class ShotPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Player.FirearmController), nameof(Player.FirearmController.InitiateShot));

    [PatchPostfix]
    private static void Postfix(Player.FirearmController __instance) => PerkPatches.Tell("Shot", __instance._player, "shot");
}

internal sealed class RocketPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Player.FirearmController), nameof(Player.FirearmController.LaunchRocketShot));

    [PatchPostfix]
    private static void Postfix(Player.FirearmController __instance) => PerkPatches.Tell("Rocket", __instance._player, "rocket_launched");
}

internal sealed class GrenadePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Player.BaseGrenadeHandsController), nameof(Player.BaseGrenadeHandsController.CreateAndRegisterGrenade));

    [PatchPostfix]
    private static void Postfix(Player.BaseGrenadeHandsController __instance) => PerkPatches.Tell("Grenade", __instance._player, "grenade_thrown");
}

internal sealed class HurtPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ActiveHealthController), nameof(ActiveHealthController.ApplyDamage));

    [PatchPostfix]
    private static void Postfix(ActiveHealthController __instance) => PerkPatches.Tell("Damage", __instance.Player, "damage_taken");
}

internal sealed class LootPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(BaseStatisticsManager), nameof(BaseStatisticsManager.OnGrabLoot));

    [PatchPostfix]
    private static void Postfix(BaseStatisticsManager __instance, Item item) =>
        PerkPatches.Tell("Loot", PerkTicker.Raid is { } raid && raid.Me.StatisticsManager?.Pointer == __instance.Pointer ? raid.Me : null, "item_picked_up", item);
}

internal sealed class MagazinePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Player.PlayerInventoryController), nameof(Player.PlayerInventoryController.LoadMagazine), [typeof(Ammo), typeof(Magazine), typeof(int), typeof(bool)]);

    [PatchPostfix]
    private static void Postfix(Player.PlayerInventoryController __instance) => PerkPatches.Tell("Magazine", __instance.Player, "magazine_load_started");
}

internal sealed class CheckPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Player.FirearmController), nameof(Player.FirearmController.CheckAmmo));

    [PatchPostfix]
    private static void Postfix(Player.FirearmController __instance, bool __result)
    {
        if (__result) PerkPatches.Tell("Magazine", __instance._player, "magazine_checked");
    }
}

// three fingers: now and then the old magazine ends up on the ground
internal sealed class ReloadPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Player.FirearmController), nameof(Player.FirearmController.ReloadMag));

    [PatchPrefix]
    private static bool Prefix(Player.FirearmController __instance, Magazine magazine, Callback callback)
    {
        try
        {
            if (PerkTicker.Raid is not { } raid || __instance._player.Pointer != raid.Me.Pointer || __instance.Weapon?.GetCurrentMagazine() == null || !raid.Drops()) return true;
            __instance.QuickReloadMag(magazine, callback);
#if TESTING
            Plugin.Logger.LogInfo("[test] the magazine slipped");
#endif
            return false;
        }
        catch (Exception e)
        {
            Plugin.Logger.LogError($"Reload check failed: {e}");
            return true;
        }
    }
}

internal sealed class CarryPatch : ModulePatch
{
    private const float Middle = 5f, High = 30f;

    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(PhysicalBase), nameof(PhysicalBase.UpdateWeightLimits));

    [PatchPostfix]
    private static void Postfix(PhysicalBase __instance)
    {
        try
        {
            if (PerkTicker.Raid is not { } raid || !raid.Has(Perk.Heavyweight) || __instance.Pointer != raid.Me.Physical.Pointer) return;
            var more = new Vector2(Middle, High);
            __instance.BaseOverweightLimits += more;
            __instance.WalkOverweightLimits += more;
            __instance.SprintOverweightLimits += more;
            __instance.WalkSpeedOverweightLimits += more;
        }
        catch (Exception e) { Plugin.Logger.LogError($"Carry weight failed: {e}"); }
    }
}

// one of the scavs' own ways out works for this PMC
internal sealed class FriendPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ExfiltrationController), nameof(ExfiltrationController.EligiblePoints), [typeof(string)]);

    [PatchPostfix]
    private static void Postfix(ExfiltrationController __instance, ref Il2CppReferenceArray<ExfiltrationPoint> __result)
    {
        try { __result = Add(__instance, __result) ?? __result; }
        catch (Exception e) { Plugin.Logger.LogError($"Friend's Extract failed: {e}"); }
    }

    private static Il2CppReferenceArray<ExfiltrationPoint> Add(ExfiltrationController exits, Il2CppReferenceArray<ExfiltrationPoint> mine)
    {
        var me = Singleton<GameWorld>.Instance?.MainPlayer;
        if (!me || me.Side == EPlayerSide.Savage || mine == null || exits.ScavExfiltrationPoints == null || !Perk.Has(me.Profile, Perk.FriendsExtract)) return null;

        // not one inside a UN post, that'd be a way around their check
        var posts = MapZones.Load(Singleton<GameWorld>.Instance.LocationId).Checkpoints;
        var open = new List<ScavExfiltrationPoint>();
        foreach (var point in exits.ScavExfiltrationPoints)
            if (point && point.TryCast<SharedExfiltrationPoint>() == null && !posts.Exists(p => p.Contains(point.transform.position, 5f, 5f))) open.Add(point);
#if TESTING
        Plugin.Logger.LogInfo($"[test] {open.Count} of {exits.ScavExfiltrationPoints.Length} scav exits to pick from, {posts.Count} UN posts on {Singleton<GameWorld>.Instance.LocationId}");
#endif
        if (open.Count == 0) return null;
        // like the game does for scavs: not one right next to where you start
        open.Sort((a, b) => Away(b).CompareTo(Away(a)));
        var pick = open[UnityEngine.Random.Range(0, (open.Count + 1) / 2)];
        exits.AssignScavIdToPoint(pick, me.Profile.Id);

        var all = new List<ExfiltrationPoint>(mine) { pick };
        // the raid only listens to the points on this list, scav ones are kept apart from it
        var known = new List<ExfiltrationPoint>(exits.ExfiltrationPoints);
        if (!known.Exists(p => p.Pointer == pick.Pointer))
        {
            known.Add(pick);
            exits.ExfiltrationPoints = new Il2CppReferenceArray<ExfiltrationPoint>(known.ToArray());
        }
        Plugin.Logger.LogInfo($"Friend's Extract: {pick.Settings.Name}, {Mathf.Sqrt(Away(pick)):0} m away.");
        return new Il2CppReferenceArray<ExfiltrationPoint>(all.ToArray());

        float Away(ScavExfiltrationPoint point) => (point.transform.position - me.Position).sqrMagnitude;
    }
}

internal sealed class NoScavPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(MatchMakerSideSelectionScreen), nameof(MatchMakerSideSelectionScreen.SetScavAvailable));

    // the screen clears this once while it opens, so it's set every time it looks
    [PatchPrefix]
    private static void Prefix(MatchMakerSideSelectionScreen __instance, out bool __state)
    {
        __state = false;
        try
        {
            __state = Perk.Has(__instance._profile, Perk.NoScavRuns);
            if (__state) __instance._scavDisabled = true;
        }
        catch (Exception e) { Plugin.Logger.LogError($"No Scav Runs failed: {e}"); }
    }

    [PatchPostfix]
    private static void Postfix(MatchMakerSideSelectionScreen __instance, bool __state)
    {
        if (__state && __instance._savageBlockMessage) __instance._savageBlockMessage.text = (Perk.NoScavRuns + " name").Localized();
    }
}

// the season's "no insurance" rule shuts all insurance off, Peacekeeper is the way round it
internal sealed class InsurerPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.PropertyGetter(typeof(InsuranceCompany), nameof(InsuranceCompany.HasInsurers));

    [PatchPostfix]
    private static void Postfix(InsuranceCompany __instance, ref bool __result)
    {
        try { __result = __result || Perk.Has(__instance._profile, Perk.PeacekeeperInsurance); }
        catch (Exception e) { Plugin.Logger.LogError($"Insurance check failed: {e}"); }
    }
}

// the insurance panel only counts roubles, Peacekeeper takes euros
internal sealed class EuroPatch : ModulePatch
{
    internal const string Peacekeeper = "5935c25fb3acc3127c3d8cd9";
    internal static bool Euros;

    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(InsurerParametersPanel), nameof(InsurerParametersPanel.UpdateLabels));

    [PatchPrefix]
    private static void Prefix(InsurerParametersPanel __instance) => Euros = __instance._insurance?.SelectedInsurerId == Peacekeeper;

    [PatchPostfix]
    private static void Postfix(InsurerParametersPanel __instance)
    {
        try
        {
            Sign(__instance._cashInStash);
            Sign(__instance._sumToPay);
        }
        catch (Exception e) { Plugin.Logger.LogError($"Euro sign failed: {e}"); }
    }

    // the rouble sign is a picture beside the number, there is none for euros
    internal static void Sign(TMP_Text amount)
    {
        string euro = " " + CurrencyUtil.GetCurrencyChar(ECurrencyType.EUR);
        if (Euros && !amount.text.EndsWith(euro, StringComparison.Ordinal)) amount.text += euro;
        // some rows keep the picture one step further out
        var row = amount.transform.parent;
        if (!Rouble(row)) Rouble(row.parent);
    }

    private static bool Rouble(Transform row)
    {
        bool found = false;
        foreach (var picture in row.GetComponentsInChildren<Image>(true))
        {
            if (!picture.sprite || !picture.sprite.name.StartsWith("icon_info_money_roubles", StringComparison.Ordinal)) continue;
            picture.enabled = !Euros;
            found = true;
        }
        return found;
    }

    [PatchFinalizer]
    private static void Finalizer() => Euros = false;
}

internal sealed class EuroRowPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ItemToInsurePanel), nameof(ItemToInsurePanel.UpdatePrice), [typeof(int), typeof(int)]);

    [PatchPostfix]
    private static void Postfix(ItemToInsurePanel __instance, int price)
    {
        if (price < 0) return;
        try
        {
            EuroPatch.Euros = __instance._insurance?.SelectedInsurerId == EuroPatch.Peacekeeper;
            EuroPatch.Sign(__instance._itemPriceLabel);
        }
        catch (Exception e) { Plugin.Logger.LogError($"Euro sign failed: {e}"); }
        finally { EuroPatch.Euros = false; }
    }
}

internal sealed class WalletPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(InventoryExtension), nameof(InventoryExtension.GetMoneySums));

    [PatchPostfix]
    private static void Postfix(Il2CppSystem.Collections.Generic.Dictionary<ECurrencyType, int> __result)
    {
        if (!EuroPatch.Euros) return;
        try { __result[ECurrencyType.RUB] = __result.ContainsKey(ECurrencyType.EUR) ? __result[ECurrencyType.EUR] : 0; }
        catch (Exception e) { Plugin.Logger.LogError($"Counting euros failed: {e}"); }
    }
}

// a skill's tooltip names every modifier that changes skill gain, whatever skill it is for
internal sealed class SkillTooltipPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(SkillTooltip), nameof(SkillTooltip.Show), [typeof(Skill)]);

    [PatchPostfix]
    private static void Postfix(SkillTooltip __instance, Skill skill)
    {
        try
        {
            var perks = skill?.SkillManager?.Perks;
            if (perks == null) return;
            string text = __instance._description.text;
            foreach (var active in perks._runtimeState.ActiveEffects)
            {
                var effect = active.TryCast<SkillExperienceMultiplierPerkEffect>();
                var skills = effect?.Template?.SkillIds;
                // none named means all of them
                if (skills == null || skills.Count == 0 || Il2CppSystem.Linq.Enumerable.Contains(skills.Cast<Il2CppSystem.Collections.Generic.IEnumerable<ESkillId>>(), skill.Id)) continue;
                string name = "\u2022 " + effect.Parent.NameLocalizationKey.Localized();
                int at = text.IndexOf(name, StringComparison.Ordinal);
                if (at < 0) continue;
                int from = text.LastIndexOf('\n', at) + 1, to = text.IndexOf('\n', at) + 1;
                if (to > 0) text = text.Remove(from, to - from);
            }
            __instance._description.text = text;
        }
        catch (Exception e) { Plugin.Logger.LogError($"Skill tooltip failed: {e}"); }
    }
}
