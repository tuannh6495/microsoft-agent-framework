using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace AgentApi.Sessions;

public sealed class SessionEntry
{
    public required string Id { get; init; }

    public required string UserId { get; init; }

    /// <summary>Serialized AgentSession; replaced only after a successful turn.</summary>
    public JsonElement State { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Serializes turns of one conversation.</summary>
    public SemaphoreSlim Gate { get; } = new(1, 1);
}

/// <summary>In-process session store with idle expiry. Sessions are lost on restart.</summary>
public sealed class SessionStore(IOptions<AgentOptions> options) : IDisposable
{
    private readonly MemoryCache _cache = new(new MemoryCacheOptions());

    public SessionEntry? Find(string sessionId) => _cache.Get<SessionEntry>(sessionId);

    public void Save(SessionEntry entry) => _cache.Set(entry.Id, entry, new MemoryCacheEntryOptions
    {
        SlidingExpiration = TimeSpan.FromMinutes(options.Value.SessionIdleMinutes),
    });

    public void Remove(string sessionId) => _cache.Remove(sessionId);

    public void Dispose() => _cache.Dispose();
}
