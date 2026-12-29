using System;
using EFT;
using UnityEngine;

namespace UntarControl.Client;

public sealed class UnTicker(IntPtr pointer) : MonoBehaviour(pointer)
{
    internal static UnRaid Raid { get; private set; }

    internal static void Attach(GameWorld world)
    {
        Stop();
        Raid = UnRaid.Create(world);
        if (Raid != null) world.gameObject.AddComponent<UnTicker>();
    }

    private static void Stop()
    {
        var raid = Raid;
        Raid = null;
        if (raid != null) Plugin.Try("leaving the raid", raid.Dispose);
    }

    private void Update()
    {
        if (Raid == null) return;
        try { Raid.Tick(); }
        catch (Exception e)
        {
            // stop rather than repeat it every frame
            Plugin.Logger.LogError($"UN rules stopped for this raid: {e}");
            var raid = Raid;
            Stop();
            Plugin.Try("undoing UN hostility", raid.Forgive);
        }
    }

    private void OnDestroy() => Stop();
}
