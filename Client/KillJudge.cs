using System;
using System.Collections.Generic;
using EFT;

namespace UntarControl.Client;

// decides whether a kill was justified: a pmc that aggroed on the player is fair game, shot fired or not
internal sealed class KillJudge
{
    private sealed class Squad { internal BotsGroup Group; internal bool NoticedMe, IStartedIt; }

    // roles that need a reason. everyone else on the map is UNTAR's enemy already
    private static readonly HashSet<WildSpawnType> Neutral =
    [
        WildSpawnType.pmcUSEC, WildSpawnType.pmcBEAR, WildSpawnType.exUsec, WildSpawnType.pmcBot, WildSpawnType.bossKnight,
        WildSpawnType.followerBigPipe, WildSpawnType.followerBirdEye, WildSpawnType.bossPartisan, WildSpawnType.peacemaker,
        WildSpawnType.gifter, WildSpawnType.shooterBTR
    ];

    private readonly Dictionary<IntPtr, Squad> _squads = [];

    internal void Noticed(BotsGroup squad) => Get(squad).NoticedMe = true;

    internal void Hit(BotsGroup squad)
    {
        var s = Get(squad);
        if (!s.NoticedMe) s.IStartedIt = true;
    }

    internal bool IsJustified(WildSpawnType role, BotsGroup squad, bool hostileSquad)
    {
        if (IsUntarsEnemy(role)) return true;
        var s = Get(squad);
        if (hostileSquad && Plugin.HostileSquadsAreFairGame.Value) return true;
        return s.NoticedMe && !s.IStartedIt;
    }

    // a pmc squad that is out for the player without having been shot at first
    internal bool IsOutlaw(WildSpawnType role, BotsGroup squad, bool hostileSquad) =>
        role is WildSpawnType.pmcUSEC or WildSpawnType.pmcBEAR && hostileSquad && !Get(squad).IStartedIt;

    internal static bool IsUntarsEnemy(WildSpawnType role) => !Neutral.Contains(role);

    // keeps the group alive, or a later squad could get its address and its record
    private Squad Get(BotsGroup group)
    {
        if (group == null) return new Squad();
        if (!_squads.TryGetValue(group.Pointer, out var squad)) _squads[group.Pointer] = squad = new Squad { Group = group };
        return squad;
    }
}
