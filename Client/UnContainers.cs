using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;
using EFT.Interactive;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using SPTushonka.Reflection.Patching;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UntarControl.Client;

public class Paint
{
    public int Size { get; set; }
    public Dictionary<string, float> Floats { get; set; }
    public Dictionary<string, float[]> Colors { get; set; }
}

public sealed class Stencil
{
    public bool OnLid { get; set; }
    public float[] Points { get; set; }
    public float[] Normals { get; set; }
    public float[] Tangents { get; set; }
    public float[] Uv { get; set; }
    public int[] Triangles { get; set; }
}

public sealed class ContainerType : Paint
{
    public string Template { get; set; }
    public string Twin { get; set; }
    public string Lid { get; set; }
    public Stencil Stencil { get; set; }
}

public sealed class ContainerFile
{
    public Dictionary<string, ContainerType> Types { get; set; }
    public Paint Stencil { get; set; }
    // id, type, position, rotation
    public Dictionary<string, JsonElement[][]> Maps { get; set; }
    public Dictionary<string, HashSet<string>> Hidden { get; set; }
}

// the UN containers on live are ordinary ones with other paint, down to the last vertex.
// so an ordinary one from the same map is copied to each of live's spots and repainted.
// the backport puts its own objects in just before, some of the ones copied are its
internal sealed class UnContainersPatch : ModulePatch
{
    private const string Name = "UN_";
    private static readonly Dictionary<string, Material> _painted = [];
    private static readonly Dictionary<string, Mesh> _stencils = [];

    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(LevelSettings), nameof(LevelSettings.OnPostLoadingScene));

    [PatchPrefix, HarmonyPriority(Priority.Last)]
    private static void Prefix() => Plugin.Try("UN containers", Place);

    internal static bool IsOurs(LootableContainer box) => box.transform.parent && box.transform.parent.name.StartsWith(Name, StringComparison.Ordinal);

    private static void Place()
    {
        if (!SeasonRaid.Is(out string map)) return;
        ContainerFile file;
        using (var stream = typeof(UnContainersPatch).Assembly.GetManifestResourceStream("containers.json"))
            file = JsonSerializer.Deserialize<ContainerFile>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (!file.Maps.TryGetValue(map, out var spots)) return;

        LocationScene home = null;
        var known = new List<LootableContainer>();
        foreach (var scene in LocationScene.LoadedScenes)
        {
            if (!scene || scene.LootableContainers == null || scene.LootableContainers.Length == 0) continue;
            if (home == null || scene.LootableContainers.Length > home.LootableContainers.Length) home = scene;
            known.AddRange(scene.LootableContainers);
        }
        if (home == null) return;
        if (file.Hidden.TryGetValue(map, out var hidden)) Clear(known, hidden);

        // built switched off, so nothing on them wakes up before it is set
        var parent = new GameObject("UN containers");
        SceneManager.MoveGameObjectToScene(parent, home.gameObject.scene);
        parent.SetActive(false);

        var models = new Dictionary<string, LootableContainer>();
        var built = new List<LootableContainer>();
        foreach (var spot in spots)
        {
            string kind = spot[1].GetString();
            if (!models.TryGetValue(kind, out var model))
            {
                models[kind] = model = FindModel(known, file.Types[kind]);
                if (!model) Plugin.Logger.LogWarning($"No {file.Types[kind].Lid} on this map to copy, its UN containers are left out.");
            }
            if (model) built.Add(Copy(model, spot, kind, file, parent.transform));
        }
        Register(home, built);
        parent.SetActive(true);
        Plugin.Logger.LogInfo($"{built.Count} UN containers placed.");
    }

    // live takes some ordinary ones out for the season. the server leaves them off its list and the game removes those,
    // but only what they name themselves, and a few name nothing
    private static void Clear(List<LootableContainer> known, HashSet<string> hidden)
    {
        foreach (var box in known)
        {
            if (!box || !box.transform.parent || !hidden.Contains(box.Id)) continue;
            if (box.GameObjectsToDestroy != null && box.GameObjectsToDestroy.Count > 0) continue;
            box.GameObjectsToDestroy = new Il2CppSystem.Collections.Generic.List<GameObject>();
            box.GameObjectsToDestroy.Add(box.transform.parent.gameObject);
        }
    }

    private static LootableContainer FindModel(List<LootableContainer> known, ContainerType type)
    {
        LootableContainer same = null;
        foreach (var container in known)
        {
            if (!container || !container.transform.parent || !container.name.StartsWith(type.Lid, StringComparison.Ordinal)) continue;
            if (container.Template == type.Twin) return container;
            same ??= container;
        }
        return same;
    }

    private static LootableContainer Copy(LootableContainer model, JsonElement[] spot, string kind, ContainerFile file, Transform parent)
    {
        var type = file.Types[kind];
        var body = UnityEngine.Object.Instantiate(model.transform.parent.gameObject, parent);
        body.name = Name + kind;
        body.SetActive(true);
        float At(int i) => spot[i].GetSingle();
        body.transform.SetPositionAndRotation(new Vector3(At(2), At(3), At(4)), new Quaternion(At(5), At(6), At(7), At(8)));
        body.transform.localScale = Vector3.one;

        var box = body.GetComponentInChildren<LootableContainer>(true);
        box.gameObject.SetActive(true);
        box.enabled = true;
        box.Id = spot[0].GetString();
        box.Template = type.Template;
        box.KeyId = string.Empty;
        box._doorState = EDoorState.Shut;
        box.TriggersMap = new Il2CppReferenceArray<WorldInteractiveObject.TriggerOnStatePair>(0);
        box.LootableContainersGroupId = string.Empty;
        // the ones a raid doesn't pick are gone altogether, as on live
        box.GameObjectsToDestroy = new Il2CppSystem.Collections.Generic.List<GameObject>();
        box.GameObjectsToDestroy.Add(body);

        Repaint(body, kind, type);
        if (type.Stencil != null) AddStencil(type.Stencil.OnLid ? box.transform : body.transform, kind, type.Stencil, file.Stencil);
        return box;
    }

    private static void Repaint(GameObject body, string kind, ContainerType type)
    {
        foreach (var renderer in body.GetComponentsInChildren<MeshRenderer>(true))
        {
            if (renderer.name.Contains("SHADOW")) continue;
            if (!_painted.TryGetValue(kind, out var material) || !material)
                _painted[kind] = material = Mix(new Material(renderer.sharedMaterial), kind, type);
            renderer.sharedMaterial = material;
        }
    }

    private static void AddStencil(Transform on, string kind, Stencil stencil, Paint paint)
    {
        if (!_painted.TryGetValue("stencil", out var material) || !material)
        {
            var shader = Shader.Find("Decal/Ultra Deferred Decal Of God 3000");
            if (!shader) return;
            _painted["stencil"] = material = Mix(new Material(shader) { renderQueue = 2410 }, "stencil", paint);
        }
        if (!_stencils.TryGetValue(kind, out var mesh) || !mesh)
        {
            _stencils[kind] = mesh = new Mesh { name = "UN stencil " + kind, hideFlags = HideFlags.DontUnloadUnusedAsset };
            mesh.vertices = Pack(stencil.Points, 3, (v, i) => new Vector3(v[i], v[i + 1], v[i + 2]));
            mesh.normals = Pack(stencil.Normals, 3, (v, i) => new Vector3(v[i], v[i + 1], v[i + 2]));
            mesh.tangents = Pack(stencil.Tangents, 4, (v, i) => new Vector4(v[i], v[i + 1], v[i + 2], v[i + 3]));
            mesh.uv = Pack(stencil.Uv, 2, (v, i) => new Vector2(v[i], v[i + 1]));
            mesh.triangles = stencil.Triangles;
            mesh.RecalculateBounds();
        }
        var piece = new GameObject("UN_stencil");
        piece.transform.SetParent(on, false);
        piece.AddComponent<MeshFilter>().sharedMesh = mesh;
        var renderer = piece.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
    }

    private static Material Mix(Material material, string name, Paint paint)
    {
        material.name = "UN " + name;
        // lives as long as the game does, the next raid uses it again
        material.hideFlags = HideFlags.DontUnloadUnusedAsset;
        string file = Path.Combine(Path.GetDirectoryName(typeof(UnContainersPatch).Assembly.Location), "paint", name + ".dxt5");
        var texture = new Texture2D(paint.Size, paint.Size, TextureFormat.DXT5, true, false) { name = material.name, hideFlags = HideFlags.DontUnloadUnusedAsset };
        texture.LoadRawTextureDataImplArray(File.ReadAllBytes(file));
        texture.Apply(false, true);
        material.SetTexture("_MainTex", texture);
        foreach (var (key, value) in paint.Floats) material.SetFloat(key, value);
        foreach (var (key, value) in paint.Colors) material.SetColor(key, new Color(value[0], value[1], value[2], value[3]));
        return material;
    }

    // the game asks the scenes' own lists for containers, never the scene itself
    private static void Register(LocationScene home, List<LootableContainer> built)
    {
        var boxes = new List<LootableContainer>(home.LootableContainers);
        boxes.AddRange(built);
        home.LootableContainers = new Il2CppReferenceArray<LootableContainer>(boxes.ToArray());
        home._typeToContainer[Il2CppType.Of<LootableContainer>()] = home.LootableContainers.Cast<Il2CppSystem.Array>();

        var things = new List<WorldInteractiveObject>(home.WorldInteractiveObjects ?? new Il2CppReferenceArray<WorldInteractiveObject>(0));
        things.AddRange(built);
        home.WorldInteractiveObjects = new Il2CppReferenceArray<WorldInteractiveObject>(things.ToArray());
        home._typeToContainer[Il2CppType.Of<WorldInteractiveObject>()] = home.WorldInteractiveObjects.Cast<Il2CppSystem.Array>();
    }

    private static T[] Pack<T>(float[] values, int step, Func<float[], int, T> make)
    {
        var packed = new T[values.Length / step];
        for (int i = 0; i < packed.Length; i++) packed[i] = make(values, i * step);
        return packed;
    }
}
