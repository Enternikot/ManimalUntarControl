#if TESTING
using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.UI;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes;
using SPTushonka.Reflection.Patching;
using SPTushonka.Reflection.Utils;

namespace UntarControl.Client;

internal sealed class ProbePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.FirstMethod(typeof(MenuScreen), m => m.Name == "Show" && m.GetParameters().Length == 5);

    [PatchPostfix]
    private static void Postfix(Profile profile)
    {
        Plugin.Logger.LogInfo($"[probe] {profile?.Nickname} passes on the character: {profile?.BattlePass?._battlePasses?.Count}");
        var kept = PatchConstants.BackEndSession?.Profile;
        Plugin.Logger.LogInfo($"[probe] menu profile {profile?.Id} {(long)(profile?.Pointer ?? 0):x} spt's {kept?.Id} {(long)(kept?.Pointer ?? 0):x} level {profile?.Info?.Level}");
        foreach (var perk in profile.Perks._activePersonalPerks) { string t = ""; foreach (var e in perk.Effects) t += e.Cast<Il2CppSystem.Object>().GetIl2CppType().Name + " "; Plugin.Logger.LogInfo($"[probe] perk {perk.Id} {t}"); }
        var a = AppDomain.CurrentDomain.GetAssemblies().First(x => x.GetName().Name == "SPTushonka.SeasonBackport.Client");
        var read = a.GetType("SPTushonka.SeasonBackport.Json.ExtraFields").GetMethod("Read").MakeGenericMethod(typeof(object));
        string Get(Il2CppObjectBase o, string n) { try { string s = read.Invoke(null, [o, n])?.ToString(); return s == null ? "LOST" : s.Length > 24 ? s[..24] : s; } catch (Exception e) { return e.InnerException?.Message ?? e.Message; } }
        var g = Singleton<GlobalConfiguration>.Instance;
        Plugin.Logger.LogInfo($"[probe] globals {g.Pointer:x} BodyHit {Get(g, "BodyHitReactions")} Ammo {Get(g, "AmmoEffectsEnabled")} Effects {Get(g, "EffectsParams")}");
        var x = g.Health.Effects.Existence; Plugin.Logger.LogInfo($"[probe] base energy {x.EnergyDamage}/{x.EnergyLoopTime} hydration {x.HydrationDamage}/{x.HydrationLoopTime}");
        var list = g.BattlePassSettings.BattlePasses;
        for (int i = 0; i < 2; i++) Plugin.Logger.LogInfo($"[probe] pass {list[i].Id} {list[i].Pointer:x} status {Get(list[i], "status")}");
        var storage = a.GetType("SPTushonka.SeasonBackport.Screens.Passes.SeasonPasses").GetProperty("Storage", BindingFlags.Public | BindingFlags.Static).GetValue(null);
        if (storage == null) { Plugin.Logger.LogInfo("[probe] no storage"); return; }
        Plugin.Logger.LogInfo($"[probe] selected {storage.GetType().GetProperty("SelectedId").GetValue(storage)}");
        foreach (object p in (IEnumerable)storage.GetType().GetProperty("BattlePasses").GetValue(storage))
            Plugin.Logger.LogInfo($"[probe] stored {string.Join(" ", p.GetType().GetProperties().Select(q => q.Name + "=" + q.GetValue(p)))}");
    }
}

// where the shells really come down
internal sealed class ShellProbe : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ArtilleryShellingControllerServer), "ArtilleryProjectileExplosionEvent");

    [PatchPrefix]
    private static void Prefix(CommonAssets.Scripts.ArtilleryShelling.ArtilleryProjectileServer serverProjectile)
    {
        var at = serverProjectile.currentPosition;
        Plugin.Logger.LogInfo($"[test] shell at {at}, {UnityEngine.Vector3.Distance(at, Singleton<GameWorld>.Instance.MainPlayer.Position):0} m from me");
    }
}

// fika's player is a class made by a mod, not by the game. does a patch on one of those run when the game calls it
internal sealed class InjectedProbe : ModulePatch
{
    private static bool _ran;

    protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(MenuTest), "Update");

    [PatchPostfix]
    private static void Postfix(UnityEngine.MonoBehaviour __instance)
    {
        if (!_ran) Plugin.Logger.LogInfo($"[probe] patched {__instance.GetType().Name}, a mod's own class: runs");
        _ran = true;
    }
}
#endif
