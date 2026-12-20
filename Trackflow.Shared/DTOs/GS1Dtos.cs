namespace Trackflow.Shared.DTOs;

/// <summary>
/// Request to parse a GS1 element string
/// </summary>
public class ParseGS1Dto
{
    /// <summary>
    /// Bracketed form, e.g. (01)04006381333931(21)0000000001, or raw scanner data with an optional
    /// symbology identifier (]d2, ]C1, ]Q3) and GS (ASCII 29) after variable-length elements
    /// </summary>
    public string Data { get; set; } = string.Empty;
}

/// <summary>
/// Result of parsing a GS1 element string
/// </summary>
public class GS1ParseResult
{
    /// <summary>True when every element is valid</summary>
    public bool Valid { get; set; }
    public List<GS1ElementDto> Elements { get; set; } = new();
}

/// <summary>
/// One Application Identifier and its value
/// </summary>
public class GS1ElementDto
{
    public string Ai { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public bool Valid { get; set; }

    /// <summary>Reason when <see cref="Valid"/> is false, otherwise null</summary>
    public string? Error { get; set; }

    /// <summary>ISO date (yyyy-MM-dd) for date elements (AI 11, 17) with a valid value, otherwise null</summary>
    public string? Date { get; set; }
}
