using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;

namespace UntarControl.Server;

// SAIN half takes over a bot type nobody told it about. it's optional, so its types are looked up by name
[Injectable(typePriority: OnLoadOrder.PostLoad + 20)]
public sealed class Sain(ISptLogger<Sain> log, IServiceProvider services) : IOnLoad
{
    // reaction teams run on season 1's black division brain, everyone else on the rogues'
    private const string Rogue = "ExUsec", BlackDivision = "pmcBDs01";

    private static readonly (string Name, int Role, string Type, float Difficulty, string About)[] Soldiers =
    [
        ("UNTAR Patrolman", 89, "untarpatrolman", 0.66f, "UN patrols that walk across the map"),
        ("UNTAR Security", 90, "untarsecurity", 0.66f, "UN soldiers who hold the checkpoints"),
        ("UNTAR Sniper", 91, "untarsniper", 0.66f, "UN snipers"),
        ("UNTAR Reaction Force", 92, "untarqrf", 1f, "The team that comes for whoever killed a UN soldier")
    ];

    public async Task OnLoadAsync(CancellationToken cancellationToken)
    {
        var sain = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "SAIN.ServerInterop");
        if (sain == null) return;
        try
        {
            var registry = sain.GetType("SAIN.ServerInterop.ISainBotTypeRegistry", true);
            var entry = sain.GetType("SAIN.ServerInterop.SainBotTypeRegistration", true);
            var register = registry.GetMethod("RegisterAsync") ?? throw new MissingMethodException("ISainBotTypeRegistry.RegisterAsync");
            var service = services.GetService(registry) ?? throw new InvalidOperationException("SAIN is there, but takes no bot types");
            foreach (var (name, role, type, difficulty, about) in Soldiers)
            {
                bool team = role == 92;
                var soldier = Activator.CreateInstance(entry);
                foreach (var (key, value) in new Dictionary<string, object>
                {
                    ["Name"] = name, ["WildSpawnType"] = role, ["BotDbKey"] = type, ["DifficultyModifier"] = difficulty, ["Section"] = "UNTAR", ["Description"] = about,
                    ["BrainsToApply"] = team ? new List<string> { BlackDivision, Rogue } : new List<string> { Rogue },
                    // on top of the ones SAIN takes out everywhere
                    ["LayersToRemove"] = team ? new List<string> { "PmcBDs", "BDs01Target" } : new List<string>()
                })
                    (entry.GetProperty(key) ?? throw new MissingMemberException("SainBotTypeRegistration." + key)).SetValue(soldier, value);
                await (Task)register.Invoke(service, [soldier, cancellationToken]);
            }
            log.Success($"[{BuildInfo.DisplayName}] {Soldiers.Length} UN soldier types fight with SAIN");
        }
        catch (Exception e)
        {
            log.Error($"[{BuildInfo.DisplayName}] SAIN did not take the UN soldiers: {e.InnerException ?? e}");
        }
    }
}
