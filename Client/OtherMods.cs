using System;
using System.Collections.Generic;
using System.Reflection;
using EFT;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace UntarControl.Client;

// SAIN takes over how bots fight, ORBIT where they go. our soldiers fight with SAIN, but their posts, patrols and hunts
// stay ours. both mods are optional, so everything here goes by name
internal static class OtherMods
{
    private static Func<BotOwner, string, bool> _keepFromOrbit;
    private static Func<IPlayer, bool> _fights;
    private static MethodInfo _findSainBot, _forget, _meet, _spot;
    private static PropertyInfo _enemies;

    // soldiers with somewhere to be: a reaction team on its way, a guard far from his post
    internal static readonly HashSet<IntPtr> Expected = [];

    // they leave anyone further off than this alone
    internal const float NotYet = 60f;

    internal static bool HasSain => _findSainBot != null;
    internal static bool HasOrbit => _keepFromOrbit != null;

    // once every plugin is in
    internal static void Find()
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            switch (assembly.GetName().Name)
            {
                case "ORBIT":
                    Plugin.Try("ORBIT", () => _keepFromOrbit = assembly.GetType("Orbit.Api.OrbitBotControl", true)
                        .GetMethod("ExcludeBot", [typeof(BotOwner), typeof(string)]).CreateDelegate<Func<BotOwner, string, bool>>());
                    break;
                case "SAIN":
                    Plugin.Try("SAIN", () => FindSain(assembly));
                    break;
                case "Fika.Core":
                    // its player and his gun have their own version of these two, and the game's never runs
                    Plugin.Try("the risk of UN containers with Fika", () => new UnLootPatch(assembly.GetType("Fika.Core.Main.Players.FikaPlayer", true)).Enable());
                    Plugin.Try("Three-Fingered with Fika", () => new ReloadPatch(assembly.GetType("Fika.Core.Main.ClientClasses.HandsControllers.FikaClientFirearmController", true)).Enable());
                    break;
            }
        if (HasSain || HasOrbit) Plugin.Logger.LogInfo($"Working with{(HasSain ? " SAIN" : "")}{(HasOrbit ? " ORBIT" : "")}.");
    }

    private static void FindSain(Assembly sain)
    {
        var bot = sain.GetType("SAIN.Components.BotComponent", true);
        _enemies = bot.GetProperty("EnemyController") ?? throw new MissingMemberException("BotComponent.EnemyController");
        _forget = _enemies.PropertyType.GetMethod("RemoveEnemy", [typeof(string)]) ?? throw new MissingMethodException("SAINEnemyController.RemoveEnemy");
        _meet = _enemies.PropertyType.GetMethod("CheckAddEnemy", [typeof(IPlayer)]) ?? throw new MissingMethodException("SAINEnemyController.CheckAddEnemy");
        _spot = _meet.ReturnType.GetMethod("UpdateLastSeenPosition", [typeof(Vector3), typeof(float)]) ?? throw new MissingMethodException("Enemy.UpdateLastSeenPosition");
        var enabled = sain.GetType("SAIN.SAINEnableClass", true);
        _fights = (enabled.GetMethod("IsBotInCombat", [typeof(IPlayer)]) ?? throw new MissingMethodException("SAINEnableClass.IsBotInCombat")).CreateDelegate<Func<IPlayer, bool>>();
        Plugin.Try("SAIN soldiers on their way", () => new KnownEnemyPatch().Enable());
        _findSainBot = enabled.GetMethod("GetSAIN", [typeof(IPlayer), bot.MakeByRefType()]) ?? throw new MissingMethodException("SAINEnableClass.GetSAIN");
    }

    // ORBIT walks bots around the map for quests and loot, and puts the far ones to sleep.
    // false: too early, ask again
    internal static bool KeepFromOrbit(BotOwner soldier)
    {
        if (_keepFromOrbit == null) return true;
        try { return _keepFromOrbit(soldier, BuildInfo.DisplayName); }
        catch (Exception e)
        {
            Plugin.Logger.LogError($"ORBIT can't be told to leave the UN soldiers alone: {e}");
            _keepFromOrbit = null;
            return true;
        }
    }

    // SAIN bots go after anyone their squad sees or they hear. a team strung out behind its leader stopped to fight a man
    // a hundred metres off, and left the leader to it
    private sealed class KnownEnemyPatch : ModulePatch
    {
        private const float Fresh = 10f;
        private static FieldInfo _enemy;
        private static PropertyInfo _owner, _distance, _visible, _sinceSeen, _status, _shotAtMe;

        protected override MethodBase GetTargetMethod()
        {
            var checker = _enemies.DeclaringType.Assembly.GetType("SAIN.Components.BotComponentSpace.Classes.EnemyClasses.EnemyKnownChecker", true);
            _enemy = AccessTools.Field(checker, "Enemy") ?? throw new MissingFieldException("EnemyKnownChecker.Enemy");
            _owner = Of(_enemy.FieldType, "BotOwner");
            _distance = Of(_enemy.FieldType, "RealDistance");
            _visible = Of(_enemy.FieldType, "IsVisible");
            _sinceSeen = Of(_enemy.FieldType, "TimeSinceSeen");
            _status = Of(_enemy.FieldType, "Status");
            _shotAtMe = Of(_status.PropertyType, "ShotAtMeRecently");
            return AccessTools.Method(checker, "ShallKnowEnemy");
        }

        private static PropertyInfo Of(Type type, string name) => AccessTools.Property(type, name) ?? throw new MissingMemberException($"{type.Name}.{name}");

        [PatchPostfix]
        private static void Postfix(object __instance, ref bool __result)
        {
            if (!__result || Expected.Count == 0) return;
            object enemy = _enemy.GetValue(__instance);
            if (_owner.GetValue(enemy) is not BotOwner soldier || !Expected.Contains(soldier.Pointer)) return;
            if ((float)_distance.GetValue(enemy) < NotYet || (bool)_visible.GetValue(enemy) || (bool)_shotAtMe.GetValue(_status.GetValue(enemy))) return;
            // -1: never seen
            __result = (float)_sinceSeen.GetValue(enemy) is >= 0f and < Fresh;
        }
    }

    // SAIN picks targets from a list of its own, the game's memory alone doesn't let go of anyone
    internal static void Forget(BotOwner soldier, IPlayer enemy)
    {
        if (enemy != null && SainOf(soldier) is { } sain) _forget.Invoke(_enemies.GetValue(sain), [enemy.ProfileId]);
    }

    // and it waits for its own look at an enemy, unless he is told where to look
    internal static void PointOut(BotOwner soldier, IPlayer enemy)
    {
        if (SainOf(soldier) is { } sain && _meet.Invoke(_enemies.GetValue(sain), [enemy]) is { } known) _spot.Invoke(known, [enemy.Position, Time.time]);
    }

    // SAIN's own layers have him right now
    internal static bool IsFighting(BotOwner soldier) => _fights != null && _fights(soldier.Cast<IPlayer>());

    private static object SainOf(BotOwner soldier)
    {
        if (_findSainBot == null) return null;
        var asked = new object[] { soldier.Cast<IPlayer>(), null };
        return _findSainBot.Invoke(null, asked) is true ? asked[1] : null;
    }
}
