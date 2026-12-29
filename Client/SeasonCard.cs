using System;
using System.Reflection;
using EFT;
using EFT.UI;
using HarmonyLib;
using SPTushonka.Common.Http;
using SPTushonka.Reflection.Il2Cpp;
using SPTushonka.Reflection.Patching;
using SPTushonka.Reflection.Utils;
using TMPro;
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

// live's wipe screens aren't in this client, only their texts are
internal sealed class WipeNoticePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(CharacterSelectionScreen), nameof(CharacterSelectionScreen.Show), [typeof(CharacterSelectionScreen.CharacterSelectionScreenController)]);

    [PatchPostfix]
    private static void Postfix(CharacterSelectionScreen.CharacterSelectionScreenController controller)
    {
        try
        {
            if (controller?.Data == null || !controller.Data.TryGetValue(EGameMode.PvpSeason, out var card) || card?.Status != ECharacterSelectionProfileStatus.Empty) return;
            if (RequestHandler.GetJson("/untarcontrol/wiped") != "true") return;
            Tell("Wiped");
        }
        catch (Exception e) { Plugin.Logger.LogError($"Wipe notice failed: {e}"); }
    }

    internal static void Tell(string end) =>
        PreloaderUI.Instance.ShowMessageScreen($"ProfileWipe/Splash/{end}/Title".Localized(), $"ProfileWipe/Splash/{end}/Description".Localized(), new MessageButton("OK".Localized(), (Action)(() => { })));
}

// live's menu counts down to the wipe
internal sealed class DeadlinePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.FirstMethod(typeof(MenuScreen), m => m.Name == nameof(MenuScreen.Show) && m.GetParameters().Length == 5);

    [PatchPostfix]
    private static void Postfix(MenuScreen __instance, Profile profile)
    {
        try
        {
            var clock = __instance.GetComponentInChildren<WipeClock>(true);
            string left = Perk.Has(profile, Perk.Deadline) ? RequestHandler.GetJson("/untarcontrol/deadline") : "0";
            if (left == "escaped") WipeNoticePatch.Tell("Escaped");
            if (!long.TryParse(left, out long seconds) || seconds <= 0)
            {
                if (clock) clock.gameObject.SetActive(false);
                return;
            }
            if (!clock) clock = WipeClock.Add(__instance);
            clock.End = DateTime.UtcNow.AddSeconds(seconds);
            clock.gameObject.SetActive(true);
        }
        catch (Exception e) { Plugin.Logger.LogError($"Wipe countdown failed: {e}"); }
    }
}

public sealed class WipeClock(IntPtr pointer) : MonoBehaviour(pointer)
{
    private TMP_Text _text;
    private float _next;

    internal DateTime End;

    internal static WipeClock Add(MenuScreen menu)
    {
        var mode = menu._changeGameModeButton;
        var text = new GameObject("UntarWipeClock").AddComponent<TextMeshProUGUI>();
        text.font = mode.GetComponentInChildren<TMP_Text>(true).font;
        text.fontSize = 18f;
        text.alignment = TextAlignmentOptions.Bottom;
        text.enableWordWrapping = false;
        text.raycastTarget = false;
        text.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
        var rect = text.rectTransform;
        rect.SetParent(mode.transform, false);
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 1f);
        rect.pivot = new Vector2(0.5f, 0f);
        rect.anchoredPosition = new Vector2(0f, 8f);
        rect.sizeDelta = new Vector2(400f, 26f);
        var clock = text.gameObject.AddComponent<WipeClock>();
        clock._text = text;
        return clock;
    }

    private void OnEnable() => _next = 0f;

    private void Update()
    {
        if (Time.unscaledTime < _next) return;
        _next = Time.unscaledTime + 5f;
        var left = End - DateTime.UtcNow;
        if (left < TimeSpan.Zero) left = TimeSpan.Zero;
        _text.text = $"{"ProfileWipe/Panel/Caption".Localized()} {string.Format("UI/TimeLeft/DHM{0}{1}{2}".Localized(), left.Days, left.Hours, left.Minutes)}";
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
#if TESTING
            MenuTest.PickMap(__instance);
#endif
            __instance._raidSettings.RaidMode = ERaidMode.Local;
            // these get copied over the ones above on the way
            __instance._offlineRaidSettings.RaidMode = ERaidMode.Local;
        }
        catch (Exception e) { Plugin.Logger.LogError($"Season raid settings failed: {e}"); }
    }
}
