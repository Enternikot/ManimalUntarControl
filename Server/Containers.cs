using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Utils.Cloners;

namespace UntarControl.Server;

public sealed record UnContainers
{
    [JsonPropertyName("twins")] public Dictionary<MongoId, MongoId> Twins { get; init; }
    [JsonPropertyName("items")] public Dictionary<MongoId, TemplateItem> Items { get; init; }
    [JsonPropertyName("maps")] public Dictionary<string, MapContainers> Maps { get; init; }
}

public sealed record MapContainers
{
    [JsonPropertyName("groups")] public Dictionary<string, ContainerMinMax> Groups { get; init; }
    [JsonPropertyName("members")] public Dictionary<string, ContainerData> Members { get; init; }
    [JsonPropertyName("containers")] public List<StaticContainerData> Containers { get; init; }
    [JsonPropertyName("hidden")] public HashSet<string> Hidden { get; init; }
}

// spots and how many of a group turn up are live's own. what is inside is not in any file,
// so a UN container rolls the loot of the ordinary one it is a repaint of
[Injectable(InjectionType.Singleton)]
public sealed class Containers(ModData data, ICloner cloner, TemplateTable templates, LocationTable locations, LocaleTable locales)
{
    // maps without a pool for a type borrow one, first match wins
    private static readonly string[] Lenders = ["lighthouse", "bigmap", "shoreline"];

    private readonly HashSet<string> _ids = [];
    private UnContainers _added;

    internal int Add()
    {
        _added = data.Load<UnContainers>("containers.json");
        foreach (var (id, item) in _added.Items) templates.Items.TryAdd(id, item);
        foreach (var table in locales.Global.Values)
            table.AddTransformer(texts =>
            {
                foreach (var (id, twin) in _added.Twins)
                    foreach (string kind in new[] { " Name", " ShortName", " Description" })
                        if (texts.TryGetValue(twin + kind, out string text)) texts.TryAdd(id + kind, text);
                return texts;
            });

        foreach (var (name, added) in _added.Maps)
        {
            var map = locations.GetLocation(name);
            if (map?.Statics?.ContainersGroups == null || map.Statics.Containers == null || map.StaticContainers == null || map.StaticLoot == null) continue;
            foreach (var (id, limits) in added.Groups) map.Statics.ContainersGroups[id] = limits;
            foreach (var (id, group) in added.Members) map.Statics.Containers[id] = group;
            _ids.UnionWith(added.Containers.Select(c => c.Template.Id));
            map.StaticContainers.AddTransformer(known =>
            {
                if (known != null) known.StaticContainers = known.StaticContainers.Concat(added.Containers).ToList();
                return known;
            });
            map.StaticLoot.AddTransformer(AddLoot);
        }
        return _ids.Count;
    }

    // loot is rolled without knowing for whom. only a season character's client builds the UN containers,
    // and live takes some ordinary ones out for the season, often because a UN one stands there
    internal void Sort(LocationBase map, bool season)
    {
        if (map.Loot == null) return;
        var unwanted = season ? _added.Maps.GetValueOrDefault(map.Id.ToLowerInvariant())?.Hidden : _ids;
        if (unwanted != null) map.Loot = map.Loot.Where(l => !unwanted.Contains(l.Id)).ToList();
    }

    private Dictionary<MongoId, StaticLootDetails> AddLoot(Dictionary<MongoId, StaticLootDetails> pools)
    {
        if (pools == null) return null;
        foreach (var (id, twin) in _added.Twins)
        {
            var pool = pools.GetValueOrDefault(twin) ?? Lenders.Select(l => locations.GetLocation(l).StaticLoot.Value.GetValueOrDefault(twin)).FirstOrDefault(p => p != null);
            if (pool != null) pools.TryAdd(id, cloner.Clone(pool));
        }
        return pools;
    }
}
