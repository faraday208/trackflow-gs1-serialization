using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Trackflow.Shared.DTOs;

// Typed model of the EPCIS 2.0 JSON/JSON-LD binding. Property names are fixed with JsonPropertyName because the
// standard (and the official JSON schema) defines them exactly; null properties are omitted.

/// <summary>Serializer settings used for the EPCIS export, independent of the MVC defaults.</summary>
public static class EpcisJson
{
    public const string MediaType = "application/ld+json";
    public const string ContextUrl = "https://ref.gs1.org/standards/epcis/2.0.0/epcis-context.jsonld";

    public static readonly JsonSerializerOptions Options = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // The output is JSON, not HTML: keep characters such as '+' readable instead of \u002B
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
}

/// <summary>EPCISDocument: the envelope of an EPCIS 2.0 JSON-LD document.</summary>
public class EpcisDocument
{
    [JsonPropertyName("@context")]
    public string Context { get; set; } = EpcisJson.ContextUrl;

    [JsonPropertyName("type")]
    public string Type { get; set; } = "EPCISDocument";

    [JsonPropertyName("schemaVersion")]
    public string SchemaVersion { get; set; } = "2.0";

    [JsonPropertyName("creationDate")]
    public string CreationDate { get; set; } = string.Empty;

    [JsonPropertyName("epcisBody")]
    public EpcisBody EpcisBody { get; set; } = new();
}

public class EpcisBody
{
    [JsonPropertyName("eventList")]
    public List<EpcisEvent> EventList { get; set; } = new();
}

/// <summary>Fields shared by every event type this export produces.</summary>
[JsonDerivedType(typeof(EpcisObjectEvent))]
[JsonDerivedType(typeof(EpcisAggregationEvent))]
public abstract class EpcisEvent
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty;

    /// <summary>UTC, ISO 8601 with millisecond precision (yyyy-MM-ddTHH:mm:ss.fffZ).</summary>
    [JsonPropertyName("eventTime")]
    public string EventTime { get; set; } = string.Empty;

    [JsonPropertyName("eventTimeZoneOffset")]
    public string EventTimeZoneOffset { get; set; } = "+00:00";

    [JsonPropertyName("action")]
    public string Action { get; set; } = string.Empty;

    [JsonPropertyName("bizStep")]
    public string? BizStep { get; set; }

    [JsonPropertyName("disposition")]
    public string? Disposition { get; set; }

    [JsonPropertyName("readPoint")]
    public EpcisLocation? ReadPoint { get; set; }

    [JsonPropertyName("bizLocation")]
    public EpcisLocation? BizLocation { get; set; }
}

/// <summary>readPoint / bizLocation: an object holding the location identifier.</summary>
public class EpcisLocation
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;
}

public class EpcisObjectEvent : EpcisEvent
{
    public EpcisObjectEvent() => Type = "ObjectEvent";

    [JsonPropertyName("epcList")]
    [JsonPropertyOrder(100)]
    public List<string> EpcList { get; set; } = new();

    /// <summary>Instance/lot master data; keys are URIs such as cbvmda:lotNumber. Only allowed for action ADD.</summary>
    [JsonPropertyName("ilmd")]
    [JsonPropertyOrder(100)]
    public Dictionary<string, string>? Ilmd { get; set; }
}

public class EpcisAggregationEvent : EpcisEvent
{
    public EpcisAggregationEvent() => Type = "AggregationEvent";

    [JsonPropertyName("parentID")]
    [JsonPropertyOrder(100)]
    public string ParentId { get; set; } = string.Empty;

    [JsonPropertyName("childEPCs")]
    [JsonPropertyOrder(100)]
    public List<string> ChildEpcs { get; set; } = new();
}
