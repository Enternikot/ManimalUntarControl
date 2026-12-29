using System.Collections.Generic;
using SPTarkov.Server.Core.Models.Spt.Mod;

namespace UntarControl.Server;

public sealed record Metadata : IModMetadata
{
    public string ModGuid { get; init; } = BuildInfo.Guid;
    public string Name { get; init; } = BuildInfo.Name;
    public string Author { get; init; } = BuildInfo.Author;
    public List<string> Contributors { get; init; }
    public SemanticVersioning.Version Version { get; init; } = new(BuildInfo.Version);
    public SemanticVersioning.Range SptVersion { get; init; } = new("~5.0.1");
    public bool HasPrepatcher { get; init; }
    public List<string> Incompatibilities { get; init; }
    public Dictionary<string, SemanticVersioning.Range> ModDependencies { get; init; } = new()
    {
        ["com.sptushonka.seasonbackport.server"] = new(">=1.0.0-pre1")
    };
    public string Url { get; init; }
    public string License { get; init; } = "MIT";
}
