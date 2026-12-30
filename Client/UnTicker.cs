using System;
using Comfort.Common;
using EFT;
using UnityEngine;

namespace UntarControl.Client;

public sealed class UnTicker(IntPtr pointer) : MonoBehaviour(pointer)
{
    // the rules run where the bots are, Here belongs to the player at this pc. in a normal raid that's the same one
    internal static UnRaid Raid { get; private set; }
    internal static LocalEnd Here { get; private set; }

    internal static void Attach(GameWorld world)
    {
        Stop();
        var me = world.MainPlayer;
        // only a season character's maps come with UN squads, so those squads are the switch for all of this
        if (me && me.Side == EPlayerSide.Savage || UnRaid.CountSquads(out var calls) is not { } squads) return;
        if (me) Here = new LocalEnd(me, world);
        if (Singleton<IBotGame>.Instantiated)
        {
            Raid = new UnRaid(world, squads, calls);
            if (me)
            {
                var rules = Raid.Add(me, Here);
                (Here.MustWait, Here.Looted) = (rules.MustWait, rules.OnLoot);
            }
        }
        else Plugin.Logger.LogInfo("The bots run on another PC, so the UN rules do too.");
        world.gameObject.AddComponent<UnTicker>();
    }

    private static void Stop()
    {
        var raid = Raid;
        (Raid, Here) = (null, null);
        if (raid != null) Plugin.Try("leaving the raid", raid.Dispose);
    }

    // the world outlives the raid by a few seconds, its bots dont
    private static bool IsOver => Singleton<AbstractGame>.Instantiated && Singleton<AbstractGame>.Instance.Status is GameStatus.Stopping or GameStatus.Stopped;

    private void Update()
    {
        try
        {
            if (IsOver) return;
            Here?.Tick(Time.time);
            Raid?.Tick(Time.time);
        }
        catch (Exception e)
        {
            // stop rather than repeat it every frame
            Plugin.Logger.LogError($"UN rules stopped for this raid: {e}");
            var (raid, here) = (Raid, Here);
            Stop();
            if (raid != null) Plugin.Try("undoing UN hostility", raid.Forgive);
            else if (here != null) Plugin.Try("opening the UN exits", () => here.ShutExits(false));
        }
    }

    private void OnDestroy() => Stop();
}
