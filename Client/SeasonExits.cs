using System;
using System.Collections.Generic;
using System.Reflection;
using CommonAssets.Scripts.Game;
using EFT;
using EFT.Interactive;
using HarmonyLib;
using JsonType;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using SPTushonka.Reflection.Patching;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UntarControl.Client;

// seven ways out that live added for the season. this client's maps don't have them, so they are put where live has them.
// only a season character's map lists them, nobody else gets one
internal sealed class SeasonExitsPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ExfiltrationController), nameof(ExfiltrationController.InitAllExfiltrationPoints));

    [PatchPostfix]
    private static void Postfix(ExfiltrationController __instance, Il2CppReferenceArray<BackendExitTriggerSettings> __1) =>
        Plugin.Try("season exits", () => Add(__instance, __1));

    private static void Add(ExfiltrationController controller, Il2CppReferenceArray<BackendExitTriggerSettings> listed)
    {
        var known = controller.ExfiltrationPoints;
        if (listed == null || known == null || known.Length == 0) return;

        var points = new List<ExfiltrationPoint>(known);
        foreach (var spot in MapZones.AllExits())
        {
            if (points.Exists(p => p && p.Settings?.Name == spot.Id)) continue;
            foreach (var settings in listed)
            {
                if (settings == null || settings.Name != spot.Id) continue;
                points.Add(Build(spot, settings, known[0].gameObject.scene));
                break;
            }
        }
        if (points.Count == known.Length) return;
        controller.ExfiltrationPoints = new Il2CppReferenceArray<ExfiltrationPoint>(points.ToArray());
        Plugin.Logger.LogInfo($"{points.Count - known.Length} season exits added.");
    }

    private static ExfiltrationPoint Build(Zone spot, BackendExitTriggerSettings settings, Scene map)
    {
        var place = new GameObject(spot.Id);
        // it goes when the map goes
        SceneManager.MoveGameObjectToScene(place, map);
        place.SetActive(false);
        place.transform.SetPositionAndRotation(ToVector(spot.Center), Quaternion.LookRotation(ToVector(spot.Forward), ToVector(spot.Up)));
        var box = place.AddComponent<BoxCollider>();
        box.isTrigger = true;
        box.size = ToVector(spot.Half) * 2f;

        var point = place.AddComponent<ExfiltrationPoint>();
        point.Settings ??= new ExitTriggerSettings();
        point.Settings.Name = spot.Id;
        place.SetActive(true);
        point.LoadSettings(MongoID.Generate(), settings, true);
        return point;
    }

    private static Vector3 ToVector(float[] v) => new(v[0], v[1], v[2]);
}
