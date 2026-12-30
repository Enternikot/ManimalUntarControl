using System;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using SPTushonka.Reflection.Utils;
using UnityEngine;

namespace UntarControl.Client;

internal sealed partial class UnRaid : IDisposable
{
    private enum Standing { Neutral, Investigated, Enemy }

    private sealed class Tracked
    {
        internal Player Player;
        internal BotOwner Owner;
        internal WildSpawnType Role;
        internal IntPtr Squad;
        internal BotsGroup Group;
        internal bool Hostile, Ours;
    }

    internal const float TickTime = 0.25f;
    private const float StartGrace = 20f, FightMemory = 15f;

    private readonly Player _me;
    private readonly GameWorld _world;
    private readonly Radio _radio;
    private readonly UnExits _exits;
    private readonly KillJudge _judge = new();
    private readonly Warnings _warnings = new();
    private readonly Dictionary<IntPtr, Tracked> _bots = [];
    private readonly HashSet<IntPtr> _alive = [];
    private readonly HashSet<string> _sealsSeen = [];
    private readonly SortedSet<string> _qrfCalls;
    private readonly MapZones _zones;
    private readonly Checkpoint _checkpoint;
    private readonly Duties _duties;
    private readonly List<(float At, Zone Zone, Vector3 Target)> _shells = [];
    private readonly HashSet<string> _opened = [];
    private readonly GlobalEventDispatcher.SoundDelegate _onSound;
    private readonly float _started = Time.time;

    private Standing _standing;
    private bool _unjustified;
    private float _nextTick, _verdictAt, _nextQrf, _lastFight = -100f, _postSince, _stillSince, _sprintSince = -1f, _forgivingUntil;
    private bool _zonesChecked, _shotFired;
    private (BotOwner Soldier, float Until, bool Down) _airShot;
    private BotOwner _stopped;
    private bool _crowded;
    private (BotOwner Soldier, float Until, bool Shown) _signal;
    private Player _warner;
    private float _distractedAt = -100f;
    private Vector3 _wasAt;
    private float _wasThen, _cameCloser, _nextPassing;
    private const string ExitCheck = "Exit check";
    private ExfiltrationPoint _heldAt;
    private float _heldFor, _nextHeldNote, _guardLeft = float.MaxValue;

    private UnRaid(GameWorld world, Player me, SortedSet<string> qrfCalls)
    {
        _world = world;
        _me = me;
        _radio = new Radio(me);
        _exits = new UnExits(world);
        _qrfCalls = qrfCalls;
        _zones = MapZones.Load(world.LocationId);
        _checkpoint = new Checkpoint(me, _radio);
        _duties = new Duties(_zones, MapRoutes.Load(world.LocationId), _radio);
        _onSound = new Action<IPlayer, Vector3, float, AISoundType>(OnSound);
        Singleton<GlobalEventDispatcher>.Instance.add_OnSoundPlayed(_onSound);
    }

    // only a season character's maps come with UN squads, so those squads are the switch for all of this
    internal static UnRaid Create(GameWorld world)
    {
        var me = world.MainPlayer;
        var waves = ClientAppUtils.GetMainApp()?._localRaidSettings?.selectedLocation?.BossLocationSpawn;
        if (!me || waves == null || me.Side == EPlayerSide.Savage) return null;

        int squads = 0;
        var calls = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var wave in waves)
        {
            if (!UnRoles.IsUn(wave?.BossName)) continue;
            if (string.IsNullOrEmpty(wave.TriggerId)) squads++;
            else calls.Add(wave.TriggerId);
        }
#if !TESTING
        if (squads + calls.Count == 0) return null;
#endif

        var raid = new UnRaid(world, me, calls);
        Plugin.Logger.LogInfo($"UN rules on: {squads} squads, {calls.Count} reaction teams, {raid._exits.Count} UN exits, {raid._zones.Sealed.Count} sealed areas, {raid._zones.Checkpoints.Count} checkpoints, {raid._zones.Mortar.Count} mortar areas, radio {(raid._radio.IsEquipped() ? "equipped" : "missing")}.");
        raid.Part("UN duties", raid._duties.Start);
        return raid;
    }

    public void Dispose()
    {
        Duties.OnDuty.Clear();
        Singleton<GlobalEventDispatcher>.Instance?.remove_OnSoundPlayed(_onSound);
    }

    // for when the rules break down mid raid: nobody should be left with shut exits
    internal void Forgive()
    {
        SetSquads(false);
        OpenExits();
    }

    // the game only starts an exit when someone steps in, whoever already stands there needs a nudge
    private void OpenExits()
    {
        _exits.Set(false);
        var exit = _exits.Around(_me);
        if (exit) exit.Proceed(_me);
    }

    private readonly Dictionary<string, int> _faults = [];
    private readonly HashSet<(IntPtr Squad, int Pmc)> _outlaws = [];
    private readonly List<Player> _wanted = [];

    // the extras may fail without taking the kill rules and exits with them
    private void Part(string name, Action run)
    {
        int faults = _faults.GetValueOrDefault(name);
        if (faults >= 3) return;
        try { run(); }
        catch (Exception e)
        {
            _faults[name] = ++faults;
            Plugin.Logger.LogError($"{name} failed{(faults >= 3 ? " and is off for this raid" : "")}: {e}");
        }
    }

    private void OnSound(IPlayer person, Vector3 position, float power, AISoundType type)
    {
        if (type != AISoundType.step && person != null && person.Pointer == _me.Pointer) _shotFired = true;
    }

    // the hit itself makes the squad notice me, so look at who they were after just before it lands
    internal void BeforeHit(Player victim)
    {
        if (!_bots.TryGetValue(victim.Pointer, out var bot) || bot.Group == null || UnRoles.Contains(bot.Role)) return;
        for (int i = 0; i < bot.Group.MembersCount; i++)
            if (IsMe(bot.Group.Member(i)?.Memory?.GoalEnemy?.Person)) _judge.Noticed(bot.Group);
    }

    internal void OnHit(Player victim)
    {
        if (!_bots.TryGetValue(victim.Pointer, out var bot)) return;
        var attacker = victim.LastAggressor?.TryCast<Player>();
        if (UnRoles.Contains(bot.Role))
        {
            if (attacker && !(attacker.IsAI && UnRoles.Contains(attacker.Profile.Info.Settings.Role))) _duties.CallHelp(victim.Position, attacker, bot.Group, Time.time);
            if (IsMe(victim.LastAggressor)) BecomeEnemy("You attacked a UN soldier.");
            return;
        }
        if (!IsMe(victim.LastAggressor)) return;
        if (_zones.InCheckpoint(victim.Position) && !_judge.IsJustified(bot.Role, bot.Group, bot.Hostile))
        {
            BecomeEnemy("You attacked someone inside a UN checkpoint.");
            return;
        }
        _judge.Hit(bot.Group);
        if (KillJudge.IsUntarsEnemy(bot.Role)) _lastFight = Time.time;
    }

    // someone else's property: a soldier close by sees it, otherwise it comes down to luck
    internal void OnLoot(LootableContainer box)
    {
        const float close = 30f;
        if (_standing == Standing.Enemy) return;
        foreach (var bot in _bots.Values)
        {
            if (!UnRoles.Contains(bot.Role) || !bot.Player || !bot.Player.HealthController.IsAlive || Vector3.Distance(bot.Player.Position, _me.Position) > close) continue;
            Plugin.Logger.LogInfo($"Opened a UN container {Vector3.Distance(bot.Player.Position, _me.Position):0} m from a UN soldier.");
            _radio.ReportHostile();
            BecomeEnemy("A UN soldier caught you opening a UN container.");
            return;
        }
        if (!_opened.Add(box.Id)) return;
        var perks = Perk.Of(_me.Profile);
        float chance = Plugin.LootRisk.Value * (perks.Contains(Perk.Lucky) ? 0.5f : perks.Contains(Perk.Unlucky) ? 2f : 1f);
        bool noticed = UnityEngine.Random.Range(0f, 100f) < chance;
        Plugin.Logger.LogInfo($"Opened a UN container with no soldier around, {chance:0} % risk: {(noticed ? "noticed" : "unnoticed")}.");
        if (!noticed)
        {
            Radio.Show("Nobody noticed you opening the UN container.");
            return;
        }
        _radio.ReportHostile();
        BecomeEnemy("UNTAR found out that you opened one of its containers.");
    }

    internal void Tick()
    {
        float now = Time.time;
        if (!_me || !_me.HealthController.IsAlive) return;
        Part("radio", () => _radio.Tick(now));
        Part("Warning shot", () => FireInTheAir(now));
        if (now < _nextTick) return;
        _nextTick = now + TickTime;

        Look(now);
        Part("outlaws", MarkOutlaws);
        Part("UN duties", () => _duties.Tick(OnDuty(), now));
        Part("reaction force", () => Avenge(now));
#if TESTING
        Part("Test", () => Test(now));
#endif
        Part("timed exits", () => _exits.OpenTimed(_me));
        Part("UN areas", () => CheckZones(now));
        if (_standing == Standing.Investigated && now >= _verdictAt) GiveVerdict();
        if (_standing == Standing.Neutral && now - _started > StartGrace)
        {
            NoticeOwnHostility(now);
            if (_standing == Standing.Neutral && Plugin.Warnings.Value) Part("Warnings", () => Warn(now));
        }
        _shotFired = false;
        Part(ExitCheck, () => HoldExit(now));
        if (_standing != Standing.Neutral) _exits.Hold();
        if (_standing != Standing.Neutral)
        {
            SetSquads(true);
            if (_checkpoint.Busy) Part("Inspection", () => _checkpoint.End(now));
            if (_stopped) Part("Warnings", () => Watch(null));
        }
        Part("Inspection", () => _checkpoint.Tick(now));
        if (_standing == Standing.Enemy) SendQrf(now);
    }

    private IEnumerable<(BotOwner, WildSpawnType)> OnDuty()
    {
        foreach (var bot in _bots.Values)
            if (bot.Owner && (bot.Role == UnRoles.Qrf || Plugin.Duties.Value && bot.Role is UnRoles.Security or UnRoles.Patrolman or UnRoles.Sniper)) yield return (bot.Owner, bot.Role);
    }

    private void Look(float now)
    {
        _alive.Clear();
        foreach (var player in _world.AllAlivePlayersList)
        {
            if (!player || !player.IsAI) continue;
            _alive.Add(player.Pointer);
            if (!_bots.TryGetValue(player.Pointer, out var bot))
                _bots[player.Pointer] = bot = new Tracked { Player = player, Role = player.Profile.Info.Settings.Role };

            var owner = player.AIData?.BotOwner;
            if (!owner || owner.BotsGroup == null) continue;
            bot.Owner = owner;
            bot.Group = owner.BotsGroup;
            bot.Squad = bot.Group.Pointer;
            if (UnRoles.Contains(bot.Role))
            {
                _radio.LearnVoice(player.Speaker);
                if (!bot.Ours) bot.Ours = OtherMods.KeepFromOrbit(owner);
                continue;
            }
            bot.Hostile = bot.Group.IsEnemy(_me.Cast<IPlayer>());
            if (!IsMe(owner.Memory?.GoalEnemy?.Person)) continue;
            _judge.Noticed(bot.Group);
            _lastFight = now;
        }

        List<IntPtr> gone = null;
        foreach (var (id, bot) in _bots)
            if (!_alive.Contains(id)) (gone ??= []).Add(id);
        if (gone == null) return;
        foreach (var id in gone)
        {
            _bots.Remove(id, out var bot);
            // a reaction team can also just leave
            if (!bot.Player || bot.Player.HealthController.IsAlive) continue;
            if (UnRoles.Contains(bot.Role)) Remember(bot.Player.LastAggressor);
            if (IsMe(bot.Player.LastAggressor)) OnKill(bot, now);
        }
    }

    // the season has soldiers ignore every pmc. the ones out for the player are shot on sight instead
    private void MarkOutlaws()
    {
        foreach (var pmc in _bots.Values)
        {
            if (!_judge.IsOutlaw(pmc.Role, pmc.Group, pmc.Hostile) && !_wanted.Contains(pmc.Player)) continue;
            foreach (var soldier in _bots.Values)
            {
                if (soldier.Group == null || !UnRoles.Contains(soldier.Role) || !_outlaws.Add((soldier.Squad, pmc.Player.Id))) continue;
                var rules = soldier.Group.BotGroupHostility;
                rules.InnerHostilityData.EnemiesByWarn.Add(pmc.Player.Id);
                rules.UpdateHostilityStatusForAllPlayers();
            }
        }
    }

    private void Remember(IPlayer killer)
    {
        var player = killer?.TryCast<Player>();
        if (!Plugin.Avengers.Value || !player || _wanted.Contains(player) || (player.IsAI && UnRoles.Contains(player.Profile.Info.Settings.Role))) return;
        _wanted.Add(player);
        Plugin.Logger.LogInfo($"{(player == _me ? "The player" : player.Profile.Info.Settings.Role.ToString())} killed a UN soldier.");
    }

    // whoever kills a soldier gets a reaction team after him, as long as the map has one left
    private void Avenge(float now)
    {
        for (int i = _wanted.Count - 1; i >= 0; i--)
        {
            var killer = _wanted[i];
            if (!killer || !killer.HealthController.IsAlive)
            {
                _wanted.RemoveAt(i);
                continue;
            }
            if (_duties.IsHunted(killer, now) || _duties.Redirect(killer) || now < _nextQrf || _qrfCalls.Count == 0) continue;
            _nextQrf = now + 150f;
            CallQrf(_qrfCalls.Min, killer);
        }
    }

    private void OnKill(Tracked bot, float now)
    {
        if (_standing == Standing.Enemy) return;
        if (UnRoles.Contains(bot.Role))
        {
            BecomeEnemy("You killed a UN soldier.");
            return;
        }
        if (!_radio.IsEquipped())
        {
            BecomeEnemy("You killed someone without a UN radio to answer for it.");
            return;
        }

        bool justified = _judge.IsJustified(bot.Role, bot.Group, bot.Hostile);
        Plugin.Logger.LogInfo($"Kill of {bot.Role}: {(justified ? "justified" : "not justified")}.");
        if (Plugin.Witnesses.Value && IsWitnessed(bot))
        {
            JudgeSeenKill(justified);
            return;
        }
        _unjustified |= !justified;
        bool first = _standing == Standing.Neutral;
        _standing = Standing.Investigated;
        _verdictAt = Math.Max(_verdictAt, now + Plugin.KillCheck.Value);
        _radio.Report(first ? UnLine.CheckStart : UnLine.CheckMore);
        Radio.Show(first ? "UNTAR is investigating your kill. Until they finish you count as hostile." : "UNTAR is adding another kill to its investigation.", true);
        SetSquads(true);
        _exits.Set(true);
    }

    // no need to look into what a soldier saw himself
    private void JudgeSeenKill(bool justified)
    {
        if (!justified)
        {
            _radio.Report(UnLine.CheckRejected);
            BecomeEnemy("UNTAR saw you kill someone who was no threat to you.");
            return;
        }
        _forgivingUntil = Time.time + 5f;
        // an older kill may still be under investigation, this one just doesnt add to it
        if (_standing != Standing.Neutral) return;
        _radio.Report(UnLine.CheckConfirmed);
        Radio.Show("UNTAR saw it. The kill was justified.");
    }

    private bool IsWitnessed(Tracked victim)
    {
        const float close = 30f, inSight = 120f;
        var at = victim.Player.Position;
        foreach (var bot in _bots.Values)
        {
            if (!UnRoles.Contains(bot.Role) || !bot.Player || !bot.Player.HealthController.IsAlive) continue;
            float toVictim = Vector3.Distance(bot.Player.Position, at), toMe = Vector3.Distance(bot.Player.Position, _me.Position);
            bool seen = Mathf.Min(toVictim, toMe) < close
                || (toVictim < inSight && !Physics.Linecast(Chest(bot.Player), at + Vector3.up * 0.5f, LayersThatHide))
                || (toMe < inSight && !Physics.Linecast(Chest(bot.Player), Chest(_me), LayersThatHide));
            if (!seen) continue;
            Plugin.Logger.LogInfo($"Seen by a UN soldier, {toVictim:0} m from the victim and {toMe:0} m from the player.");
            return true;
        }
        return false;
    }

    private void GiveVerdict()
    {
        if (_unjustified)
        {
            _radio.Report(UnLine.CheckRejected);
            BecomeEnemy("UNTAR found your kill was not self-defense.");
            return;
        }
        _standing = Standing.Neutral;
        _forgivingUntil = Time.time + 5f;
        SetSquads(false);
        OpenExits();
        _radio.Report(UnLine.CheckConfirmed);
        Radio.Show("UNTAR has cleared you. The kill was justified.");
        Plugin.Logger.LogInfo("Investigation over: cleared.");
    }

    internal void MarkExit(EFT.UI.BattleTimer.ExitTimerPanel row) => _exits.Mark(row, _standing != Standing.Neutral);

    private void BecomeEnemy(string why)
    {
        if (_standing == Standing.Enemy) return;
        _standing = Standing.Enemy;
        _nextQrf = Time.time + 30f;
        // let go of the one who gave the warning first, or he turns his back on the player again
        Watch(null);
        SetSquads(true);
        Point();
        _exits.Set(true);
        if (_zones.InCheckpoint(_me.Position)) _duties.CallHelp(_me.Position, _me, null, Time.time);
        Radio.Show(why + " You are hostile to UNTAR for the rest of this raid, and its exits are closed to you.", true);
        Plugin.Logger.LogInfo($"Hostile to UNTAR: {why}");
    }

    // an enemy is only a name to them until they happen to see him, so they walked on with him right next to them.
    // one soldier with the player in the open is enough for his whole squad
    private void Point()
    {
        const float inSight = 80f;
        var me = _me.Cast<IPlayer>();
        var near = new List<Tracked>();
        var told = new HashSet<IntPtr>();
        foreach (var bot in _bots.Values)
        {
            if (bot.Group == null || !bot.Owner || !UnRoles.Contains(bot.Role) || !bot.Player.HealthController.IsAlive) continue;
            if (Vector3.Distance(bot.Player.Position, _me.Position) > inSight) continue;
            near.Add(bot);
            if (told.Contains(bot.Squad) || Physics.Linecast(Chest(bot.Player), Chest(_me), LayersThatHide)) continue;
            told.Add(bot.Squad);
            bot.Group.ReportAboutEnemy(me, EEnemyPartVisibleType.Sence, bot.Owner);
        }
        foreach (var bot in near)
        {
            if (!told.Contains(bot.Squad)) continue;
            OtherMods.PointOut(bot.Owner, me);
            bot.Owner.Steering.LookToPoint(Chest(_me));
        }
    }

    // the soldiers' own rules can turn on the player too. one squad's enemy is everyone's enemy
    private void NoticeOwnHostility(float now)
    {
        foreach (var bot in _bots.Values)
        {
            if (bot.Group == null || !UnRoles.Contains(bot.Role) || !bot.Group.IsEnemy(_me.Cast<IPlayer>())) continue;
            if (now < _forgivingUntil)
            {
                SetSquads(false);
                return;
            }
            var why = bot.Group.BotGroupHostility.InnerHostilityData;
            bool warned = why.EnemiesByWarn.Contains(_me.Id), hit = why.EnemiesByHit.Contains(_me.Id), witness = why.BotKillersByWitness.Contains(_me.Id);
            Plugin.Logger.LogInfo($"A UN squad turned hostile by itself (warned {warned}, hit {hit}, witness {witness}).");
            // kills are judged here, a soldier who saw one doesnt get to decide
            if (witness && !warned && !hit) SetSquads(false);
            else BecomeEnemy(hit ? "You attacked a UN soldier." : warned ? "You ignored a UN soldier's warning." : "UN soldiers consider you a threat.");
            return;
        }
    }

    private void SetSquads(bool hostile)
    {
        int id = _me.Id;
        var done = new HashSet<IntPtr>();
        foreach (var bot in _bots.Values)
        {
            if (bot.Group == null || !UnRoles.Contains(bot.Role) || !done.Add(bot.Squad)) continue;
            var rules = bot.Group.BotGroupHostility;
            var lists = rules.InnerHostilityData;
            if (hostile)
            {
                if (!lists.EnemiesByWarn.Add(id)) continue;
            }
            else
            {
                foreach (var list in new[] { lists.EnemiesByWarn, lists.EnemiesByHit, lists.BotKillersByWitness, lists.EnemiesByMarkOfUnknownDistance, lists.EnemiesByFollowGetHit })
                    list?.Remove(id);
            }
            rules.UpdateHostilityStatusForAllPlayers();
            if (hostile) continue;
            // a soldier keeps shooting at whoever he still remembers
            var me = _me.Cast<IPlayer>();
            for (int i = 0; i < bot.Group.MembersCount; i++) bot.Group.Member(i)?.Memory?.DeleteInfoAboutEnemy(me);
            if (!OtherMods.HasSain) continue;
            foreach (var soldier in _bots.Values)
                if (soldier.Squad == bot.Squad && soldier.Owner) OtherMods.Forget(soldier.Owner, me);
        }
    }

    private void SendQrf(float now)
    {
        if (!Plugin.QrfHunts.Value || now < _nextQrf || _qrfCalls.Count == 0) return;
        _nextQrf = now + 150f;
        CallQrf(_qrfCalls.Min, _me);
    }

    private void CallQrf(string call, Player prey, Vector3? place = null)
    {
        if (!_qrfCalls.Remove(call)) return;
        Plugin.Logger.LogInfo($"Calling a reaction team: {call}");
        _duties.SendNextAfter(prey != _me || _standing == Standing.Enemy ? prey : null, place, Time.time);
        Singleton<GlobalEventDispatcher>.Instance.AnyEvent(call);
    }

    private void CheckZones(float now)
    {
        var at = _me.Position + Vector3.up * 0.9f;
        if (!_zonesChecked)
        {
            _zonesChecked = true;
            _zones.Forget(at);
        }

        // no tape on this client's doors, so say it before someone walks in
        for (int i = _zones.Sealed.Count - 1; i >= 0; i--)
        {
            var zone = _zones.Sealed[i];
            if (!zone.Contains(at))
            {
                if (_standing != Standing.Enemy && zone.Contains(at, 5f, 0.5f) && _sealsSeen.Add(zone.Id))
                    Radio.Show("Sealed UN area. Going in makes you hostile to UNTAR and may bring their reaction force.", true);
                continue;
            }
            _zones.Sealed.RemoveAt(i);
            if (_standing == Standing.Enemy) continue;
            _radio.ReportHostile();
            BecomeEnemy("You entered a sealed UN area.");
        }

        for (int i = _zones.Reaction.Count - 1; i >= 0; i--)
        {
            var zone = _zones.Reaction[i];
            if (!zone.Contains(at)) continue;
            _zones.Reaction.RemoveAt(i);
            CallQrf(zone.Call, _me, new Vector3(zone.Center[0], zone.Center[1], zone.Center[2]));
        }

        for (int i = _zones.Mortar.Count - 1; i >= 0; i--)
        {
            var zone = _zones.Mortar[i];
            if (!zone.Contains(at)) continue;
            _zones.Mortar.RemoveAt(i);
            if (Plugin.Mortars.Value && UnityEngine.Random.Range(0f, 100f) < zone.Chance) _shells.Add((now + UnityEngine.Random.Range(zone.Delay[0], zone.Delay[1]), zone, _me.Position));
        }

        for (int i = _shells.Count - 1; i >= 0; i--)
        {
            if (now < _shells[i].At) continue;
            var (_, zone, target) = _shells[i];
            _shells.RemoveAt(i);
            // they don't shell their own
            foreach (var bot in _bots.Values)
            {
                if (!UnRoles.Contains(bot.Role) || !bot.Player || !zone.Contains(bot.Player.Position, 0f, 5f)) continue;
                zone = null;
                break;
            }
            Plugin.Logger.LogInfo(zone == null ? "No mortars, a UN soldier is in the area." : $"Mortars on {zone.Id}, {Vector3.Distance(target, _me.Position):0} m from the player.");
            if (zone != null) _world.ServerShellingController?.StartShellingPosition(target);
        }
    }

    private void Warn(float now)
    {
        var soldier = FindNearest(50f, out float distance);
        // whoever is in a fight has other things to do
        if (soldier?.Owner && soldier.Owner.Memory.HaveEnemy) (soldier, _distractedAt) = (null, now);
        var guard = soldier?.Player;
        bool atPost = soldier?.Role == UnRoles.Security && (_zones.Checkpoints.Count > 0 ? _zones.InCheckpoint(_me.Position) : distance < 20f);
        bool fighting = now - _lastFight < FightMemory;
        bool aiming = !fighting && _me.HandsController && _me.HandsController.IsAiming;
        // at a post nobody raises a gun, elsewhere only the one looking down the barrel minds
        var target = !aiming ? null : atPost ? guard : AimedAt(40f);
        bool radio = _radio.IsEquipped();

        if (atPost && radio && !fighting && distance < 30f && Plugin.Inspections.Value) _checkpoint.Begin(soldier.Owner, now);

        var step = _me.Position - _wasAt;
        step.y = 0f;
        if (step.magnitude > 0.3f * (now - _wasThen)) _stillSince = now;
        // waiting for the soldier or for the exit is not loitering
        if (!atPost || fighting || _checkpoint.Busy || _exits.IsWaiting(_me) || now - _wasThen > 2f) _postSince = _stillSince = now;
        // the guard comes right up to the player for a check, and standing there afterwards isn't crowding him
        if (_checkpoint.Busy) _cameCloser = 0f;

        bool sprinting = atPost && !fighting && _me.IsSprintEnabled;
        if (!sprinting) _sprintSince = -1f;
        else if (_sprintSince < 0f)
        {
            _sprintSince = now;
            if (!radio) _radio.Order(guard, UnLine.SlowDown);
        }
        bool ran = sprinting && now - _sprintSince >= 0.5f;
        if (ran && !radio)
        {
            _radio.Order(guard, UnLine.CheckpointBreach);
            BecomeEnemy("You ran through a UN checkpoint without a UN radio.");
            return;
        }

        Judge(Offence.Shooting, guard && !fighting && _shotFired, guard, UnLine.CeaseFire, UnLine.CeaseFire, "Cease fire! You are shooting near UN soldiers.", now);
        Judge(Offence.Aiming, target, target, UnLine.StopAiming, UnLine.StopAiming, atPost ? "Lower your weapon. No aiming at a UN checkpoint." : "Stop aiming at UN soldiers.", now);
        Judge(Offence.NoRadio, atPost && !fighting && !radio, guard, UnLine.Unauthorized, UnLine.LeaveArea, "You have no UN radio on you. Leave the checkpoint.", now);
        Judge(Offence.Running, ran, guard, UnLine.NoRunning, UnLine.NoRunning, "No running at a UN checkpoint.", now);
        // a wider way out than in, or standing on the edge would warn over and over
        float room = soldier?.Role == UnRoles.Security ? 3f : 10f;
        bool close = guard && !fighting && !_checkpoint.Busy && !_exits.IsWaiting(_me) && distance < (_crowded ? room * 1.3f : room);
        bool crowding = _crowded = CameCloser(guard, now) && close;
        // the patrol came to the player. they say it once and walk on by
        if (close && !crowding && !atPost && _standing == Standing.Neutral && now > _nextPassing)
        {
            _radio.Order(guard, UnLine.BackOff);
            _nextPassing = now + 60f;
        }
        (_wasAt, _wasThen) = (_me.Position, now);
        Judge(Offence.TooClose, crowding, guard, UnLine.BackOff, UnLine.BackOff, "Back off. You are too close to a UN soldier.", now);
        Judge(Offence.Lingering, atPost && radio && (now - _stillSince > 15f || now - _postSince > 60f), guard, UnLine.GoForward, UnLine.GoForward, "Move along. Do not linger at a UN checkpoint.", now);

        bool signals = now < _signal.Until && _signal.Soldier && !_signal.Soldier.IsDead;
        if (signals && !_signal.Shown && Gestures.Faces(_signal.Soldier, _me))
        {
            Gestures.Show(_signal.Soldier, Gestures.Stop);
            _signal.Shown = true;
        }
        Watch(_standing != Standing.Neutral ? null : signals && !_checkpoint.IsChecking(_signal.Soldier) ? _signal.Soldier : crowding ? soldier.Owner : null);
    }

    // without a living guard at the post there is nobody to ask
    private bool NeedsClearance(ExfiltrationPoint exit)
    {
        if (!Plugin.Inspections.Value || _checkpoint.Cleared || _faults.GetValueOrDefault(ExitCheck) >= 3) return false;
        foreach (var zone in _zones.Checkpoints)
            if (zone.Contains(exit.transform.position, 5f, 5f)) return _duties.IsManned(zone) || FindGuard(60f) != null;
        return false;
    }

    // a countdown or a car that is already paid for runs on
    internal bool MayLeave(ExfiltrationPoint exit, Player player)
    {
        if (!exit || !player || player.Pointer != _me.Pointer || exit.Status is EExfiltrationStatus.NotPresent or EExfiltrationStatus.Countdown) return true;
#if TESTING
        if (_stay) return false;
#endif
        if (!_exits.Has(exit) || !NeedsClearance(exit)) return true;
        _heldAt = exit;
        return false;
    }

    private void HoldExit(float now)
    {
        if (!_heldAt) return;
        var exit = _exits.Around(_me);
        bool gone = !exit || exit.Pointer != _heldAt.Pointer;
        if (gone || !NeedsClearance(exit))
        {
            _heldAt = null;
            (_heldFor, _guardLeft) = (0f, float.MaxValue);
            if (!gone) exit.Proceed(_me);
            return;
        }
        if (_standing != Standing.Neutral) return;

        if (now > _nextHeldNote)
        {
            Radio.Show("This exit stays shut until a UN soldier has checked you. Stand still and wait for him.", true);
            _nextHeldNote = now + 20f;
        }
        if (!_checkpoint.Busy) _checkpoint.Begin(FindGuard(50f)?.Owner, now, true);

        // guards that never make it must not cost anyone the raid. one who is on his way does count
        var nearest = FindGuard(float.MaxValue);
        float left = nearest == null ? float.MaxValue : Vector3.Distance(nearest.Player.Position, _me.Position);
        if (left < _guardLeft - 2f) (_guardLeft, _heldFor) = (left, 0f);
        else if (_checkpoint.StandsStill) _heldFor += TickTime;
        if (_heldFor > 90f) _checkpoint.Clear(now, "No UN soldier could get to you. You may pass.");
    }

    private Tracked FindGuard(float reach)
    {
        Tracked best = null;
        foreach (var bot in _bots.Values)
        {
            if (bot.Role != UnRoles.Security || !bot.Owner || bot.Owner.IsDead || bot.Owner.Memory.HaveEnemy) continue;
            float d = Vector3.Distance(bot.Player.Position, _me.Position);
            if (d < reach) (best, reach) = (bot, d);
        }
        return best;
    }

    private void Judge(Offence offence, bool active, Player guard, UnLine line, UnLine again, string text, float now)
    {
        if (_standing != Standing.Neutral) return;
        switch (_warnings.Check(offence, active, now))
        {
            case Warnings.Verdict.Warn:
                _warner = guard;
                Signal(guard, now);
                _radio.Order(guard, line);
                Radio.Show(text, true);
                break;
            case Warnings.Verdict.Repeat:
                _radio.Order(guard, again);
                break;
            case Warnings.Verdict.WarningShot:
                // both hands on the gun this time
                Signal(guard, now, true);
                _airShot = (_signal.Soldier, now + 3.5f, false);
                _radio.Order(guard, UnLine.Warning);
                Radio.Show("Last warning. " + text, true);
                break;
            case Warnings.Verdict.Obeyed:
                // nobody is aimed at or too close any more, so it's up to the one who gave the order
                // unless he only stopped looking because of a fight
                if (now - _distractedAt > 3f) _radio.Order(_warner, UnLine.Compliance);
                break;
            case Warnings.Verdict.Ignored:
                _radio.Order(guard, UnLine.NonCompliance);
                BecomeEnemy("You ignored a UN soldier's warning.");
                break;
        }
    }

    // one round over the player's head, as soon as the barrel points well above everyone
    private void FireInTheAir(float now)
    {
        var (soldier, until, down) = _airShot;
        if (!soldier) return;
        var gun = soldier.IsDead ? null : soldier.GetPlayer.HandsController?.TryCast<Player.FirearmController>();
        if (down || !gun || now > until || soldier.Memory.HaveEnemy)
        {
            if (gun && down) gun.SetTriggerPressed(false);
#if TESTING
            Plugin.Logger.LogInfo($"[test] #{soldier.Id} warning shot {(down ? "fired" : $"not fired, gun {(bool)gun}, barrel {(gun ? gun.WeaponDirection.ToString() : "-")}")}");
#endif
            _airShot = default;
            return;
        }
        var way = _me.Position - soldier.Position;
        way.y = 0f;
        soldier.Steering.LookToPoint(soldier.Position + way.normalized * 5f + Vector3.up * 10f);
        if (gun.WeaponDirection.y < 0.5f) return;
        gun.SetTriggerPressed(true);
        _airShot.Down = true;
    }

    // he stops, turns to the player and raises a fist
    private void Signal(Player guard, float now, bool noHands = false) => _signal = (guard ? guard.AIData?.BotOwner : null, now + 3.5f, noHands);

    // how much of the way between them did the player walk himself. fades, or an old approach would count forever
    private bool CameCloser(Player guard, float now)
    {
        if (_wasThen <= 0f) return false;
        float step = guard ? Vector3.Distance(_wasAt, guard.Position) - Vector3.Distance(_me.Position, guard.Position) : -6f;
        _cameCloser = Mathf.Clamp(_cameCloser + step - 0.1f * (now - _wasThen), 0f, 6f);
        return _cameCloser > 1.5f;
    }

    // the patrol stops and one soldier faces the player until there is room again
    private void Watch(BotOwner soldier)
    {
        if (_stopped && _stopped != soldier)
        {
            if (!_stopped.IsDead) _stopped.Steering?.LookToMovingDirection();
            foreach (var other in SquadOf(_stopped)) other.PatrollingData?.Unpause();
            _stopped = null;
        }
        if (!soldier || soldier.IsDead || soldier.Memory.HaveEnemy) return;
        bool first = !_stopped;
        _stopped = soldier;
        foreach (var other in SquadOf(soldier))
        {
            if (first) other.PatrollingData?.Pause();
            // followers dont look at their own patrol state
            if (other.BotFollower.HaveBoss) other.BotFollower.PatrolDataFollower?.StopFor(1f);
            other.StopMove();
            // the leader's patrol code unpauses itself, his legs dont
            other.Mover.MovementPause(1f, false);
        }
        if (_airShot.Soldier != soldier) soldier.Steering.LookToPoint(Chest(_me));
    }

    private IEnumerable<BotOwner> SquadOf(BotOwner soldier)
    {
        if (soldier.BotsGroup == null) yield break;
        var squad = soldier.BotsGroup.Pointer;
        foreach (var bot in _bots.Values)
            if (bot.Squad == squad && bot.Owner && !bot.Owner.IsDead) yield return bot.Owner;
    }

    // a soldier behind a wall sees nothing
    private Tracked FindNearest(float reach, out float distance)
    {
        Tracked best = null;
        distance = reach;
        foreach (var bot in _bots.Values)
        {
            if (bot.Role == UnRoles.Qrf || !UnRoles.Contains(bot.Role)) continue;
            float d = Vector3.Distance(bot.Player.Position, _me.Position);
            if (d >= distance || Physics.Linecast(Chest(bot.Player), Chest(_me), LayersThatHide)) continue;
            best = bot;
            distance = d;
        }
        return best;
    }

    private Player AimedAt(float reach)
    {
        foreach (var bot in _bots.Values)
        {
            if (!UnRoles.Contains(bot.Role) || !bot.Player) continue;
            var way = Chest(bot.Player) - Chest(_me);
            if (way.sqrMagnitude < reach * reach && Vector3.Angle(_me.LookDirection, way) < 6f && CanSee(bot.Player, _me)) return bot.Player;
        }
        return null;
    }

    internal static bool CanSee(Player from, Player to) => from && to && !Physics.Linecast(Chest(from), Chest(to), LayersThatHide);

    private static readonly int LayersThatHide = LayerMask.GetMask("HighPolyCollider", "Terrain");
    private static Vector3 Chest(Player player) => player.Position + Vector3.up * 1.3f;
    private bool IsMe(IPlayer player) => player != null && player.Pointer == _me.Pointer;
}
