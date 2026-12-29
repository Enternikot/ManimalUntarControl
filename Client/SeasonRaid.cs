using System;
using System.Collections.Generic;
using SPTushonka.Reflection.Utils;

namespace UntarControl.Client;

// only a season character's map lists UN waves or the season's exits
internal static class SeasonRaid
{
    private static readonly Lazy<HashSet<string>> _exits = new(() => { var names = new HashSet<string>(); foreach (var exit in MapZones.AllExits()) names.Add(exit.Id); return names; });
    private static IntPtr _location;
    private static bool _season;

    internal static bool Is() => Is(out _);

    internal static bool Is(out string map)
    {
        // the raid's own settings only exist once the map is loaded, until then it's the map picked in the menu
        var app = ClientAppUtils.GetMainApp();
        var location = app?._localRaidSettings?.selectedLocation ?? app?._raidSettings?.SelectedLocation;
        map = location?.Id?.ToLowerInvariant();
        if (location == null) return false;
        if (location.Pointer == _location) return _season;
        _location = location.Pointer;
        _season = false;
        if (location.BossLocationSpawn != null)
            foreach (var wave in location.BossLocationSpawn)
                _season |= UnRoles.IsUn(wave?.BossName);
        if (location.exits != null)
            foreach (var exit in location.exits)
                _season |= exit?.Name != null && _exits.Value.Contains(exit.Name);
        return _season;
    }
}
