using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace Trackflow.API.Authentication;

/// <summary>
/// Keeps the operator sessions on the server, in memory: the cookie only carries an opaque key. That is what makes
/// "sign out" real (the ticket is gone, a copied cookie stops working) and bounds the number of live sessions
/// (a visitor can only create as many as the sign-in rate limit allows; at the cap the oldest session is dropped).
/// Sessions do not survive a restart of the application, which is acceptable for a demo that resets every night.
/// </summary>
public sealed class OperatorSessionStore : ITicketStore
{
    /// <summary>Most sessions kept at once; the oldest goes first.</summary>
    public const int MaxSessions = 500;

    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _sessions = new();

    public OperatorSessionStore(TimeProvider time) => _time = time;

    public int Count
    {
        get
        {
            lock (_gate)
                return _sessions.Count;
        }
    }

    public Task<string> StoreAsync(AuthenticationTicket ticket)
    {
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        lock (_gate)
        {
            DropExpired();
            while (_sessions.Count >= MaxSessions)
                _sessions.Remove(_sessions.MinBy(s => s.Value.Created).Key);
            _sessions[key] = new Entry(ticket, _time.GetUtcNow());
        }
        return Task.FromResult(key);
    }

    public Task RenewAsync(string key, AuthenticationTicket ticket)
    {
        lock (_gate)
        {
            if (_sessions.TryGetValue(key, out var entry))
                _sessions[key] = entry with { Ticket = ticket };
        }
        return Task.CompletedTask;
    }

    public Task<AuthenticationTicket?> RetrieveAsync(string key)
    {
        lock (_gate)
        {
            if (!_sessions.TryGetValue(key, out var entry))
                return Task.FromResult<AuthenticationTicket?>(null);
            if (IsExpired(entry))
            {
                _sessions.Remove(key);
                return Task.FromResult<AuthenticationTicket?>(null);
            }
            return Task.FromResult<AuthenticationTicket?>(entry.Ticket);
        }
    }

    public Task RemoveAsync(string key)
    {
        lock (_gate)
            _sessions.Remove(key);
        return Task.CompletedTask;
    }

    private void DropExpired()
    {
        foreach (var key in _sessions.Where(s => IsExpired(s.Value)).Select(s => s.Key).ToList())
            _sessions.Remove(key);
    }

    private bool IsExpired(Entry entry) =>
        entry.Ticket.Properties.ExpiresUtc is { } expires && expires <= _time.GetUtcNow();

    private sealed record Entry(AuthenticationTicket Ticket, DateTimeOffset Created);
}
