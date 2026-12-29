using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Utils.Json;

namespace UntarControl.Server;

[Injectable]
public sealed class DeathCauses : IJsonConverterRegistrator
{
    public IEnumerable<JsonConverter> GetJsonConverters() => [new DeathCauseConverter()];
}

// the server's role list ends before the UN soldiers, and an unknown name there loses the whole raid result
internal sealed class DeathCauseConverter : JsonConverter<DeathCause>
{
    private static readonly Dictionary<string, int> Roles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["untarPatrolman"] = 101, ["untarSecurity"] = 102, ["untarQRF"] = 103, ["untarSniper"] = 104
    };

    private JsonSerializerOptions _inner;

    public override DeathCause Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        var node = JsonNode.Parse(ref reader);
        if (node?["Role"] is JsonValue role && role.TryGetValue(out string name) && Roles.TryGetValue(name, out int number))
            node["Role"] = number;
        return node.Deserialize<DeathCause>(Inner(options));
    }

    public override void Write(Utf8JsonWriter writer, DeathCause value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, value, Inner(options));

    private JsonSerializerOptions Inner(JsonSerializerOptions options)
    {
        if (_inner != null) return _inner;
        var copy = new JsonSerializerOptions(options);
        copy.Converters.Remove(this);
        return _inner = copy;
    }
}
