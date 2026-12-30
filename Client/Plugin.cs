using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using Il2CppInterop.Runtime.Injection;
using SPTushonka.Reflection.Patching;

namespace UntarControl.Client;

[BepInPlugin(BuildInfo.Guid, BuildInfo.DisplayName, BuildInfo.Version)]
[BepInDependency("com.sptushonka.core")]
[BepInDependency("com.sptushonka.seasonbackport.client")]
public sealed class Plugin : BasePlugin
{
    internal static ManualLogSource Logger;
    internal static ConfigEntry<bool> Warnings, HostileSquadsAreFairGame, QrfHunts, Avengers, Inspections, Mortars, Witnesses, Duties;
    internal static ConfigEntry<float> InvestigationMin, InvestigationMax, RadioVolume;

    public override void Load()
    {
        Logger = Log;
        Warnings = Config.Bind("Rules", "Soldiers give warnings", true, "Shooting nearby, aiming at soldiers, getting too close to a patrol, running or lingering at a checkpoint get a warning first. Ignoring it makes you UNTAR's enemy.");
        HostileSquadsAreFairGame = Config.Bind("Rules", "Hostile PMC squads are always fair game", false, "Off: a kill counts as justified once the squad has noticed you. On: any PMC from a hostile squad is a justified kill, even one that never saw you.");
        QrfHunts = Config.Bind("Rules", "Reaction force hunts UNTAR enemies", false, "Off, as on live: hostility alone doesn't bring it. On: it comes for you as soon as you are UNTAR's enemy.");
        Avengers = Config.Bind("Rules", "Reaction force avenges UN soldiers", true, "Killing a UN soldier brings a reaction team that runs to the killer, player or bot. A map has one to three teams per raid, some have none.");
        Inspections = Config.Bind("Rules", "Checkpoint inspections", true, "A soldier walks over to check you at a UN checkpoint. The exit there stays shut until he has cleared you. Off: no check, the exit is open to anyone UNTAR is neutral to.");
        Mortars = Config.Bind("Rules", "Mortars on sealed ground", true, "Three areas on Customs, Woods and Shoreline can be shelled while you are in them, with live's own odds.");
        Duties = Config.Bind("Rules", "Security holds checkpoints, patrols roam", true, "Security squads keep to their checkpoint and patrol squads walk across the map. Off: both use the game's stock patrol paths around where they spawned.");
        Witnesses = Config.Bind("Rules", "UNTAR judges kills it saw at once", true, "A kill close to or in sight of a UN soldier gets its verdict over the radio right away, without an investigation.");
        InvestigationMin = Config.Bind("Radio", "Shortest investigation in seconds", 12f, new ConfigDescription("Players report about 15 seconds on live.", new AcceptableValueRange<float>(5f, 120f)));
        InvestigationMax = Config.Bind("Radio", "Longest investigation in seconds", 18f, new ConfigDescription("Players report about 15 seconds on live.", new AcceptableValueRange<float>(5f, 180f)));
        RadioVolume = Config.Bind("Radio", "Volume", 0.6f, new ConfigDescription("Loudness of the radio voice.", new AcceptableValueRange<float>(0f, 1f)));

        Try("soldier names", UnRoles.AddNames);
        Try("soldier voices", () =>
        {
            for (int i = 1; i <= 3; i++)
                EFT.InGameBundles._phrasesPaths["Untar_" + i] = $"assets/content/audio/phrases/untar_{i}_voice.bundle";
        });
        IL2CPPChainloader.Instance.Finished += () => Try("soldier types", () => { UnRoles.AddSettings(); UnRoles.Verify(Log); });
        IL2CPPChainloader.Instance.Finished += () => Try("other bot mods", OtherMods.Find);

        Try("role groups", () => new RoleGroupPatch().Enable());
        Try("soldier brains", () => new BrainPatch().Enable());
        Try("squad odds", () => new SquadOddsPatch().Enable());
        Try("stock warnings", () => new StockWarningPatch().Enable());
        Try("soldiers on duty", () => new HoldPatch().Enable());
        Try("whole reaction teams", () => new TeamPatch().Enable());
        Try("mode tag", () => new ModeTagPatch().Enable());
#if TESTING
        Try("probe", () => new ProbePatch().Enable());
        Try("menu test", () => { ClassInjector.RegisterTypeInIl2Cpp<MenuTest>(); AddComponent<MenuTest>(); });
#endif
        Try("the season's closed flea market", () => new FleaPatch().Enable());
        Try("season logo", () => new SeasonLogoPatch().Enable());
        Try("logo on the modifiers page", () => new ModifiersLogoPatch().Enable());
        Try("welcome pages", () => new WelcomePatch().Enable());
        Try("session", () => new SessionPatch().Enable());
        Try("wipe notice", () => new WipeNoticePatch().Enable());
        Try("wipe countdown", () =>
        {
            ClassInjector.RegisterTypeInIl2Cpp<WipeClock>();
            new DeadlinePatch().Enable();
        });
        Try("season raids", () => new SeasonReadyPatch().Enable());
        Try("season exits", () => new SeasonExitsPatch().Enable());
        Try("UN containers", () => new UnContainersPatch().Enable());
        Try("exit list", () => new ExitListPatch().Enable());
        Try("skill exit text", () => new SkillExitPatch().Enable());
        Try("skill tooltips", () => new SkillTooltipPatch().Enable());
        Try("raid rules", () =>
        {
            ClassInjector.RegisterTypeInIl2Cpp<UnTicker>();
            ClassInjector.RegisterTypeInIl2Cpp<PerkTicker>();
            new RaidStartPatch().Enable();
            new HitPatch().Enable();
            new ExitPatch().Enable();
        });
        foreach (var patch in PerkPatches.All()) Try("modifier " + patch.GetType().Name, patch.Enable);
    }

    // one broken part must not take the rest down
    internal static void Try(string part, Action start)
    {
        try { start(); }
        catch (Exception e) { Logger.LogError($"{part} is off: {e}"); }
    }
}
