using System;
using System.Collections.Generic;
using EFT;
using UnityEngine;
using UnityEngine.AI;
using Object = UnityEngine.Object;

namespace UntarControl.Client;

// security holds its checkpoint, the patrol roams. the game's own patrol code does the walking and looking,
// this only decides which points it may use
internal sealed class Duties(MapZones zones, UnExits exits)
{
    private sealed class Post
    {
        internal Zone Zone;
        internal PatrolWay Way;
    }

    private sealed class Squad
    {
        internal readonly List<BotOwner> Members = [];
        internal bool Seen;
        internal Post Post;
        internal bool NoPost;
        internal BotOwner Leader;
        internal PatrolWay Way;
        internal BlackDivisionSeasonPatrolPoint At, Before;
        internal float MoveOnAt = -1f, StuckSince, Closest;
        internal IntPtr Target;
        internal int Visited, Stops;
        internal bool Hunts;
        internal Player Prey;
        internal Vector3 Aim;
        internal float MovedAt;
    }

    private const float Arrived = 3f, StuckAfter = 45f;
    private const string HuntWay = "UN hunt";

    // the hold patch asks this for every soldier on every decision
    internal static readonly HashSet<IntPtr> OnDuty = [];

    private readonly Dictionary<IntPtr, Squad> _squads = [];
    private readonly HashSet<IntPtr> _posted = [];
    private readonly Dictionary<IntPtr, float> _fought = [];
    private readonly List<Post> _posts = [];
    private readonly List<PatrolWay> _areas = [];
    private readonly NavMeshPath _path = new();
    private readonly List<(Player Prey, float Until)> _called = [];
    private BlackDivisionSeasonPatrolPoint[] _route;

    internal void Start()
    {
        OnDuty.Clear();
        foreach (var zone in zones.Checkpoints) _posts.Add(new Post { Zone = zone });

        // season 1 left its black division routes in three of the maps UNTAR patrols
        _route = Object.FindObjectsOfType<BlackDivisionSeasonPatrolPoint>();
        foreach (var zone in Object.FindObjectsOfType<BotZone>())
        {
            if (zone.SnipeZone || zone.PatrolWays == null) continue;
            foreach (var way in zone.PatrolWays)
                if (way && way.PatrolType == PatrolType.patrolling && way.Points.Count > 1 && !IsRoute(way)) _areas.Add(way);
        }
        Plugin.Logger.LogInfo($"UN duties: {_posts.Count} posts, {(_route.Length > 1 ? $"a route of {_route.Length} points" : $"{_areas.Count} patrol areas")}.");
    }

    private static bool IsRoute(PatrolWay way) => way.Points[0].TryCast<BlackDivisionSeasonPatrolPoint>() != null;

    internal void Tick(IEnumerable<(BotOwner Owner, WildSpawnType Role)> soldiers, float now)
    {
        foreach (var squad in _squads.Values)
        {
            squad.Members.Clear();
            squad.Seen = false;
        }
        OtherMods.Expected.Clear();
        foreach (var (owner, role) in soldiers)
        {
            if (!owner || owner.IsDead || owner.BotState != EBotState.Active || owner.PatrollingData?.PointChooser == null || owner.BotsGroup == null) continue;
            OnDuty.Add(owner.Pointer);
            var id = owner.BotsGroup.Pointer;
            if (!_squads.TryGetValue(id, out var squad)) _squads[id] = squad = NewSquad(role);
            // a team on the hunt knows where to go, it doesn't sit in cover for someone it lost sight of
            if (IsAlive(squad.Prey))
            {
                // SAIN searches for him instead of sitting there, so close by that is left to it
                if (OtherMods.HasSain) OtherMods.Expected.Add(owner.Pointer);
                DropLost(owner, now, 10f, OtherMods.HasSain ? OtherMods.NotYet : 0f);
                DropNoise(owner, now);
            }
            else DropLost(owner, now, 20f, 150f);
            DropErrand(owner);
            if (OtherMods.HasSain) Resume(owner, now);
            squad.Members.Add(owner);
            squad.Seen = true;
        }
        foreach (var squad in _squads.Values)
        {
            if (!squad.Seen) continue;
            if (!squad.NoPost && squad.Post == null) TakePost(squad);
            if (squad.Post != null) HoldPost(squad, now);
            else if (IsAlive(squad.Prey)) Chase(squad, now);
            else Roam(squad, now);
        }
    }

    // in a real fight word of an enemy can reach every squad on the map, and each one stood waiting for him for most of
    // a minute. someone far off they never laid eyes on is nobody to wait for
    internal static void DropLost(BotOwner soldier, float now, float unseenFor, float distance)
    {
        var enemy = soldier.Memory.GoalEnemy;
        if (enemy == null || enemy.IsVisible || soldier.Memory.IsUnderFire) return;
        // the squad's last look at him keeps renewing with SAIN, a soldier's own doesnt
        if (now - (OtherMods.HasSain ? enemy.PersonalLastSeenTime : enemy.TimeLastSeenReal) < unseenFor) return;
        if (Vector3.Distance(soldier.Position, enemy.CurrPosition) < distance) return;
        enemy.GroupInfo.EnemyLastSeenTimeSense = -9999f;
        soldier.Memory.GoalEnemy = null;
        OtherMods.Forget(soldier, enemy.Person);
#if TESTING
        Plugin.Logger.LogInfo($"[test] #{soldier.Id} drops #{enemy.Person.Id}, {Vector3.Distance(soldier.Position, enemy.CurrPosition):0}m, unseen {now - enemy.TimeLastSeenReal:0}s");
#endif
    }

    // SAIN pauses a patrol to fight, and leaves it paused
    internal void Resume(BotOwner soldier, float now)
    {
        if (soldier.Memory.HaveEnemy || OtherMods.IsFighting(soldier)) _fought[soldier.Pointer] = now;
        else if (_fought.TryGetValue(soldier.Pointer, out float last) && now - last > 2f)
        {
            _fought.Remove(soldier.Pointer);
            soldier.PatrollingData.Unpause();
        }
    }

    // SAIN goes looking for an enemy it lost, however far that is. a man with a post turns back
    internal static void KeepNear(BotOwner soldier, Vector3 home, float now)
    {
        if (Vector3.Distance(soldier.Position, home) < 50f) return;
        OtherMods.Expected.Add(soldier.Pointer);
        DropLost(soldier, now, 20f, OtherMods.NotYet);
    }

    // a noise can hold a whole team up for the better part of a minute
    private static void DropNoise(BotOwner soldier, float now)
    {
        var place = soldier.Memory.GoalTarget?.GoalTarget;
        if (place == null || soldier.Memory.HaveEnemy || now - place.CreatedTime < 15f) return;
#if TESTING
        Plugin.Logger.LogInfo($"[test] #{soldier.Id} drops noise, {now - place.CreatedTime:0}s old");
#endif
        soldier.BotsGroup.PlaceChecked(place);
        soldier.Memory.GoalTarget.Clear();
    }

    // after a fight a leader sends his men to look where the enemy was. the rogue brain can't do that and stands still for minutes
    private static void DropErrand(BotOwner soldier)
    {
        var request = soldier.BotRequestController?.CurRequest;
        if (request == null || soldier.Memory.HaveEnemy) return;
        if (request.BotRequestType is not (BotRequestType.goToPoint or BotRequestType.throwGrenade or BotRequestType.throwGrenadeFromPlace)) return;
#if TESTING
        Plugin.Logger.LogInfo($"[test] #{soldier.Id} drops errand {request.BotRequestType}");
#endif
        request.Dispose();
    }

    private Squad NewSquad(WildSpawnType role)
    {
        var squad = new Squad { NoPost = role != UnRoles.Security, Hunts = role == UnRoles.Qrf };
        if (squad.Hunts && _called.Count > 0)
        {
            squad.Prey = _called[0].Prey;
            _called.RemoveAt(0);
        }
        if (squad.Hunts) Radio.Show("UNTAR Quick Reaction Forces have arrived on the location.", squad.Prey && !squad.Prey.IsAI);
        return squad;
    }

    // for a team that is about to spawn
    internal void SendNextAfter(Player prey, float now) => _called.Add((prey, now + 90f));

    internal bool IsHunted(Player prey, float now)
    {
        _called.RemoveAll(c => now > c.Until);
        if (_called.Exists(c => c.Prey == prey)) return true;
        foreach (var squad in _squads.Values)
            if (squad.Seen && squad.Prey == prey) return true;
        return false;
    }

    // a team that is done with its last one takes the next
    internal bool Redirect(Player prey)
    {
        foreach (var squad in _squads.Values)
        {
            if (!squad.Seen || !squad.Hunts || IsAlive(squad.Prey)) continue;
            squad.Prey = prey;
            squad.MoveOnAt = -1f;
            squad.Aim = default;
            return true;
        }
        return false;
    }

    private static bool IsAlive(Player player) => player && player.HealthController.IsAlive;

    private void Chase(Squad squad, float now)
    {
        var leader = FindLeader(squad);
        if (!leader || !IsFree(leader)) return;
        // so he picks a patrol of his own once this is over
        squad.Leader = null;
        float left = Vector3.Distance(leader.Position, squad.Prey.Position);
        if (left > 30f)
        {
            leader.PatrollingData.PatrolPathControl._shallRun = true;
            leader.SetTargetMoveSpeed(1f);
        }
        if (leader.Mover.IsMoving) squad.MovedAt = now;
        if (now < squad.MoveOnAt || !NavMesh.SamplePosition(squad.Prey.Position, out var hit, 10f, -1)) return;
        squad.MoveOnAt = now + Mathf.Clamp(left / 20f, 3f, 15f);
        // far off, a new route from here can lead back the way he came. he keeps the one he has unless he's stuck
        if (squad.Way?.name == HuntWay && now - squad.MovedAt < 4f && Vector3.Distance(squad.Aim, hit.position) < left * 0.2f) return;
        squad.Aim = hit.position;

        // two points in turn, he wouldn't set off again for the one he is already walking to
        if (squad.Way?.name != HuntWay)
        {
            squad.Way = NewWay(HuntWay);
            for (int i = 0; i < 2; i++) AddPoint(squad.Way, hit.position);
        }
        var points = squad.Way.Points;
        var next = points[1];
        next.transform.position = hit.position;
        points.RemoveAt(1);
        points.Insert(0, next);
        Send(leader, squad.Way, next);
    }

    internal bool IsManned(Zone zone)
    {
        foreach (var squad in _squads.Values)
            if (squad.Post?.Zone == zone && squad.Members.Exists(m => m && !m.IsDead)) return true;
        return false;
    }

    private void TakePost(Squad squad)
    {
        var at = squad.Members[0].Position;
        Post best = null;
        float distance = float.MaxValue;
        foreach (var post in _posts)
        {
            if (post.Way) continue;
            float d = Vector3.Distance(at, CenterOf(post.Zone));
            if (d < distance) (best, distance) = (post, d);
        }
        if (best == null || !BuildPost(best, at))
        {
            squad.NoPost = true;
            Plugin.Logger.LogInfo("A UN security squad has no post to hold and patrols instead.");
            return;
        }
        squad.Post = best;
        Plugin.Logger.LogInfo($"A UN security squad holds {best.Zone.Id}, {distance:0} m away, {best.Way.Points.Count} spots.");
    }

    // where the UN exit is part of the checkpoint, that is what they guard
    private Vector3 CenterOf(Zone zone)
    {
        var center = new Vector3(zone.Center[0], zone.Center[1], zone.Center[2]);
        return exits.TryFindIn(zone, center, out var exit) ? exit : center;
    }

    private bool BuildPost(Post post, Vector3 from)
    {
        var center = CenterOf(post.Zone);
        var spots = new List<Vector3>();
        foreach (float radius in new[] { 5f, 9f, 13f, 17f })
            for (int i = 0; i < 6 && spots.Count < 8; i++)
            {
                var at = center + Quaternion.Euler(0f, i * 60f + radius * 7f, 0f) * Vector3.forward * radius;
                if (!NavMesh.SamplePosition(at, out var hit, 2.5f, -1) || !post.Zone.Contains(hit.position, 3f, 3f)) continue;
                if (spots.Exists(s => Vector3.Distance(s, hit.position) < 5f) || !CanWalk(from, hit.position)) continue;
                spots.Add(hit.position);
            }
        if (spots.Count < 2) return false;

        var way = NewWay("UN post " + post.Zone.Id);
        foreach (var spot in spots) AddPoint(way, spot);
        post.Way = way;
        return true;
    }

    private static void AddPoint(PatrolWay way, Vector3 at)
    {
        var box = new GameObject("UN spot");
        box.transform.SetParent(way.transform, false);
        box.transform.position = at;
        var point = box.AddComponent<PatrolPoint>();
        point.PatrolPointType = PatrolPointType.stayPoint;
        point.PatrolWay = way;
        way.Points.Add(point);
    }

    private void HoldPost(Squad squad, float now)
    {
        foreach (var soldier in squad.Members)
        {
            if (OtherMods.HasSain) KeepNear(soldier, CenterOf(squad.Post.Zone), now);
            // guards dont wander off to loot crates
            var loot = soldier.PatrollingData.LootData;
            if (loot.CachedLootPoint != null) loot.DropCachedPoint(PatrolLootPointsData.EAIDropLootPointCause.Period);
            loot._nextCheck = now + 10f;

            if (_posted.Contains(soldier.Pointer) || !IsFree(soldier)) continue;
            _posted.Add(soldier.Pointer);
            StandAlone(soldier);
            Send(soldier, squad.Post.Way);
        }
    }

    // a follower trails his leader in a column, a guard keeps a spot of his own
    private static void StandAlone(BotOwner soldier)
    {
        if (soldier.Boss.IamBoss) soldier.Boss._followers.SetTargetFollowersCount(0);
        if (soldier.BotFollower.HaveBoss) soldier.BotFollower.Dispose();
        // a leader's own kind of patrol wants points with room for his men
        else soldier.PatrollingData.SetMode(PatrolMode.simple, PatrollingData.GetPointChooser(soldier, PatrolMode.simple, null));
    }

    private static BotOwner FindLeader(Squad squad)
    {
        var leader = squad.Members.Find(m => m.Boss.IamBoss);
        if (leader) return leader;
        leader = squad.Members[0];
        if (leader.BotFollower.HaveBoss) return null;
        if (squad.Members.Count > 1) leader.Boss.SetBoss(squad.Members.Count - 1);
        return leader;
    }

    private void Roam(Squad squad, float now)
    {
        var leader = FindLeader(squad);
        if (!leader) return;
        if (!IsFree(leader))
        {
            squad.StuckSince = now;
            return;
        }
        if (leader != squad.Leader)
        {
            squad.Leader = leader;
            squad.MoveOnAt = -1f;
            Next(squad, now);
            return;
        }

        var target = leader.PatrollingData.CurPatrolPoint?.TargetPoint;
        if (!target)
        {
            Next(squad, now);
            return;
        }
        if (target.Pointer != squad.Target)
        {
            squad.Target = target.Pointer;
            squad.Visited++;
            squad.Closest = float.MaxValue;
        }

        float left = Vector3.Distance(leader.Position, target.position);
        if (left < squad.Closest - 1f)
        {
            squad.Closest = left;
            squad.StuckSince = now;
        }
        if (_route.Length > 1)
        {
            if (left < Arrived && squad.MoveOnAt < 0f)
                squad.MoveOnAt = now + (squad.At && squad.At.isPointOfInterest ? UnityEngine.Random.Range(15f, 30f) : UnityEngine.Random.value < 0.3f ? UnityEngine.Random.Range(6f, 12f) : 0f);
            if (squad.MoveOnAt >= 0f ? now >= squad.MoveOnAt : now - squad.StuckSince > StuckAfter) Next(squad, now);
        }
        // the game picks the points inside an area by itself, so only the area is changed here
        else if (squad.Visited > squad.Stops || (left > Arrived && now - squad.StuckSince > StuckAfter)) Next(squad, now);
    }

    private void Next(Squad squad, float now)
    {
        bool stuck = squad.MoveOnAt < 0f && squad.At;
        squad.MoveOnAt = -1f;
        squad.StuckSince = now;
        squad.Closest = float.MaxValue;
        if (_route.Length > 1) NextOnRoute(squad, stuck);
        else NextArea(squad);
    }

    private void NextOnRoute(Squad squad, bool stuck)
    {
        var leader = squad.Leader;
        BlackDivisionSeasonPatrolPoint next = null;
        var ways = squad.At ? squad.At.NextPointVariants : null;
        if (ways != null && !stuck)
        {
            int from = UnityEngine.Random.Range(0, Math.Max(1, ways.Count));
            for (int i = 0; i < ways.Count && !next; i++)
            {
                var way = ways[(from + i) % ways.Count];
                if (way && way != squad.Before && way != squad.At && CanWalk(leader.Position, way.position)) next = way;
            }
        }
        // at the start, at a dead end, or when the way there is blocked
        if (!next)
        {
            float distance = float.MaxValue;
            foreach (var point in _route)
            {
                float d = Vector3.Distance(point.position, leader.Position);
                if (d >= distance || d < Arrived || point == squad.At || point == squad.Before || !CanWalk(leader.Position, point.position)) continue;
                (next, distance) = (point, d);
            }
        }
        if (!next) return;
        squad.Before = squad.At;
        squad.At = next;
        if (!squad.Way || squad.Way.name == HuntWay) squad.Way = NewWay("UN patrol");
        squad.Way.Points.Clear();
        squad.Way.Points.Add(next);
        Send(leader, squad.Way);
    }

    private void NextArea(Squad squad)
    {
        var leader = squad.Leader;
        squad.Visited = 0;
        squad.Stops = UnityEngine.Random.Range(3, 6);
        var near = new List<PatrolWay>();
        foreach (float reach in new[] { 350f, 700f, 1500f })
        {
            foreach (var way in _areas)
            {
                float d = Vector3.Distance(way.MiddlePos, leader.Position);
                if (way != squad.Way && d is > 60f && d < reach) near.Add(way);
            }
            if (near.Count > 1) break;
            near.Clear();
        }
        while (near.Count > 0)
        {
            int i = UnityEngine.Random.Range(0, near.Count);
            var way = near[i];
            near.RemoveAt(i);
            if (!CanWalk(leader.Position, way.Points[0].position)) continue;
            squad.Way = way;
            Send(leader, way);
            return;
        }
    }

    private static void Send(BotOwner soldier, PatrolWay way, PatrolPoint to = null)
    {
        var data = soldier.PatrollingData;
        var points = data.PointControl;
        // or the game swaps it for one of the spawn zone's own ways after a while
        data.PointChooser._canChangeWays = false;
        if (points.Way) points.Way.RemoveMe(soldier);
        points.Way = way;
        way.AddUser(soldier);
        // a leader's chooser wants points with room for his men and quietly skips the rest. he then stood around until
        // his time at the old spot was up
        var next = to ? new PatrolPointContainer(to) : data.PointChooser.FindNextPoint(true, true, -1, false, null);
        if (next?.TargetPoint && data.CurPatrolPoint?.TargetPoint?.Pointer != next.TargetPoint.Pointer) points.SetTarget(next);
    }

    private static bool IsFree(BotOwner soldier) => !soldier.Memory.HaveEnemy && soldier.PatrollingData.Status != PatrolStatus.pause;

    private bool CanWalk(Vector3 from, Vector3 to) =>
        NavMesh.SamplePosition(to, out var hit, 2f, -1) && NavMesh.CalculatePath(from, hit.position, -1, _path) && _path.status == NavMeshPathStatus.PathComplete;

    private static PatrolWay NewWay(string name)
    {
        var way = new GameObject(name).AddComponent<PatrolWay>();
        way.PatrolType = PatrolType.patrolling;
        way._maxPersons = -1;
        way.Points ??= new Il2CppSystem.Collections.Generic.List<PatrolPoint>();
        return way;
    }

#if TESTING
    internal IEnumerable<string> Describe()
    {
        foreach (var squad in _squads.Values)
        {
            if (!squad.Seen) continue;
            var target = squad.Leader ? squad.Leader.PatrollingData.CurPatrolPoint?.TargetPoint : null;
            yield return $"squad of {squad.Members.Count} {(squad.Post != null ? "holds " + squad.Post.Zone.Id : $"{(IsAlive(squad.Prey) ? $"hunts #{squad.Prey.Id} {Vector3.Distance(squad.Prey.Position, squad.Members[0].Position):0}m" : "roams")}, leader #{(squad.Leader ? squad.Leader.Id : 0)} to {(target ? target.name + " " + target.position + $" {Vector3.Distance(target.position, squad.Leader.Position):0}m" : "-")} on {(squad.Way ? squad.Way.name : "-")} visited {squad.Visited}/{squad.Stops}")}: "
                + string.Join(", ", squad.Members.FindAll(m => m && !m.IsDead).ConvertAll(m => $"#{m.Id}{(m.Boss.IamBoss ? " leads" : m.BotFollower.HaveBoss ? " follows" : "")} {m.PatrollingData.Status} {(m.Mover.IsMoving ? "moving" : "still")}{(squad.Post != null ? $" {Vector3.Distance(m.Position, CenterOf(squad.Post.Zone)):0}m from post" : squad.Leader ? $" {Vector3.Distance(m.Position, squad.Leader.Position):0}m" : "")}"));
        }
    }
#endif
}
