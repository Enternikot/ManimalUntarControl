using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using EFT.UI;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace UntarControl.Client;

// the backport has season 2's texts for the welcome pages, the pictures in this client are still season 1's
internal sealed class WelcomePatch : ModulePatch
{
    private const int Width = 1052, Height = 616;

    private static readonly string[] Pages =
    [
        "Season/Description/Page/1", "Season/Description/Page/2", "Season/Description/Page/3",
        "Season/Description/Page/4", "Season/Description/Page/5", "Seasons/Ranks/Tutorial/Page/1"
    ];
    // live's own, its pages are light
    private static readonly Color Ink = new Color32(0x13, 0x14, 0x14, 0xff);
    private static readonly Dictionary<int, Sprite> Pictures = [];
    private static readonly Dictionary<int, Color> Before = [];

    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(CarouselView), nameof(CarouselView.Show));

    [PatchPrefix]
    private static void Prefix(CarouselView __instance, Il2CppSystem.Collections.Generic.IReadOnlyList<CarouselView.PageData> pages)
    {
        try
        {
            var list = pages?.TryCast<Il2CppSystem.Collections.Generic.List<CarouselView.PageData>>();
            int view = __instance.GetInstanceID();
            // the league tutorial opens in the same view. live still has the season 1 pictures there
            if (list == null || list.Count == 0 || list[0]._text != Pages[0])
            {
                if (Before.Remove(view, out var before)) __instance._body.color = __instance._incomingBody.color = before;
                return;
            }
            foreach (var page in list)
            {
                int number = Array.IndexOf(Pages, page._text) + 1;
                if (number > 0) page._background = Load(number);
            }
            Before.TryAdd(view, __instance._body.color);
            __instance._body.color = __instance._incomingBody.color = Ink;
        }
        catch (Exception e) { Plugin.Logger.LogError($"Welcome pages failed: {e}"); }
    }

    private static Sprite Load(int number)
    {
        if (Pictures.TryGetValue(number, out var known) && known) return known;
        string name = "welcome" + number;
        string file = Path.Combine(Path.GetDirectoryName(typeof(WelcomePatch).Assembly.Location), "paint", name + ".dxt5");
        var texture = new Texture2D(Width, Height, TextureFormat.DXT5, false, false) { name = name, hideFlags = HideFlags.DontUnloadUnusedAsset, wrapMode = TextureWrapMode.Clamp };
        texture.LoadRawTextureDataImplArray(File.ReadAllBytes(file));
        texture.Apply(false, true);
        var picture = Sprite.Create(texture, new Rect(0f, 0f, Width, Height), new Vector2(0.5f, 0.5f));
        picture.name = name;
        picture.hideFlags = HideFlags.DontUnloadUnusedAsset;
        return Pictures[number] = picture;
    }
}
