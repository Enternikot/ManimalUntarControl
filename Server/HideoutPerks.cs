using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;
using SPTarkov.DI.Annotations;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Callbacks;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Hideout;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Servers;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Utils;

namespace UntarControl.Server;

// Ref's Builders. live only sends a stub for it, so the prices are a list of ours
[Injectable(InjectionType.Singleton)]
public sealed class HideoutPerks(ModData data, Characters characters, SaveServer saves, HideoutTable hideout, HttpResponseUtil http)
{
    private static readonly MongoId RefsBuilders = "6aec8eebe82ca93a7b0443da";
    private static readonly MongoId LegaMedal = "6656560053eaaa7a23349c86";
    private Dictionary<string, Dictionary<string, int[]>> _prices;

    internal bool Applies(MongoId id) =>
        characters.IsSeason(id) && saves.GetProfile(id).CharacterData?.PmcData?.SeasonalPerks?.Contains(RefsBuilders) == true;

    // copies, the other character pays the normal way
    internal StreamedJsonBody Areas()
    {
        _prices ??= data.Load<Dictionary<string, Dictionary<string, int[]>>>("hideout-prices.json");
        return http.GetStreamedBody(hideout.Areas.Select(Priced).ToList());
    }

    private HideoutArea Priced(HideoutArea area)
    {
        if (area.Stages == null || !_prices.TryGetValue(((int)area.Type).ToString(), out var levels)) return area;
        return area with
        {
            Stages = area.Stages.ToDictionary(s => s.Key, s => levels.TryGetValue(s.Key, out int[] price) ? s.Value with { Requirements = Bill(s.Value, price) } : s.Value)
        };
    }

    // other modules, skills and traders it asks for stay
    private static List<StageRequirement> Bill(Stage stage, int[] price) =>
        [.. new[] { (Money.GP, price[0]), (LegaMedal, price[1]) }.Where(p => p.Item2 > 0).Select(p => new StageRequirement
            { Type = "Item", TemplateId = p.Item1, Count = p.Item2, IsFunctional = false, IsEncoded = false, IsSpawnedInSession = false }),
         .. stage.Requirements.Where(r => r.Type is not ("Item" or "Tool"))];
}

[IgnoreAutoPatch]
internal sealed class HideoutPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(DataCallbacks), nameof(DataCallbacks.GetHideoutAreas));

    [PatchPrefix]
    private static bool Prefix(ref ValueTask<StreamedJsonBody> __result, MongoId sessionID)
    {
        if (!SeasonPatches.Hideout.Applies(sessionID)) return true;
        __result = new ValueTask<StreamedJsonBody>(SeasonPatches.Hideout.Areas());
        return false;
    }
}
