using System;
using System.Collections.Generic;
using EFT;
using UnityEngine;
using UnityEngine.AI;

namespace UntarControl.Client;

// security holds its checkpoint, patrols walk live's routes, snipers lie in wait. the game's own patrol code does the
// walking and looking, this only decides where to
internal sealed class Duties(MapZones zones, MapRoutes routes, Action<Player> announce)
{
    private sealed class Spot
    {
        internal Vector3 At;
        internal PatrolWay Way;
        internal IntPtr Guard;
    }

    private sealed class Post
    {
        internal Zone Zone;
        internal List<Spot> Spots;
        internal bool Taken;
    }

    private sealed class Guard
    {
        internal Spot Spot;
        internal float MoveOnAt;
    }

    private sealed class Squad
    {
        internal readonly List<BotOwner> Members = [];
        internal readonly List<int> Lately = [];
        internal WildSpawnType Role;
        internal bool Seen, Fought, Leaving;
        internal Post Post;
        internal BotOwner Leader;
        internal Route Route;
        internal int At = -1;
        internal PatrolWay Way;
        internal float MoveOnAt = -1f, StuckSince, Closest, LastContact, MovedAt;
        internal Player Prey;
        internal Vector3? Place;
        internal Vector3 Aim, Start;
        internal float PlaceSince;
        internal bool Reached;
    }

    private const float Arrived = 3f, StuckAfter = 45f, HelpRadius = 250f;
    private const string HuntWay = "UN hunt";

    // the hold patch asks this for every soldier on every decision
    internal static readonly HashSet<IntPtr> OnDuty = [];

    private readonly Dictionary<IntPtr, Squad> _squads = [];
    private readonly Dictionary<IntPtr, Guard> _guards = [];
    private readonly Dictionary<IntPtr, float> _fought = [];
    private readonly List<Post> _posts = [];
    private readonly NavMeshPath _path = new();
    private readonly List<(Player Prey, Vector3? Place, float Until)> _called = [];

    internal void Start()
    {
        OnDuty.Clear();
        foreach (var zone in zones.Checkpoints) _posts.Add(new Post { Zone = zone });
        Plugin.Logger.LogInfo($"UN duties: {_posts.Count} posts, {routes.Ways.Count} ways, {routes.Leave.Count} places to leave.");
    }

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
            if (!_squads.TryGetValue(id, out var squad)) _squads[id] = squad = NewSquad(role, owner.Position, now);
            if (owner.Memory.HaveEnemy) (squad.LastContact, squad.Fought) = (now, true);
            // a team on its way knows where to go, it doesn't sit in cover for someone it lost sight of
            if (IsAlive(squad.Prey) || (squad.Place != null && !squad.Reached))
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
            if (squad.Fought && now - squad.LastContact > 30f)
            {
                squad.Fought = false;
                if (squad.Role == UnRoles.Security) Say(squad, UnLine.AreaSecure, squad.Members[0].Position);
            }
            if (squad.Role == UnRoles.Security && squad.Post == null) TakePost(squad);
            if (squad.Post != null) HoldPost(squad, now);
            else if (IsAlive(squad.Prey)) Chase(squad, now);
            else if (squad.Role == UnRoles.Qrf) Finish(squad, now);
            else if (squad.Place != null) Help(squad, now);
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
    private static void TurnBack(BotOwner soldier, float now)
    {
        OtherMods.Expected.Add(soldier.Pointer);
        DropLost(soldier, now, 30f, 0f);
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

    private Squad NewSquad(WildSpawnType role, Vector3 at, float now)
    {
        var squad = new Squad { Role = role, Start = at, LastContact = now };
        if (role != UnRoles.Qrf) return squad;
        if (_called.Count > 0)
        {
            (squad.Prey, squad.Place, _) = _called[0];
            _called.RemoveAt(0);
        }
        announce(squad.Prey);
        return squad;
    }

    // for a team that is about to spawn. without anyone to hunt it holds the place it was called to
    internal void SendNextAfter(Player prey, Vector3? place, float now) => _called.Add((prey, place, now + 90f));

    internal bool IsHunted(Player prey, float now)
    {
        _called.RemoveAll(c => now > c.Until);
        if (_called.Exists(c => c.Prey == prey)) return true;
        foreach (var squad in _squads.Values)
            if (squad.Seen && squad.Prey == prey) return true;
        return false;
    }

    // he is out of the raid, so they finish like after a fight
    internal void LetGo(Player prey)
    {
        _called.RemoveAll(c => c.Prey == prey);
        foreach (var squad in _squads.Values)
            if (squad.Prey == prey) squad.Prey = null;
    }

    // a team that is done with its last one takes the next, even on its way out
    internal bool Redirect(Player prey)
    {
        foreach (var squad in _squads.Values)
        {
            if (!squad.Seen || squad.Role != UnRoles.Qrf || IsAlive(squad.Prey)) continue;
            squad.Prey = prey;
            squad.Leaving = false;
            squad.MoveOnAt = -1f;
            squad.Aim = default;
            return true;
        }
        return false;
    }

    // patrols close enough come over when one of theirs is attacked
    internal void CallHelp(Vector3 place, Player attacker, BotsGroup victims, float now)
    {
        foreach (var squad in _squads.Values)
        {
            if (!squad.Seen || squad.Role != UnRoles.Patrolman || squad.Members[0].BotsGroup.Pointer == victims?.Pointer) continue;
            if (Vector3.Distance(squad.Members[0].Position, place) > HelpRadius) continue;
            if (squad.Place is { } known)
            {
                if (Vector3.Distance(known, place) < 30f) squad.LastContact = now;
                continue;
            }
            (squad.Place, squad.PlaceSince, squad.LastContact, squad.Reached, squad.MoveOnAt) = (place, now, now, false, -1f);
            var rules = squad.Members[0].BotsGroup.BotGroupHostility;
            if (attacker && rules.InnerHostilityData.EnemiesByWarn.Add(attacker.Id)) rules.UpdateHostilityStatusForAllPlayers();
            Say(squad, UnLine.SupportAlly, place);
            Plugin.Logger.LogInfo($"A UN patrol goes to help, {Vector3.Distance(squad.Members[0].Position, place):0} m away.");
        }
    }

    private void Say(Squad squad, UnLine line, Vector3 nearTo)
    {
        BotOwner closest = null;
        foreach (var soldier in squad.Members)
            if (!closest || Vector3.Distance(soldier.Position, nearTo) < Vector3.Distance(closest.Position, nearTo)) closest = soldier;
        if (closest) Voice.Say(closest.GetPlayer, line);
    }

    private static bool IsAlive(Player player) => player && player.HealthController.IsAlive;

    private void Chase(Squad squad, float now)
    {
        squad.LastContact = now;
        Go(squad, squad.Prey.Position, now);
    }

    // help stays until half a minute without a fight, and doesn't walk there forever
    private void Help(Squad squad, float now)
    {
        var place = squad.Place.Value;
        if (!squad.Reached)
        {
            squad.Reached = Vector3.Distance(squad.Members[0].Position, place) < 20f || now - squad.PlaceSince > 90f;
            squad.LastContact = now;
            Go(squad, place, now);
            return;
        }
        if (now - squad.LastContact < 30f) return;
        squad.Place = null;
        Say(squad, UnLine.AreaSecure, place);
        BackToRoute(squad);
    }

    // a reaction team holds the area for three minutes after its last fight, then it leaves the map
    private void Finish(Squad squad, float now)
    {
        if (!squad.Leaving)
        {
            if (squad.Place is { } place)
            {
                squad.Reached |= Vector3.Distance(squad.Members[0].Position, place) < 20f;
                Go(squad, place, now);
            }
            if (now - squad.LastContact < 180f) return;
            (squad.Leaving, squad.Reached) = (true, false);
            squad.MoveOnAt = -1f;
            squad.Place = PlaceToLeave(squad.Members[0].Position) ?? squad.Start;
            Plugin.Logger.LogInfo($"A reaction team is leaving, {Vector3.Distance(squad.Members[0].Position, squad.Place.Value):0} m to go.");
        }
        var way = squad.Place.Value;
        Go(squad, way, now, false);
        // whoever is there goes, the rest pick a new leader and follow
        foreach (var soldier in squad.Members)
        {
            if (soldier.Memory.HaveEnemy || Vector3.Distance(soldier.Position, way) > (soldier.Boss.IamBoss ? 4f : 10f)) continue;
            soldier.LeaveData.RemoveFromMap();
            squad.Leader = null;
        }
    }

    private Vector3? PlaceToLeave(Vector3 from)
    {
        Vector3? best = null;
        float distance = float.MaxValue;
        foreach (var p in routes.Leave)
        {
            var at = new Vector3(p[0], p[1], p[2]);
            float d = Vector3.Distance(at, from);
            if (d < distance && CanWalk(from, at)) (best, distance) = (at, d);
        }
        return best;
    }

    private void Go(Squad squad, Vector3 to, float now, bool run = true)
    {
        var leader = FindLeader(squad);
        if (!leader || !IsFree(leader)) return;
        // so he picks up his route again once this is over
        squad.Leader = null;
        float left = Vector3.Distance(leader.Position, to);
        if (run && left > 30f)
        {
            leader.PatrollingData.PatrolPathControl._shallRun = true;
            leader.SetTargetMoveSpeed(1f);
        }
        if (leader.Mover.IsMoving) squad.MovedAt = now;
        if (now < squad.MoveOnAt || !NavMesh.SamplePosition(to, out var hit, 10f, -1)) return;
        squad.MoveOnAt = now + Mathf.Clamp(left / 20f, 3f, 15f);
        // far off, a new route from here can lead back the way he came. he keeps the one he has unless he's stuck
        if (squad.Way && squad.Way.name == HuntWay && now - squad.MovedAt < 4f && Vector3.Distance(squad.Aim, hit.position) < Mathf.Max(left * 0.2f, 1f)) return;
        // there already
        if (left < Arrived && Vector3.Distance(squad.Aim, hit.position) < 1f) return;
        squad.Aim = hit.position;

        // two points in turn, he wouldn't set off again for the one he is already walking to
        if (!squad.Way || squad.Way.name != HuntWay) squad.Way = NewWay(HuntWay, hit.position, hit.position);
        var points = squad.Way.Points;
        var next = points[1];
        next.transform.position = hit.position;
        points.RemoveAt(1);
        points.Insert(0, next);
        Send(leader, squad.Way, next);
    }

    private static void BackToRoute(Squad squad)
    {
        squad.Leader = null;
        squad.Way = null;
        squad.At = -1;
        squad.MoveOnAt = -1f;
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
            if (post.Taken) continue;
            float d = Vector3.Distance(at, CenterOf(post.Zone));
            if (d < distance) (best, distance) = (post, d);
        }
        if (best != null) best.Spots ??= FindSpots(best.Zone, at);
        if (best == null || best.Spots.Count < 2)
        {
            squad.Role = UnRoles.Patrolman;
            Plugin.Logger.LogInfo("A UN security squad has no post to hold and patrols instead.");
            return;
        }
        best.Taken = true;
        squad.Post = best;
        Plugin.Logger.LogInfo($"A UN security squad holds {best.Zone.Id}, {distance:0} m away, {best.Spots.Count} spots.");
    }

    private static Vector3 CenterOf(Zone zone) => new(zone.Center[0], zone.Center[1], zone.Center[2]);

    private List<Spot> FindSpots(Zone zone, Vector3 from)
    {
        var spots = new List<Spot>();
        foreach (var at in routes.SpotsOf(zone))
            if (NavMesh.SamplePosition(at, out var hit, 2f, -1) && CanWalk(from, hit.position))
                spots.Add(new Spot { At = hit.position, Way = NewWay("UN post " + zone.Id, hit.position) });
        return spots;
    }

    private void HoldPost(Squad squad, float now)
    {
        foreach (var spot in squad.Post.Spots)
            if (spot.Guard != IntPtr.Zero && !squad.Members.Exists(m => m.Pointer == spot.Guard)) spot.Guard = IntPtr.Zero;
        foreach (var soldier in squad.Members)
        {
            if (OtherMods.HasSain && !squad.Post.Zone.Contains(soldier.Position, 10f, 10f)) TurnBack(soldier, now);
            // guards dont wander off to loot crates
            var loot = soldier.PatrollingData.LootData;
            if (loot.CachedLootPoint != null) loot.DropCachedPoint(PatrolLootPointsData.EAIDropLootPointCause.Period);
            loot._nextCheck = now + 10f;

            if (!IsFree(soldier)) continue;
            if (!_guards.TryGetValue(soldier.Pointer, out var guard))
            {
                _guards[soldier.Pointer] = guard = new Guard();
                StandAlone(soldier);
                TakeSpot(squad.Post, soldier, guard, true);
            }
            if (guard.Spot == null) continue;
            if (guard.MoveOnAt < 0f)
            {
                if (Vector3.Distance(soldier.Position, guard.Spot.At) < Arrived) guard.MoveOnAt = now + UnityEngine.Random.Range(20f, 40f);
                else if (now > -guard.MoveOnAt) TakeSpot(squad.Post, soldier, guard, false);
            }
            else if (now > guard.MoveOnAt) TakeSpot(squad.Post, soldier, guard, false);
        }
    }

    // until he is there the time is a negative one: when to give up on this spot
    private static void TakeSpot(Post post, BotOwner soldier, Guard guard, bool nearest)
    {
        guard.MoveOnAt = -(Time.time + 90f);
        var free = post.Spots.FindAll(s => s.Guard == IntPtr.Zero && s != guard.Spot);
        if (free.Count == 0) return;
        var next = free[UnityEngine.Random.Range(0, free.Count)];
        if (nearest)
            foreach (var spot in free)
                if (Vector3.Distance(spot.At, soldier.Position) < Vector3.Distance(next.At, soldier.Position)) next = spot;
        if (guard.Spot != null) guard.Spot.Guard = IntPtr.Zero;
        next.Guard = soldier.Pointer;
        guard.Spot = next;
        Send(soldier, next.Way, next.Way.Points[0]);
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
        bool sniper = squad.Role == UnRoles.Sniper;
        if (sniper && OtherMods.HasSain && squad.At >= 0)
            foreach (var soldier in squad.Members)
                if (Vector3.Distance(soldier.Position, squad.Route.At(squad.At)) > 50f) TurnBack(soldier, now);
        if (!IsFree(leader))
        {
            squad.StuckSince = now;
            return;
        }
        if (squad.Route == null && !TakeRoute(squad, leader.Position)) return;
        if (leader != squad.Leader)
        {
            squad.Leader = leader;
            Next(squad, now, true);
            return;
        }

        float left = Vector3.Distance(leader.Position, squad.Aim);
        if (left < squad.Closest - 1f)
        {
            squad.Closest = left;
            squad.StuckSince = now;
        }
        if (left < Arrived && squad.MoveOnAt < 0f) squad.MoveOnAt = now + (sniper ? UnityEngine.Random.Range(300f, 420f) : UnityEngine.Random.Range(10f, 25f));
        if (squad.MoveOnAt >= 0f)
        {
            if (now < squad.MoveOnAt) return;
            if (!sniper && UnityEngine.Random.value < 0.3f) Voice.Say(leader.GetPlayer, UnLine.PatrolMove);
            Next(squad, now, false);
        }
        else if (now - squad.StuckSince > StuckAfter) Next(squad, now, true);
    }

    // the way that starts closest, before one another squad already walks
    private bool TakeRoute(Squad squad, Vector3 at)
    {
        float distance = float.MaxValue;
        foreach (var route in routes.Ways)
        {
            if (route.Kind == "sniper" != (squad.Role == UnRoles.Sniper)) continue;
            float d = Vector3.Distance(route.At(route.NearestTo(at)), at);
            foreach (var other in _squads.Values)
                if (other != squad && other.Seen && other.Route == route) d += 10000f;
            if (d < distance) (squad.Route, distance) = (route, d);
        }
        if (squad.Route != null) Plugin.Logger.LogInfo($"A UN {(squad.Role == UnRoles.Sniper ? "sniper" : "patrol")} takes a way of {squad.Route.Points.Length} points ({squad.Route.Kind}), {distance % 10000f:0} m away.");
        return squad.Route != null;
    }

    private void Next(Squad squad, float now, bool nearest)
    {
        int next = nearest ? Nearest(squad) : Onward(squad);
        if (next < 0) next = Nearest(squad);
        squad.MoveOnAt = -1f;
        squad.StuckSince = now;
        squad.Closest = float.MaxValue;
        if (next < 0) return;
        squad.At = next;
        squad.Lately.Add(next);
        if (squad.Lately.Count > (squad.Route.Kind == "route" ? 12 : 3)) squad.Lately.RemoveAt(0);
        squad.Aim = squad.Route.At(next);
        squad.Way = NewWay("UN patrol", squad.Aim);
        Send(squad.Leader, squad.Way, squad.Way.Points[0]);
    }

    // along the route's own links, not back to where he just was
    private int Onward(Squad squad)
    {
        var route = squad.Route;
        var from = squad.Leader.Position;
        var ways = new List<int>();
        if (route.Kind == "route") ways.AddRange(route.Next[squad.At]);
        else
            for (int i = 0; i < route.Points.Length; i++) ways.Add(i);
        int before = squad.Lately.Count > 1 ? squad.Lately[^2] : -1;
        ways.RemoveAll(i => i == squad.At || !CanWalk(from, route.At(i)));
        var fresh = ways.FindAll(i => !squad.Lately.Contains(i));
        if (fresh.Count == 0) fresh = ways.FindAll(i => i != before);
        if (fresh.Count == 0) fresh = ways;
        return fresh.Count == 0 ? -1 : fresh[UnityEngine.Random.Range(0, fresh.Count)];
    }

    private int Nearest(Squad squad)
    {
        int best = -1;
        float distance = float.MaxValue;
        var from = squad.Leader.Position;
        for (int i = 0; i < squad.Route.Points.Length; i++)
        {
            if (i == squad.At) continue;
            // one he may not get to is still better than standing around
            float d = Vector3.Distance(squad.Route.At(i), from) + (CanWalk(from, squad.Route.At(i)) ? 0f : 10000f);
            if (d < distance) (best, distance) = (i, d);
        }
        return best;
    }

    private static void Send(BotOwner soldier, PatrolWay way, PatrolPoint to)
    {
        var data = soldier.PatrollingData;
        var points = data.PointControl;
        // or the game swaps it for one of the spawn zone's own ways after a while
        data.PointChooser._canChangeWays = false;
        // bots like to stop short of a point by a random share of the way. a post is no good from 100 m away
        soldier.Settings.FileSettings.Patrol.CHANCE_TO_CUT_WAY_0_100 = 0f;
        (data.PointChooser.WasCutted, data.PointChooser.PathDistCoef) = (false, 1f);
        var old = points.Way;
        if (old) old.RemoveMe(soldier);
        points.Way = way;
        way.AddUser(soldier);
        // given by hand: a leader's chooser wants points with room for his men and quietly skips the rest
        if (data.CurPatrolPoint?.TargetPoint?.Pointer != to.Pointer) points.SetTarget(new PatrolPointContainer(to));
    }

    private static bool IsFree(BotOwner soldier) => !soldier.Memory.HaveEnemy && soldier.PatrollingData.Status != PatrolStatus.pause;

    // unity gives up on long ways, the game's own waypoints get them there anyway
    private bool CanWalk(Vector3 from, Vector3 to) =>
        NavMesh.SamplePosition(to, out var hit, 2f, -1) && (Vector3.Distance(from, to) > 100f || NavMesh.CalculatePath(from, hit.position, -1, _path) && _path.status == NavMeshPathStatus.PathComplete);

    private static PatrolWay NewWay(string name, params Vector3[] spots)
    {
        var way = new GameObject(name).AddComponent<PatrolWay>();
        way.PatrolType = PatrolType.patrolling;
        way._maxPersons = -1;
        way.Points ??= new Il2CppSystem.Collections.Generic.List<PatrolPoint>();
        foreach (var at in spots)
        {
            var box = new GameObject("UN spot");
            box.transform.SetParent(way.transform, false);
            box.transform.position = at;
            var point = box.AddComponent<PatrolPoint>();
            point.PatrolPointType = PatrolPointType.stayPoint;
            point.PatrolWay = way;
            way.Points.Add(point);
        }
        return way;
    }

#if TESTING
    internal void Quiet()
    {
        foreach (var squad in _squads.Values) squad.LastContact -= 200f;
    }

    internal IEnumerable<string> Describe()
    {
        foreach (var squad in _squads.Values)
        {
            if (!squad.Seen) continue;
            string does = squad.Post != null ? "holds " + squad.Post.Zone.Id
                : IsAlive(squad.Prey) ? $"hunts #{squad.Prey.Id} {Vector3.Distance(squad.Prey.Position, squad.Members[0].Position):0}m"
                : squad.Place is { } place ? $"{(squad.Leaving ? "leaves" : squad.Role == UnRoles.Qrf ? "holds" : squad.Reached ? "helps" : "goes to help")} at {place} {Vector3.Distance(place, squad.Members[0].Position):0}m"
                : $"walks {squad.Route?.Kind} to {squad.At} at {squad.Aim} {Vector3.Distance(squad.Aim, squad.Members[0].Position):0}m, moves on {(squad.MoveOnAt < 0f ? "-" : $"in {squad.MoveOnAt - Time.time:0}s")}, lately [{string.Join(' ', squad.Lately)}]";
            yield return $"{squad.Role} squad of {squad.Members.Count} {does}, contact {Time.time - squad.LastContact:0}s ago: "
                + string.Join(", ", squad.Members.FindAll(m => m && !m.IsDead).ConvertAll(m => $"#{m.Id}{(m.Boss.IamBoss ? " leads" : m.BotFollower.HaveBoss ? " follows" : "")} {m.PatrollingData.Status} {(m.Mover.IsMoving ? "moving" : "still")}{(_guards.TryGetValue(m.Pointer, out var g) && g.Spot != null ? $" spot {squad.Post.Spots.IndexOf(g.Spot)} {Vector3.Distance(m.Position, g.Spot.At):0}m" : squad.Leader ? $" {Vector3.Distance(m.Position, squad.Leader.Position):0}m" : "")}"));
        }
    }
#endif
}
