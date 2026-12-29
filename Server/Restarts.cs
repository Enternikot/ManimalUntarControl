using System.Linq;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Extensions;
using SPTarkov.Server.Core.Helpers.Quest;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Servers;

namespace UntarControl.Server;

// the game fails these quests on a UN kill by itself, but then waits for a click on restart at the trader
[Injectable(InjectionType.Singleton)]
public sealed class Restarts(ModData data, Characters characters, SaveServer saves, QuestHelper quests)
{
    internal void StartOver(MongoId session)
    {
        if (!characters.IsSeason(session) || saves.GetProfile(session).CharacterData?.PmcData is not { Quests: { } own } pmc) return;
        foreach (var status in own)
        {
            if (status.Status is not (QuestStatusEnum.FailRestartable or QuestStatusEnum.MarkedAsFailed)) continue;
            if (!data.Quests.TryGetValue(status.QId, out var quest) || !quest.Restartable) continue;

            // a restart keeps the counters, so the old kill would fail it again right away
            foreach (var (id, counter) in (pmc.TaskConditionCounters ?? []).ToList())
                if (counter.SourceId == status.QId) pmc.TaskConditionCounters.Remove(id);
            foreach (var item in quests.GetUnneededQuestItems(pmc, [quest])) pmc.RemoveItem(item, session);
            quests.ResetQuestState(pmc, QuestStatusEnum.Started, status.QId);
        }
    }
}
