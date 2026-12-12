using System.Text.Json;
using System.Text.Json.Serialization;

namespace VBear.Core;

/// <summary>The one JSON shape used for the layout file, REST and SignalR: camelCase, enums as strings.</summary>
public static class StudioJson
{
    public static JsonSerializerOptions Create(bool indented = false)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = indented };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }
}
