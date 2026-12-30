using EFT;
using UnityEngine;

namespace UntarControl.Client;

// line numbers from the UN voice banks. this build's phrase list ends before most of them
internal enum UnLine
{
    GoForward = 33, Warning = 111,
    CheckStart = 120, CheckMore = 121, CheckConfirmed = 122, CheckRejected = 123, CheckCleared = 124,
    CheckpointApproach = 125, CeaseFire = 127, StopAiming = 129, LeaveArea = 130, NoRunning = 131, SlowDown = 132, CheckpointBreach = 133,
    NonCompliance = 134, Unauthorized = 135, BackOff = 136, Compliance = 137, PatrolMove = 138, SupportAlly = 140, AreaSecure = 141
}

// a soldier's own voice, from where he stands
internal static class Voice
{
    // which recording it was, -1 for none. every pc has the same ones in the same order
    internal static int Say(Player soldier, UnLine line)
    {
        if (!soldier || !soldier.HealthController.IsAlive || BankOf(soldier, line) is not { } bank || bank.Clips.Length == 0) return -1;
        int pick = Random.Range(0, bank.Clips.Length);
        soldier.Speaker.PlayDirect((EPhraseTrigger)(int)line, pick);
#if TESTING
        Plugin.Logger.LogInfo($"[test] #{soldier.Id} says {line}: {bank.Clips[pick].Clip?.name}, speaking {soldier.Speaker.Speaking}");
#endif
        return pick;
    }

    internal static AudioClip Recording(Player soldier, UnLine line, int number) =>
        soldier && BankOf(soldier, line) is { } bank && number >= 0 && number < bank.Clips.Length ? bank.Clips[number].Clip : null;

    private static TagBank BankOf(Player soldier, UnLine line) =>
        soldier.Speaker?.PhrasesBanks is { } banks && banks.TryGetValue((EPhraseTrigger)(int)line, out var bank) ? bank : null;
}
