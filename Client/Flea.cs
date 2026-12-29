using System;
using System.Reflection;
using EFT;
using EFT.UI.Ragfair;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace UntarControl.Client;

// live's season has no flea market until everyone together has brought Peacekeeper his fuel, so there's none here yet
internal sealed class FleaPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(RagFair), nameof(RagFair.UpdateRagfairStatus));

    // only for the length of the check: the other character gets the same settings.
    // the level comes first there, so too low a level would hide that it's closed
    [PatchPrefix]
    private static void Prefix(RagFair __instance, out int __state)
    {
        __state = -1;
        try
        {
            if (__instance._session?.TryCast<IClientSession>()?.GameModeDescriptor?.IsSeasonal != true || RagFair.Settings?.enabled != true) return;
            __state = RagFair.Settings.minUserLevel;
            RagFair.Settings.minUserLevel = 0;
            RagFair.Settings.enabled = false;
        }
        catch (Exception e) { Plugin.Logger.LogError($"Closing the flea market failed: {e}"); }
    }

    [PatchFinalizer]
    private static void Finalizer(int __state)
    {
        if (__state < 0) return;
        RagFair.Settings.minUserLevel = __state;
        RagFair.Settings.enabled = true;
    }
}
