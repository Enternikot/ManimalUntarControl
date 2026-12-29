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
        ["untarPatrolman"] = 89, ["untarSecurity"] = 90, ["untarSniper"] = 91, ["untarQRF"] = 92
    };

    // saves from 0.1.0
    private static readonly Dictionary<int, int> OldNumbers = new() { [101] = 89, [102] = 90, [103] = 92, [104] = 91 };

    private JsonSerializerOptions _inner;

    public override DeathCause Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        var node = JsonNode.Parse(ref reader);
        if (node?["Role"] is JsonValue role && role.TryGetValue(out string name) && Roles.TryGetValue(name, out int number))
            node["Role"] = number;
        else if (node?["Role"] is JsonValue old && old.TryGetValue(out int was) && OldNumbers.TryGetValue(was, out int now))
            node["Role"] = now;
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
