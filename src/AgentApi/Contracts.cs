using System.ComponentModel.DataAnnotations;

namespace AgentApi;

/// <summary>One user turn sent to the agent.</summary>
public sealed record ChatRequest
{
    /// <summary>Caller identifier; long-term memory is scoped to it. Not authenticated.</summary>
    [Required, RegularExpression(@"^[A-Za-z0-9_.\-]{1,64}$")]
    public required string UserId { get; init; }

    /// <summary>The user message.</summary>
    [Required, StringLength(4000, MinimumLength = 1)]
    public required string Message { get; init; }

    /// <summary>Omit to start a new conversation; reuse to continue one.</summary>
    [StringLength(64)]
    public string? SessionId { get; init; }
}

/// <summary>A tool the agent invoked while answering.</summary>
public sealed record ToolCallResponse(string Name, IDictionary<string, object?>? Arguments);

/// <summary>The agent's answer to one turn.</summary>
public sealed record ChatReplyResponse(string SessionId, string Reply, IReadOnlyList<ToolCallResponse> ToolCalls);

/// <summary>One stored message of a conversation.</summary>
public sealed record MessageResponse(string Role, string Text, IReadOnlyList<ToolCallResponse> ToolCalls);

/// <summary>The retained history of a conversation.</summary>
public sealed record SessionResponse(
    string SessionId,
    string UserId,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<MessageResponse> Messages);

/// <summary>Payload of a server-sent event.</summary>
public sealed record StreamEvent(string? SessionId = null, string? Text = null, ToolCallResponse? Tool = null);
