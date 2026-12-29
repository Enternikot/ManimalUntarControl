using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using UnityEngine;

namespace UntarControl.Client;

public sealed class Zone
{
    public string Id { get; set; }
    public float[] Center { get; set; }
    public float[] Right { get; set; }
    public float[] Up { get; set; }
    public float[] Forward { get; set; }
    public float[] Half { get; set; }
    public string Call { get; set; }
    public float Chance { get; set; }
    public float[] Delay { get; set; }

    internal bool Contains(Vector3 at, float around = 0f, float aboveOrBelow = 0f)
    {
        float x = at.x - Center[0], y = at.y - Center[1], z = at.z - Center[2];
        return Fits(Right, Half[0] + around) && Fits(Up, Half[1] + aboveOrBelow) && Fits(Forward, Half[2] + around);
        bool Fits(float[] axis, float reach) => Math.Abs(x * axis[0] + y * axis[1] + z * axis[2]) <= reach;
    }
}

public sealed class MapZones
{
    public List<Zone> Sealed { get; set; } = [];
    public List<Zone> Mortar { get; set; } = [];
    public List<Zone> Reaction { get; set; } = [];
    public List<Zone> Checkpoints { get; set; } = [];
    public List<Zone> Exits { get; set; } = [];

    // live marks these with objects this client's maps dont have, so they come from tools/build_zones.py
    internal static MapZones Load(string map) => LoadAll().GetValueOrDefault(map?.ToLowerInvariant() ?? "") ?? new MapZones();

    internal static IEnumerable<Zone> AllExits() => LoadAll().Values.SelectMany(m => m.Exits);

    private static Dictionary<string, MapZones> LoadAll()
    {
        using var stream = typeof(MapZones).Assembly.GetManifestResourceStream("zones.json");
        return JsonSerializer.Deserialize<Dictionary<string, MapZones>>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
    }

    // whoever spawns inside a zone never chose to walk in
    internal void Forget(Vector3 at)
    {
        foreach (var list in new[] { Sealed, Mortar, Reaction }) list.RemoveAll(z => z.Contains(at, 1f, 1f));
    }

    internal bool InCheckpoint(Vector3 at) => Checkpoints.Any(z => z.Contains(at));
}
