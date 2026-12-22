using Trackflow.Shared.DTOs;
using Trackflow.Shared.Http;

namespace Trackflow.Web.Services;

/// <summary>
/// Whether this deployment offers the demo operator sign-in and whether the visitor is signed in. Loaded once at startup
/// (<c>/api/meta</c>, then <c>/api/auth/session</c>); screens read it and listen to <see cref="Changed"/>.
/// A session the server no longer accepts is reported by the screen that noticed it (<see cref="Expire"/>).
/// </summary>
public sealed class OperatorSession
{
    private readonly TrackflowApi _api;
    private readonly PanelMeta _meta;
    private Task? _load;

    public OperatorSession(TrackflowApi api, PanelMeta meta)
    {
        _api = api;
        _meta = meta;
    }

    /// <summary>Raised after any change of the state below.</summary>
    public event Action? Changed;

    /// <summary>The deployment offers sign-in (demo mode with an operator account).</summary>
    public bool Available { get; private set; }

    /// <summary>The published demo account, for the sign-in page. Null when sign-in is not available.</summary>
    public string? DemoEmail { get; private set; }

    public string? DemoPassword { get; private set; }

    public bool SignedIn { get; private set; }

    /// <summary>The signed-in account; null when nobody is.</summary>
    public string? Email { get; private set; }

    /// <summary>True after the server refused a request because the session had ended; cleared by signing in or <see cref="DismissExpired"/>.</summary>
    public bool Expired { get; private set; }

    /// <summary>Loads the state once; later calls return the same task.</summary>
    public Task LoadAsync() => _load ??= LoadCoreAsync();

    private async Task LoadCoreAsync()
    {
        var meta = await _meta.GetAsync();
        if (meta is { SignIn.Available: true })
        {
            Available = true;
            DemoEmail = meta.SignIn.Email;
            DemoPassword = meta.SignIn.Password;
            await ReadSessionAsync();
        }
        Changed?.Invoke();
    }

    private async Task ReadSessionAsync()
    {
        try
        {
            Apply(await _api.GetSessionAsync());
        }
        catch (Exception e) when (e is HttpRequestException or ApiException)
        {
            Apply(new SessionDto()); // the panel works without it: the visitor is simply not signed in
        }
    }

    private void Apply(SessionDto session)
    {
        SignedIn = session.SignedIn;
        Email = session.SignedIn ? session.Email : null;
    }

    /// <summary>Signs in. A wrong password (401), too many attempts (429) and the like throw <see cref="ApiException"/>.</summary>
    public async Task SignInAsync(string email, string password)
    {
        await _api.LoginAsync(email, password);
        Expired = false;
        await ReadSessionAsync();
        Changed?.Invoke();
    }

    public async Task SignOutAsync()
    {
        try
        {
            await _api.LogoutAsync();
        }
        catch (Exception e) when (e is HttpRequestException or ApiException)
        {
            // The server could not be told; the panel stops acting as signed in either way
        }
        SignedIn = false;
        Email = null;
        Expired = false;
        Changed?.Invoke();
    }

    /// <summary>A write was refused with 401 although the panel believed the visitor was signed in: the session has ended.</summary>
    public void Expire()
    {
        if (!SignedIn)
            return;
        SignedIn = false;
        Email = null;
        Expired = true;
        Changed?.Invoke();
    }

    public void DismissExpired()
    {
        Expired = false;
        Changed?.Invoke();
    }
}
