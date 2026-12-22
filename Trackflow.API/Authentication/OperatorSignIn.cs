using System.Security.Cryptography;
using System.Text;
using Trackflow.API.Hosting;

namespace Trackflow.API.Authentication;

/// <summary>
/// The demo operator account: whether sign-in is offered at all, and whether a pair of credentials is the right one.
/// Sign-in exists only when demo mode is on and both <c>Demo:Operator:Email</c> and <c>Demo:Operator:Password</c> are set;
/// in every other deployment the auth endpoints answer 404 and nothing about sign-in is advertised.
/// </summary>
public sealed class OperatorSignIn
{
    private readonly string _email;
    private readonly string _password;

    public OperatorSignIn(DemoOptions demo)
    {
        Available = demo.Enabled && demo.Operator.IsConfigured;
        _email = Available ? demo.Operator.Email!.Trim() : "";
        _password = Available ? demo.Operator.Password! : "";
    }

    public bool Available { get; }

    /// <summary>The account name as configured (what the session carries, whatever case the visitor typed).</summary>
    public string? Email => Available ? _email : null;

    /// <summary>The published demo password. Only for <c>/api/meta</c>: the sign-in page shows it on purpose.</summary>
    public string? Password => Available ? _password : null;

    /// <summary>
    /// Constant-time check: both sides are hashed (SHA-256) and the digests compared with <c>FixedTimeEquals</c>, so neither
    /// content nor length of the expected values shows in the run time. The email is compared trimmed and case-insensitively.
    /// Both comparisons always run, so a wrong email takes as long as a wrong password.
    /// </summary>
    public bool Matches(string? email, string? password)
    {
        if (!Available)
            return false;

        var emailMatches = DigestEquals(_email.ToLowerInvariant(), (email ?? "").Trim().ToLowerInvariant());
        var passwordMatches = DigestEquals(_password, password ?? "");
        return emailMatches & passwordMatches;
    }

    private static bool DigestEquals(string expected, string supplied) =>
        CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(expected)),
            SHA256.HashData(Encoding.UTF8.GetBytes(supplied)));
}
