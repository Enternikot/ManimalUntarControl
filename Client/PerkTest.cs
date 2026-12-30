#if TESTING
using System.Linq;
using EFT;
using EFT.HealthSystem;
using EFT.Interactive;
using EFT.InventoryLogic;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace UntarControl.Client;

// perks none | perks id,id | perks fall 8 | perks skill | perks watch 20
internal sealed partial class UnPlayer
{
    private float _perkUntil, _perkNext;
    private Vector3 _perkAt;

    private static WorldInteractiveObject Door(string id) => Resources.FindObjectsOfTypeAll<WorldInteractiveObject>().FirstOrDefault(o => o && o.gameObject.scene.IsValid() && o.Id == id);

    private void PerkTest(string[] a)
    {
        var perks = _me.Profile.Perks;
        switch (a.Length > 1 ? a[1] : "")
        {
            case "fall": Log($"fall from {a[2]} m: {_me.ActiveHealthController.HandleFall(float.Parse(a[2])):0.00}"); return;
            case "watch": _perkUntil = Time.time + float.Parse(a[2]); _perkNext = 0; return;
            case "skill":
                float before = _me.Skills.Search.Current;
                for (int i = 0; i < 3; i++) _me.Skills.SearchAction.Complete(0.1f);
                Log($"search skill {before:0.000} -> {_me.Skills.Search.Current:0.000}, gained {_me.Skills.Search.Current - before:0.0000}");
                return;
            case "luck": RaidPerks.Luck = float.Parse(a[2]); Log($"luck {RaidPerks.Luck}"); return;
            case "do": PerkTicker.Raid.Happened(a[2]); return;
            case "phantom":
                foreach (var c in PerkData.Get().Phantoms.Categories)
                    foreach (var s in c.Entries.Where(e => e.Bank.EndsWith(a[2]))) PerkTicker.Raid.Phantoms.Play(s);
                return;
            case "episode": PerkTicker.Raid.Phantoms.Begin(Time.time); return;
            case "bleed": _me.ActiveHealthController.DoBleed(a.Length > 2, EBodyPart.LeftArm); return;
            case "effects":
                Log("effects: " + string.Join(", ", _me.ActiveHealthController.GetAllEffects().ToArray().Select(e => IL2CPP.il2cpp_class_get_name_(IL2CPP.il2cpp_object_get_class(e.Pointer)) + "/" + e.BodyPart + " " + e.TimeLeft.ToString("0"))));
                return;
            case "hp":
                Log("hp " + string.Join(" ", new[] { EBodyPart.Head, EBodyPart.Chest, EBodyPart.Stomach, EBodyPart.LeftArm, EBodyPart.RightArm, EBodyPart.LeftLeg, EBodyPart.RightLeg }.Select(p => $"{p} {_me.ActiveHealthController.GetBodyPartHealth(p).Current:0.00}")));
                return;
            case "pistol":
                _me.SetInHands(_me.Inventory.Equipment.GetSlot(EquipmentSlot.Holster).ContainedItem.Cast<Weapon>(), null);
                return;
            case "slow":
                // as if this weapon had no fast reload
                _me.HandsController.Item.Cast<Weapon>().GetTemplate<WeaponTemplate>().isFastReload = a[2] == "off";
                return;
            case "reload":
                // what the reload key does
                var reloaded = _me.HandsController.Item.Cast<Weapon>();
                var keys = _me.GetComponent<GamePlayerOwner>().HandsInputTranslator.Cast<FirearmHandsInputTranslator>();
                string old = reloaded.GetCurrentMagazine()?.Id;
                Log($"{reloaded.ShortName.Localized()} fast {reloaded.CanReloadFast} magazine {old} reloading {keys.ReloadExternalMagazine(reloaded, false)}");
                return;
            case "mags":
                Log($"in the gun {_me.HandsController.Item.Cast<Weapon>().GetCurrentMagazine()?.Id}, on me {string.Join(" ", _me.Inventory.Equipment.GetAllItems().ToArray().Where(i => i.TryCast<Magazine>() != null).Select(i => i.Id))}");
                return;
            case "jam":
                var gun = _me.HandsController.Item.Cast<Weapon>();
                gun.MalfState.ChangeStateSilent(Weapon.EMalfunctionState.Jam);
                Log($"jammed, known {gun.MalfState.IsKnownMalfType(_me.RaidId)}");
                return;
            case "gun":
                var held = _me.HandsController.Item.Cast<Weapon>();
                Log($"gun state {held.MalfState.State} known {held.MalfState.IsKnownMalfType(_me.RaidId)} magazine {held.GetCurrentMagazine()?.Count} mode {held.SelectedFireMode}");
                return;
            case "weight":
                var body = _me.Physical;
                Log($"weight limits base {body.BaseOverweightLimits} walk {body.WalkOverweightLimits} sprint {body.SprintOverweightLimits} speed {body.WalkSpeedOverweightLimits}");
                return;
            case "locks":
                foreach (var t in Resources.FindObjectsOfTypeAll<EFT.GameTriggers.TriggerBallistic>())
                    if (t && t.gameObject.scene.IsValid()) Log($"lock {t.name}/{t.transform.parent?.name} {t.GetIl2CppType().Name} id {t._triggerId} once {t._once} done {t._isDone} knife {t._canBreakByKnife} least {t._damageThreshold} at {t.transform.position}");
                foreach (var p in Padlocks.Find(_raid.World))
                {
                    var o = Door(p.Key);
                    Log(!o ? $"padlocked {p.Key} nothing" : $"padlocked {p.Key} {o.GetIl2CppType().Name} {o.DoorState} key {o.KeyId} by {p.Value.name} of {p.Value.transform.parent?.name} at {p.Value.transform.position}");
                }
                return;
            case "goloot":
                foreach (var loot in Resources.FindObjectsOfTypeAll<LootItem>().Where(l => l && l.gameObject.scene.IsValid() && l.gameObject.activeInHierarchy && l.Item != null && l.Item.CalculateCellSize() is { X: 1, Y: 1 })
                    .OrderBy(l => Vector3.Distance(l.transform.position, _me.Position)).Skip(a.Length > 2 ? int.Parse(a[2]) : 0).Take(1).ToArray())
                {
                    Go(Stand(loot.transform.position));
                    Face(loot.transform.position);
                    Log($"loot {loot.Item.StringTemplateId} at {loot.transform.position}");
                }
                return;
            case "golock":
                var target = Door(a[2]);
                var spot = Padlocks.Find(_raid.World)[a[2]].transform.position;
                Go(Stand(spot));
                Face(spot);
                Log($"at {target.name}, {target.DoorState}");
                return;
            case "offers":
                // perks offers <id> [name]: what the game shows there, with a name it is taken
                var thing = Door(a[2]);
                var state = InteractionContextHelper.GetAvailableActions(_me.GetComponent<GamePlayerOwner>(), thing.Cast<IInteractive>());
                Log($"{thing.name} {thing.DoorState} {Vector3.Distance(thing.transform.position, _me.Position):0.0}m offers {(state?.Actions == null ? "nothing" : string.Join(", ", state.Actions.ToArray().Select(o => o.Name)))}, me {_me.CurrentStateName}");
                if (a.Length > 3) state.Actions.ToArray().First(o => o.Name.Contains(a[3])).Action.Invoke();
                return;
            case "torch":
                foreach (var s in Resources.FindObjectsOfTypeAll<Switch>())
                {
                    if (!s || !s.gameObject.scene.IsValid() || string.IsNullOrEmpty(s.KeyId) || !s.transform.parent || !s.transform.parent.Find("RezakVFX")) continue;
                    var set = s.transform.parent.parent;
                    Log($"torch {s.Id} {s.DoorState} key {s.KeyId} at {s.transform.position} of {set?.name}, doors {string.Join(" ", set.GetComponentsInChildren<Door>(true).Select(d => $"{d.Id} {d.DoorState} operable {d.Operatable} angle {d.CurrentAngle:0}"))}");
                    if (a.Length > 2 && s.Id == a[2]) { Go(Stand(s.transform.position)); Face(s.transform.position); }
                }
                return;
            case "side":
                // perks side <id>: stand on either side of the door and see what it offers
                var leaf = Door(a[2]).Cast<Door>();
                var hang = Padlocks.Find(_raid.World)[a[2]].transform.position;
                foreach (float to in new[] { -1f, 1f })
                {
                    var way = leaf.transform.right * to;
                    Go(new Vector3(hang.x, leaf.transform.position.y + 0.05f, hang.z) + new Vector3(way.x, 0f, way.z).normalized * 0.8f);
                    var got = InteractionContextHelper.GetAvailableActions(_me.GetComponent<GamePlayerOwner>(), leaf.Cast<IInteractive>());
                    Log($"side {to}: lock at {leaf.transform.InverseTransformPoint(hang).x:0.000}, me at {leaf.transform.InverseTransformPoint(_me.Position).x:0.00}: {(got?.Actions == null ? "nothing" : string.Join(", ", got.Actions.ToArray().Select(o => o.Name)))}");
                }
                return;
            case "none": perks.ReplacePerks(Ids()); break;
            case "": break;
            default: perks.ReplacePerks(Ids(a[1].Split(','))); break;
        }
        Log($"perks {perks._activePersonalPerks.Count}: bleed {perks.BleedingChanceMultiplier} run {perks.RunSpeedMultiplier} fracture {perks.FractureChanceMultiplier} fall {perks.FallDamageMultiplier} energy {perks.EnergyDrainMultiplier} water {perks.HydrationDrainMultiplier} legs use {perks.StaminaConsumptionMultiplier} legs {perks.StaminaCapacityOffset} arms {perks.HandsStaminaCapacityOffset} search {perks.GetSkillExperienceMultiplier(ESkillId.Search)} therapist {perks.GetTraderPriceMultiplier("54cb57776803fa99248b456e", EFT.SeasonalPerks.EPerkTradeAction.Buy)}");
        var h = _me.ActiveHealthController;
        Log($"body: energy rate {h.EffectiveEnergyRate:0.000} water rate {h.EffectiveHydrationRate:0.000} legs {_me.Physical.Stamina.TotalCapacity.Value:0.0} arms {_me.Physical.HandsStamina.TotalCapacity.Value:0.0}");
    }

    private static Vector3 Stand(Vector3 by) =>
        Enumerable.Range(0, 24).Select(i => by + Quaternion.Euler(0f, i * 15f, 0f) * Vector3.forward * 1f)
            .Where(q => UnityEngine.AI.NavMesh.SamplePosition(q + Vector3.down, out var h, 1.2f, -1) && !Physics.Linecast(h.position + Vector3.up * 1.4f, by + (h.position + Vector3.up * 1.4f - by).normalized * 0.25f, 1 << 12 | 1 << 11))
            .Select(q => { UnityEngine.AI.NavMesh.SamplePosition(q + Vector3.down, out var h, 1.2f, -1); return h.position; }).DefaultIfEmpty(by).First();

    private void Face(Vector3 at)
    {
        var look = at - (_me.Position + Vector3.up * 1.5f);
        _me.Rotation = new Vector2(Mathf.Atan2(look.x, look.z) * Mathf.Rad2Deg, -Mathf.Atan2(look.y, new Vector2(look.x, look.z).magnitude) * Mathf.Rad2Deg);
    }

    private static Il2CppSystem.Collections.Generic.IReadOnlyCollection<MongoID> Ids(params string[] ids)
    {
        var list = new Il2CppSystem.Collections.Generic.List<MongoID>();
        foreach (string id in ids) list.Add(new MongoID(id));
        return list.Cast<Il2CppSystem.Collections.Generic.IReadOnlyCollection<MongoID>>();
    }

    private void PerkWatch(float now)
    {
        if (now > _perkUntil || now < _perkNext) return;
        var at = _me.Position;
        float speed = _perkNext > 0 ? Vector3.Distance(at, _perkAt) / (now - _perkNext + 1f) : 0;
        _perkNext = now + 1f; _perkAt = at;
        var h = _me.HealthController;
        Log($"t {now:0.0} speed {speed:0.00} sprint {_me.IsSprintEnabled} legs {_me.Physical.Stamina.Current:0.0} energy {h.Energy.Current:0.000} water {h.Hydration.Current:0.000}");
    }
}
#endif
