using System;
using System.Collections.Generic;
using System.Reflection;
using EFT;
using EFT.Communications;
using EFT.GameTriggers;
using EFT.Interactive;
using EFT.InventoryLogic;
using EFT.UI;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace UntarControl.Client;

// padlocks are shot off: a hit on one sends a trigger that opens the door or box behind it.
// Lockpicker sends the same one after some work with a multitool
internal static class Padlocks
{
    private const string Multitool = "544fb5454bdc2df8738b456a";
    private const float Time = 2f;

    private static readonly Dictionary<string, TriggerBallistic> Locks = [];
    private static IntPtr _world;

    internal static Dictionary<string, TriggerBallistic> Find(GameWorld world)
    {
        if (_world == world.Pointer) return Locks;
        _world = world.Pointer;
        Locks.Clear();
        var senders = new Dictionary<string, TriggerBallistic>();
        foreach (var trigger in Resources.FindObjectsOfTypeAll<TriggerBallistic>())
        {
            if (!trigger || !trigger.gameObject.scene.IsValid()) continue;
            if (!string.IsNullOrEmpty(trigger._triggerId)) senders[trigger._triggerId] = trigger;
            if (trigger.TryCast<TriggerDoorBallistic>()?._door is { } door && door) Locks[door.Id] = trigger;
        }
        foreach (var handler in Resources.FindObjectsOfTypeAll<HandlerInteractable>())
            if (handler && !string.IsNullOrEmpty(handler._interactableId) && handler._triggerId != null && senders.TryGetValue(handler._triggerId, out var sender))
                Locks[handler._interactableId] = sender;
        Plugin.Logger.LogInfo($"{Locks.Count} padlocked doors and boxes.");
        return Locks;
    }

    internal static void Offer(GamePlayerOwner owner, WorldInteractiveObject thing, AvailableInteractionState offered)
    {
        if (PerkTicker.Raid is not { } raid || !raid.Has(Perk.Lockpicker) || thing == null || offered?.Actions == null || thing.DoorState != EDoorState.Locked) return;
        if (!Find(Comfort.Common.Singleton<GameWorld>.Instance).TryGetValue(thing.Id, out var padlock) || !padlock || padlock._isDone) return;
        if (!HasTool(raid.Me)) return;

        offered.Actions.Add(new InteractionAction { Name = "Perks/OpenPadlock/Button", Action = new Action(() => Plugin.Try("Lockpicker", () => Start(owner, padlock))) });
        offered.Error = null;
        offered.InitSelected();
    }

    private static bool HasTool(Player me)
    {
        var carried = new Il2CppSystem.Collections.Generic.List<Item>();
        me.Inventory.GetPlayerItemsNonAlloc(carried);
        foreach (var item in carried)
            if (item.StringTemplateId == Multitool) return true;
        return false;
    }

    internal static void Start(GamePlayerOwner owner, TriggerBallistic padlock)
    {
        var me = owner.Player;
        if (me.CurrentStateName != EPlayerState.Idle)
        {
            NotificationManager.DisplayWarningNotification("Perks/OpenPadlock/Move".Localized());
            return;
        }
        owner.ShowObjectivesPanel("Perks/OpenPadlock/Timer", Time);
        me.CurrentManagedState.Plant(true, true, Time, new Action<bool>(done => Plugin.Try("Lockpicker", () =>
        {
            owner.CloseObjectivesPanel();
            if (done && padlock && !padlock._isDone) padlock.EmitTrigger();
            owner.ClearInteractionState();
        })));
    }
}

internal sealed class PadlockPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(InteractionContextHelper), nameof(InteractionContextHelper.GetAvailableActions), [typeof(GamePlayerOwner), typeof(IInteractive)]);

    [PatchPostfix]
    private static void Postfix(GamePlayerOwner owner, IInteractive interactive, AvailableInteractionState __result)
    {
        try { Padlocks.Offer(owner, interactive?.TryCast<WorldInteractiveObject>(), __result); }
        catch (Exception e) { Plugin.Logger.LogError($"Padlock check failed: {e}"); }
    }
}
