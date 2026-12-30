using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using UnityEngine;

namespace UntarControl.Client;

public sealed class Route
{
    // route: linked points across the map. area: a few close together, in any order. sniper: places to lie in wait
    public string Kind { get; set; }
    public float[][] Points { get; set; }
    public int[][] Next { get; set; }

    internal Vector3 At(int i) => new(Points[i][0], Points[i][1], Points[i][2]);

    internal int NearestTo(Vector3 place)
    {
        int best = 0;
        for (int i = 1; i < Points.Length; i++)
            if (Vector3.Distance(At(i), place) < Vector3.Distance(At(best), place)) best = i;
        return best;
    }
}

public sealed class PostSpots
{
    public float[] Center { get; set; }
    public float[][] Spots { get; set; }
}

// where live's soldiers walk, stand and leave. its maps carry these, this client's don't, so they come from tools/build_routes.py
public sealed class MapRoutes
{
    public List<Route> Ways { get; set; } = [];
    public List<PostSpots> Posts { get; set; } = [];
    public List<float[]> Leave { get; set; } = [];

    internal static MapRoutes Load(string map)
    {
        using var stream = typeof(MapRoutes).Assembly.GetManifestResourceStream("routes.json");
        var all = JsonSerializer.Deserialize<Dictionary<string, MapRoutes>>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        return all.GetValueOrDefault(map?.ToLowerInvariant() ?? "") ?? new MapRoutes();
    }

    internal List<Vector3> SpotsOf(Zone zone) =>
        Posts.Where(p => Math.Abs(p.Center[0] - zone.Center[0]) + Math.Abs(p.Center[2] - zone.Center[2]) < 5f)
            .SelectMany(p => p.Spots).Select(s => new Vector3(s[0], s[1], s[2])).ToList();
}
