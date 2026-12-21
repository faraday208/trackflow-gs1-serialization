namespace Trackflow.Shared.Enums;

/// <summary>What <c>GET /api/trace</c> recognised the code as.</summary>
public enum TraceCodeKind
{
    /// <summary>An 18-digit SSCC, written bare, as <c>00</c> + SSCC or as <c>(00)</c> + SSCC.</summary>
    Sscc = 0,
    /// <summary>A serial number as stored. Serial numbers are unique per GTIN, not globally, so several matches are possible.</summary>
    SerialNumber = 1,
    /// <summary>A GS1 element string of a unit: (01) GTIN and (21) serial number identify it.</summary>
    ElementString = 2
}

/// <summary>The level of the hierarchy a trace match is on.</summary>
public enum TraceMatchLevel
{
    Pallet = 0,
    Box = 1,
    Serial = 2
}
