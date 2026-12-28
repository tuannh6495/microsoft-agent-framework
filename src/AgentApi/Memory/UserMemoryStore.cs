using System.Text.Json;
using Microsoft.Extensions.Options;

namespace AgentApi.Memory;

/// <summary>Long-term facts per user, optionally persisted to a JSON file.</summary>
public sealed class UserMemoryStore
{
    public const int MaxFacts = 50;

    private readonly Lock _gate = new();
    private readonly string? _path;
    private readonly Dictionary<string, Dictionary<string, string>> _users = new(StringComparer.Ordinal);

    public UserMemoryStore(IOptions<AgentOptions> options, IHostEnvironment environment)
    {
        if (string.IsNullOrWhiteSpace(options.Value.MemoryFile))
            return;

        _path = Path.GetFullPath(options.Value.MemoryFile, environment.ContentRootPath);
        if (!File.Exists(_path))
            return;

        var saved = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(File.ReadAllText(_path));
        foreach (var (userId, facts) in saved ?? [])
            _users[userId] = new(facts, StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyDictionary<string, string> Get(string userId)
    {
        lock (_gate)
            return _users.TryGetValue(userId, out var facts)
                ? new Dictionary<string, string>(facts)
                : new Dictionary<string, string>();
    }

    /// <summary>Adds or overwrites a fact. Returns false when the user's memory is full.</summary>
    public bool Remember(string userId, string key, string value)
    {
        lock (_gate)
        {
            if (!_users.TryGetValue(userId, out var facts))
                _users[userId] = facts = new(StringComparer.OrdinalIgnoreCase);

            if (facts.Count >= MaxFacts && !facts.ContainsKey(key))
                return false;

            facts[key] = value;
            Save();
            return true;
        }
    }

    public bool Forget(string userId, string key)
    {
        lock (_gate)
        {
            if (!_users.TryGetValue(userId, out var facts) || !facts.Remove(key))
                return false;

            Save();
            return true;
        }
    }

    public bool Clear(string userId)
    {
        lock (_gate)
        {
            if (!_users.Remove(userId))
                return false;

            Save();
            return true;
        }
    }

    private void Save()
    {
        if (_path is null)
            return;

        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_users));
        File.Move(temp, _path, overwrite: true);
    }
}
