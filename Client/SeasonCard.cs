using System;
using System.Reflection;
using EFT;
using EFT.UI;
using HarmonyLib;
using SPTushonka.Reflection.Il2Cpp;
using SPTushonka.Reflection.Patching;
using SPTushonka.Reflection.Utils;
using UnityEngine;
using UnityEngine.UI;

namespace UntarControl.Client;

// the corner tag is the one mode name that isn't in the language files. its setter is inlined, this is what it calls
internal sealed class ModeTagPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(PreloaderUI), nameof(PreloaderUI.RefreshCornerLabel));

    [PatchPrefix]
    private static void Prefix(PreloaderUI __instance)
    {
        if (__instance._sessionModeText == "PvP S") __instance._sessionModeText = "PvE S";
    }
}

// season 1's logo is a video here, season 2 only has a picture. the backport ships it for the character card
internal sealed class SeasonLogoPatch : ModulePatch
{
    private const string Logo = "S2_UNTARcontrol_Logo_1970x490";

    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(SeasonalCommonPerksState), nameof(SeasonalCommonPerksState.Init));

    [PatchPostfix]
    private static void Postfix(SeasonalCommonPerksState __instance)
    {
#if TESTING
        foreach (var part in __instance.GetComponentsInChildren<Component>(true))
            if (part.transform.IsChildOf(__instance._videoPlayer.transform.parent) && !part.transform.IsChildOf(__instance._perksContainer))
                Plugin.Logger.LogInfo($"[test] logo page: {part.transform.parent.name}/{part.name} {part.GetIl2CppType().Name} {(part.TryCast<RectTransform>() is { } r ? r.rect.ToString() : "")}");
#endif
        var video = __instance._videoPlayer.GetComponentInChildren<RawImage>(true);
        if (!video || video.transform.Find(Logo) || Find() is not { } logo || !logo) return;
        var picture = new GameObject(Logo).AddComponent<Image>();
        picture.sprite = logo;
        picture.preserveAspect = true;
        picture.raycastTarget = false;
        var rect = picture.rectTransform;
        rect.SetParent(video.transform, false);
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.sizeDelta = Vector2.zero;
        video.enabled = false;
    }

    internal static Sprite Find()
    {
        foreach (var bundle in AssetBundle.GetAllLoadedAssetBundles_Native())
            if (bundle && bundle.Contains(Logo)) return Il2CppAssets.LoadAsset<Sprite>(bundle, Logo);
        return null;
    }
}

// the list of modifiers on the skills page and on other profiles has season 1's logo in its corner
internal sealed class ModifiersLogoPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(SeasonalPerksList), nameof(SeasonalPerksList.Show));

    [PatchPostfix]
    private static void Postfix(SeasonalPerksList __instance)
    {
        try
        {
            var corner = __instance.transform.Find("SeasonLogo");
            var logo = SeasonLogoPatch.Find();
            if (!corner || !logo) return;
            var picture = corner.GetComponent<Image>();
            picture.sprite = logo;
            picture.preserveAspect = true;
        }
        catch (Exception e) { Plugin.Logger.LogError($"Season logo failed: {e}"); }
    }
}

// spt keeps the first session it sees. after a switch of characters that is still the previous one, so the battle pass
// and spt's own skill fix would work on the wrong character
internal sealed class SessionPatch : ModulePatch
{
    private static readonly FieldInfo Kept = AccessTools.Field(typeof(PatchConstants), "_backEndSession");

    protected override MethodBase GetTargetMethod() => AccessTools.FirstMethod(typeof(MenuScreen), m => m.Name == nameof(MenuScreen.Show) && m.GetParameters().Length == 5);

    [PatchPrefix, HarmonyPriority(Priority.First)]
    private static void Prefix()
    {
        var now = ClientAppUtils.GetClientApp()?.GetClientBackEndSession();
        if (now != null) Kept.SetValue(null, now);
    }
}

// SPT's raid settings screen sets every raid to online and counts on the game to turn a PvE one back.
// it doesn't for a season, so going through all the screens ended in a search for a server
internal sealed class SeasonReadyPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(MatchmakerOperation), nameof(MatchmakerOperation.Ready));

    [PatchPrefix]
    private static void Prefix(MatchmakerOperation __instance)
    {
        try
        {
            if (__instance._session?.TryCast<IClientSession>()?.GameModeDescriptor?.IsSeasonal != true) return;
            __instance._raidSettings.RaidMode = ERaidMode.Local;
            // these get copied over the ones above on the way
            __instance._offlineRaidSettings.RaidMode = ERaidMode.Local;
        }
        catch (Exception e) { Plugin.Logger.LogError($"Season raid settings failed: {e}"); }
    }
}
