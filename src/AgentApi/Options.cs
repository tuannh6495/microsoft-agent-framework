namespace AgentApi;

public sealed class LlmOptions
{
    /// <summary>"Gemini" or "OpenAI" (any OpenAI-compatible endpoint).</summary>
    public string Provider { get; set; } = "Gemini";

    public string Model { get; set; } = "gemini-3.5-flash-lite";

    public string? ApiKey { get; set; }

    public string? Endpoint { get; set; }
}

public sealed class AgentOptions
{
    public int MaxHistoryMessages { get; set; } = 20;

    public int SessionIdleMinutes { get; set; } = 60;

    /// <summary>Long-term memory file, relative to the content root. Empty keeps memory in process only.</summary>
    public string? MemoryFile { get; set; } = "data/memories.json";
}
