namespace Trackflow.Shared.DTOs;

/// <summary>Credentials of the demo operator account (only available when the deployment offers sign-in, see <c>/api/meta</c>).</summary>
public sealed record LoginDto
{
    public string? Email { get; init; }
    public string? Password { get; init; }
}

/// <summary>Who the session cookie of the request belongs to.</summary>
public sealed record SessionDto
{
    public bool SignedIn { get; init; }
    /// <summary>The signed-in account; null when nobody is signed in.</summary>
    public string? Email { get; init; }
    /// <summary>The role of the signed-in account (<c>operator</c>); null when nobody is signed in.</summary>
    public string? Role { get; init; }
}

/// <summary>
/// Whether this deployment offers the public demo operator account, and which one. The password is part of the answer only
/// because it is a published demo credential that the sign-in page shows to every visitor; it is null when sign-in is unavailable.
/// </summary>
public sealed record SignInInfoDto
{
    public bool Available { get; init; }
    public string? Email { get; init; }
    public string? Password { get; init; }
}
