using System.Collections.Generic;
using BepInEx.Logging;
using EFT;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Injection;

namespace UntarControl.Client;

internal static class UnRoles
{
    // live's own numbers, the backport uses them too
    internal const WildSpawnType Patrolman = (WildSpawnType)89, Security = (WildSpawnType)90, Sniper = (WildSpawnType)91, Qrf = (WildSpawnType)92;

    private static readonly Dictionary<WildSpawnType, string> Names = new()
    {
        [Patrolman] = "untarPatrolman", [Security] = "untarSecurity", [Qrf] = "untarQRF", [Sniper] = "untarSniper"
    };

    internal static bool Contains(WildSpawnType role) => Names.ContainsKey(role);
    internal static bool IsUn(string name) => name != null && name.StartsWith("untar", System.StringComparison.OrdinalIgnoreCase);

    // newer backports bring the soldiers themselves, and the game can't take the same name twice
    internal static void AddNames()
    {
        var known = new HashSet<string>(Il2CppSystem.Enum.GetNames(Il2CppType.Of<WildSpawnType>()));
        var values = new Dictionary<string, object>();
        foreach (var (role, name) in Names)
            if (!known.Contains(name)) values[name] = (int)role;
        if (values.Count > 0) EnumInjector.InjectEnumValues<WildSpawnType>(values);
        Plugin.Logger.LogInfo(values.Count > 0 ? "UN soldier types added." : "UN soldier types come from the season backport.");
    }

    // after every plugin has loaded: another mod may have made the game copy its role list before ours was in it
    internal static void AddSettings()
    {
        foreach (var (role, name) in Names)
        {
            WildSpawnTypeExtension._spawnTypeSettings[role] = new WildSpawnTypeSettings(true, true, false, "ScavRole/UNTAR")
            {
                CountAsBossForStatistics = new Il2CppSystem.Nullable<bool>(false)
            };
            // live sends easy escorts under a normal leader, so those two stay
            var unused = new Il2CppSystem.Collections.Generic.List<BotDifficulty>();
            unused.Add(BotDifficulty.hard);
            unused.Add(BotDifficulty.impossible);
            BotInternalSettingsController.ExcludedDifficulties[role] = unused;

            foreach (var converter in Converters())
            {
                converter._table[converter._caseSensitive ? name : name.ToLowerInvariant()] = role;
                converter._table[((int)role).ToString()] = role;
                converter._backwardsTable[role] = name;
            }
        }
        if (WildSpawnTypeExtension._isInited) AddGroup();
    }

    internal static void AddGroup()
    {
        if (WildSpawnTypeExtension.ComparableCache.ContainsKey(Patrolman)) return;
        var group = new Il2CppSystem.Collections.Generic.List<WildSpawnType>();
        foreach (var role in Names.Keys) group.Add(role);
        WildSpawnTypeExtension.SubInitList(group);
    }

    // a role the game can't resolve spawns nothing and says nothing
    internal static void Verify(ManualLogSource log)
    {
        if (!Resolves()) RereadNames();
        int converters = Converters().Count;
        if (Resolves() && converters > 0) log.LogInfo($"UN soldier types are known to the game ({converters} json readers).");
        else log.LogError($"The game does not know the UN soldier types (json readers: {converters}). They will not spawn.");
    }

    private static bool Resolves()
    {
        foreach (var (role, name) in Names)
            if (EnumHelper<WildSpawnType>.GetName(role) != name || !EnumHelper<WildSpawnType>.TryDeserializeValue(name, out var value) || value != role)
                return false;
        return true;
    }

    private static void RereadNames()
    {
        EnumHelper<WildSpawnType>._nameValueMap = null;
        EnumHelper<WildSpawnType>._valueNameMap = null;
        EnumHelper<WildSpawnType>._serializationNames = null;
        EnumHelper<WildSpawnType>._localizationKeys = null;
        EnumHelper<WildSpawnType>.ByteLength = 0;
        EnumHelper<WildSpawnType>._minValue = 0L;
        Il2CppType.From(typeof(EnumHelper<WildSpawnType>)).TypeInitializer.Invoke(null, null);
    }

    private static List<EnumConverter<WildSpawnType>> Converters()
    {
        var found = new List<EnumConverter<WildSpawnType>>();
        foreach (var converter in EftJsonConverters.Converters)
            if (converter?.TryCast<EnumConverter<WildSpawnType>>() is { } roles) found.Add(roles);
        return found;
    }
}
