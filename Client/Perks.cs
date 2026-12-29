using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using EFT;
using EFT.HealthSystem;
using EFT.InventoryLogic;
using Il2CppInterop.Runtime;
using UnityEngine;
using Random = UnityEngine.Random;

namespace UntarControl.Client;

public sealed class PerkTrigger
{
    public string Perk { get; set; }
    public string[] Actions { get; set; }
    public float Chance { get; set; }
    public string[] Effects { get; set; }
    public string[] Include { get; set; }
    public string[] Exclude { get; set; }
    public string[] Phrases { get; set; }
}

public sealed class PerkData
{
    public PerkTrigger[] Triggers { get; set; }
    public PhantomData Phantoms { get; set; }

    private static PerkData _loaded;

    internal static PerkData Get()
    {
        if (_loaded != null) return _loaded;
        using var stream = typeof(PerkData).Assembly.GetManifestResourceStream("perks.json");
        return _loaded = JsonSerializer.Deserialize<PerkData>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
    }
}

// modifiers this client lists but has no code for
internal static class Perk
{
    internal const string LooseTongue = "6ace43460ccbdf9a30010857", Schizo = "6ace3ece69ee666558048e51", ShakyAim = "6ac032680362b792d409e34d",
        Coagulopathy = "6abe354ab9c8e746a10e3816", ThreeFingered = "6abff35e2fbf92ee0b0e5da0", TapRackRoll = "6ac02be7be64ac9f53035556",
        Heavyweight = "6abe333493a068fa5608a316", FriendsExtract = "6ac2ca8562fbcb5a1f060a7c", NoScavRuns = "6acf704f83a32465a9090a80",
        Lockpicker = "6ad9c731ed908ed04708dddd", PeacekeeperInsurance = "6ae1c2eb0fc988b86c0100b0";

    internal static HashSet<string> Of(Profile profile)
    {
        var ids = new HashSet<string>();
        var known = profile?.Perks?._activePersonalPerks;
        if (known == null) return ids;
        foreach (var perk in known) ids.Add(perk.Id.ToString());
        return ids;
    }

    internal static bool Has(Profile profile, string id) => Of(profile).Contains(id);
}

internal sealed class RaidPerks : IDisposable
{
    private const string Weapons = "5422acb9af1c889c16000029", Meds = "543be5664bdc2dd4348b4569", Food = "543be6674bdc2df1348b4569";
    private const float TickTime = 0.1f, AimTime = 3f, AimEffect = 5f, JamMagazine = 0.15f;

    private readonly Player _me;
    private readonly ActiveHealthController _health;
    private readonly PerkTrigger[] _triggers;
    private readonly Phantoms _phantoms;
    private readonly Il2CppSystem.Action<IHealthEffect> _onEffect;
    private readonly List<EBodyPart> _bleeding = [];
    private HashSet<string> _active = [];
    private float _nextTick, _nextCheck, _spawnedAt = Time.time + 4f, _aimedFor, _nextBush;
    private Item _held;
    private Weapon.EFireMode _mode;
    private bool _jammed;
    private EPlayerState _state;

    internal bool Has(string perk) => _active.Contains(perk);
    internal Player Me => _me;
#if TESTING
    internal Phantoms Phantoms => _phantoms;
#endif

#if TESTING
    internal static float Luck;
#endif

    internal RaidPerks(Player me)
    {
        _me = me;
        _health = me.ActiveHealthController;
        _triggers = PerkData.Get().Triggers;
        _phantoms = new Phantoms(me, PerkData.Get().Phantoms);
        Refresh();
        _onEffect = new Action<IHealthEffect>(OnEffect);
        _health?.add_EffectStartedEvent(_onEffect);
    }

    public void Dispose()
    {
        if (_me && _health != null) _health.remove_EffectStartedEvent(_onEffect);

    }

    private void Refresh()
    {
        bool heavy = Has(Perk.Heavyweight);
        _active = Perk.Of(_me.Profile);
        if (heavy != Has(Perk.Heavyweight)) _me.Physical.OnWeightLimitsUpdated();
    }

    internal void Tick()
    {
        float now = Time.time;
        if (now < _nextTick) return;
        float passed = Mathf.Min(now - _nextTick + TickTime, 1f);
        _nextTick = now + TickTime;
        if (now > _nextCheck) { _nextCheck = now + 2f; Refresh(); }
        if (!_health.IsAlive) return;

        if (_spawnedAt > 0 && now > _spawnedAt) { _spawnedAt = 0; Happened("spawned"); }
        WatchHands();
        WatchMoves(now);
        WatchAim(passed);
        // off the game's own stack, it's still busy with the bleeding when it tells
        foreach (var part in _bleeding) _health.DoBleed(true, part);
        _bleeding.Clear();
        if (Has(Perk.Schizo)) _phantoms.Tick(now);
    }

    private void WatchHands()
    {
        var item = _me.HandsController ? _me.HandsController.Item : null;
        var weapon = item?.TryCast<Weapon>();
        if (item?.Pointer != _held?.Pointer)
        {
            bool first = _held == null;
            _held = item;
            _jammed = weapon != null && Jam(weapon);
            if (weapon != null) _mode = weapon.SelectedFireMode;
            if (item == null || first) return;
            if (weapon != null) Happened("weapon_equipped");
            else if (Is(item, Meds)) Happened("medicine_use_started", item);
            else if (Is(item, Food)) Happened("food_drink_use_started", item);
            return;
        }
        if (weapon == null) return;

        if (weapon.SelectedFireMode != _mode) { _mode = weapon.SelectedFireMode; Happened("fire_mode_changed"); }
        bool jammed = Jam(weapon);
        if (jammed && !_jammed)
        {
            Happened("weapon_malfunction");
            if (Has(Perk.TapRackRoll))
            {
                weapon.MalfState.AddPlayerWhoKnowMalfunction(_me.RaidId, false);
                weapon.MalfState.AddPlayerWhoKnowMalfType(_me.RaidId);
            }
        }
        _jammed = jammed;
    }

    private static bool Jam(Weapon weapon) => weapon.MalfState is { } state && state.State != Weapon.EMalfunctionState.None;

    private void WatchMoves(float now)
    {
        var state = _me.CurrentStateName;
        if (state != _state)
        {
            _state = state;
            if (state == EPlayerState.Plant) Happened("quest_item_plant_started");
            else if (state is EPlayerState.DoorInteraction or EPlayerState.Loot or EPlayerState.Pickup or EPlayerState.Open or EPlayerState.Close or EPlayerState.Unlock or EPlayerState.BreachDoor)
                Happened("world_interaction");
        }
        if (now < _nextBush || !_me.MovementContext.IsInBushZone || _me.Velocity.sqrMagnitude < 0.25f) return;
        // live doesn't say how often it asks. twice a second is a line every eight minutes in the bushes
        _nextBush = now + 0.5f;
        Happened("moving_in_bush");
    }

    private void WatchAim(float passed)
    {
        bool aiming = Has(Perk.ShakyAim) && _me.HandsController?.TryCast<Player.FirearmController>()?.IsAiming == true;
        _aimedFor = aiming ? _aimedFor + passed : 0f;
        if (_aimedFor < AimTime) return;
        _aimedFor = 0f;
        _health.ApplyPerkTremor(AimEffect);
        _health.ApplyPerkPain(AimEffect);
        _health.ApplyPerkTunnelVision(AimEffect);
    }

    private void OnEffect(IHealthEffect effect)
    {
        try
        {
            string name = IL2CPP.il2cpp_class_get_name_(IL2CPP.il2cpp_object_get_class(effect.Pointer));
            if (name == "LightBleeding" && Has(Perk.Coagulopathy)) _bleeding.Add(effect.BodyPart);
            Happened("health_effect_added", null, name);
        }
        catch (Exception e) { Plugin.Logger.LogError($"Health effect check failed: {e}"); }
    }

    internal void Hit(Player victim)
    {
        bool mine = victim.LastAggressor?.Pointer == _me.Pointer;
        bool taken = victim.Pointer == _me.Pointer;
        if (!mine && !taken) return;
        bool bounced = victim.LastDamageInfo?.DeflectedBy?.HasValue == true;
        if (bounced) Happened(taken ? "ricochet_taken" : "ricochet_dealt");
        else if (!taken) Happened("damage_dealt");
    }

    // true when the magazine slips
    internal bool Drops() => Has(Perk.ThreeFingered) && Random.value < Chance(JamMagazine);

    internal void Happened(string action, Item item = null, string effect = null)
    {
        foreach (var trigger in _triggers)
        {
            if (!Has(trigger.Perk) || !trigger.Actions.Contains(action)) continue;
            if (trigger.Effects != null && !trigger.Effects.Contains(effect)) continue;
            if (trigger.Include != null && (item == null || !trigger.Include.Any(i => Is(item, i)))) continue;
            if (trigger.Exclude != null && item != null && trigger.Exclude.Any(i => Is(item, i))) continue;
            if (Random.value >= Chance(trigger.Chance)) continue;
#if TESTING
            Plugin.Logger.LogInfo($"[test] perk {trigger.Perk[^4..]} by {action} {effect}{item?.StringTemplateId}");
#endif
            if (trigger.Phrases != null) Speak(trigger.Phrases);
            else Tell(trigger.Perk);
        }
    }

    private static float Chance(float chance) =>
#if TESTING
        Mathf.Max(chance, Luck);
#else
        chance;
#endif

    private static bool Is(Item item, string id) => item.StringTemplateId == id || item.Template.IsChildOf(new MongoID(id));

    private void Tell(string perk)
    {
        var ids = new Il2CppSystem.Collections.Generic.List<MongoID>();
        ids.Add(new MongoID(perk));
        _me.ProcessTriggeredPerkNotifications(ids);
    }

    // out loud, so bots hear it as well. not every voice has every line, so go on to the next one
    private void Speak(string[] phrases)
    {
        var speaker = _me.Speaker;
        if (speaker == null || speaker.Speaking || speaker.IsBlocked) return;
        foreach (string name in phrases.OrderBy(_ => Random.value))
        {
            if (!Enum.TryParse(name, out EPhraseTrigger line) || speaker.PhrasesBanks?.ContainsKey(line) == false) continue;
            _me.Say(line, true);
            if (!speaker.Speaking) continue;
#if TESTING
            Plugin.Logger.LogInfo($"[test] I say {name}: {speaker.Clip?.Clip?.name}");
#endif
            return;
        }
    }
}

public sealed class PerkTicker(IntPtr pointer) : MonoBehaviour(pointer)
{
    internal static RaidPerks Raid { get; private set; }

    internal static void Attach(GameWorld world)
    {
        Stop();
        var me = world.MainPlayer;
        if (!me || me.Side == EPlayerSide.Savage || me.ActiveHealthController == null) return;
#if !TESTING
        if (Perk.Of(me.Profile).Count == 0) return;
#endif
        Raid = new RaidPerks(me);
        world.gameObject.AddComponent<PerkTicker>();
    }

    private static void Stop()
    {
        var raid = Raid;
        Raid = null;
        if (raid != null) Plugin.Try("leaving the raid's modifiers", raid.Dispose);
    }

    private void Update()
    {
        if (Raid == null) return;
        try { Raid.Tick(); }
        catch (Exception e)
        {
            Plugin.Logger.LogError($"Season modifiers stopped for this raid: {e}");
            Stop();
        }
    }

    private void OnDestroy() => Stop();
}
