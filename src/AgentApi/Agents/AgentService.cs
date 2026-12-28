using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using AgentApi.Memory;
using AgentApi.Middleware;
using AgentApi.Sessions;
using AgentApi.Tools;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace AgentApi.Agents;

public sealed class SessionNotFoundException() : Exception("Session not found.");

public interface IAgentService
{
    Task<ChatReplyResponse> ChatAsync(ChatRequest request, CancellationToken cancellationToken);

    IAsyncEnumerable<SseItem<StreamEvent>> Stream(ChatRequest request, CancellationToken cancellationToken);

    Task<SessionResponse?> GetSessionAsync(string sessionId, CancellationToken cancellationToken);

    Task<bool> DeleteSessionAsync(string sessionId, CancellationToken cancellationToken);
}

public sealed class AgentService : IAgentService
{
    private const string Instructions = """
        You are a helpful assistant. Reply in the user's language and be concise.
        Use the tools for current time, arithmetic and weather instead of guessing.
        Weather data is simulated; say so when you report it.
        When the user shares a lasting fact about themselves (name, preference, job...), save it with `remember`.
        Use `forget` when they ask you to drop it. Never save passwords, keys or other secrets.
        """;

    private readonly ChatClientAgent _agent;
    private readonly InMemoryChatHistoryProvider _history;
    private readonly SessionStore _sessions;
    private readonly ILogger<AgentService> _logger;

    public AgentService(
        IChatClient chatClient,
        AgentTools tools,
        UserMemoryStore memory,
        SessionStore sessions,
        IOptions<AgentOptions> options,
        ILoggerFactory loggerFactory)
    {
        _sessions = sessions;
        _logger = loggerFactory.CreateLogger<AgentService>();

        // Short-term memory: the model only ever sees the most recent messages.
#pragma warning disable MEAI001 // MessageCountingChatReducer is marked experimental.
        _history = new InMemoryChatHistoryProvider(new InMemoryChatHistoryProviderOptions
        {
            ChatReducer = new MessageCountingChatReducer(options.Value.MaxHistoryMessages),
            ReducerTriggerEvent =
                InMemoryChatHistoryProviderOptions.ChatReducerTriggerEvent.BeforeMessagesRetrieval,
        });
#pragma warning restore MEAI001

        // Cap the tool loop so one request cannot exhaust the provider quota.
        var client = new ChatClientBuilder(chatClient)
            .UseFunctionInvocation(loggerFactory, f => f.MaximumIterationsPerRequest = 8)
            .Build();

        _agent = new ChatClientAgent(client, new ChatClientAgentOptions
        {
            Name = "Assistant",
            ChatOptions = new ChatOptions { Instructions = Instructions, Tools = tools.All() },
            ChatHistoryProvider = _history,
            AIContextProviders = [new UserMemoryProvider(memory)],
        }, loggerFactory);
    }

    public async Task<ChatReplyResponse> ChatAsync(ChatRequest request, CancellationToken cancellationToken)
    {
        var (entry, isNew) = Resolve(request);
        await entry.Gate.WaitAsync(cancellationToken);
        try
        {
            var session = await OpenAsync(entry, isNew, cancellationToken);
            var response = await _agent.RunAsync(request.Message, session, cancellationToken: cancellationToken);
            await SaveAsync(entry, session, cancellationToken);

            var toolCalls = ToolCalls(response.Messages.SelectMany(m => m.Contents));
            foreach (var call in toolCalls)
                _logger.LogInformation("Session {SessionId} called tool {Tool}", entry.Id, call.Name);

            return new ChatReplyResponse(entry.Id, response.Text, toolCalls);
        }
        finally
        {
            entry.Gate.Release();
        }
    }

    public IAsyncEnumerable<SseItem<StreamEvent>> Stream(ChatRequest request, CancellationToken cancellationToken)
    {
        // Resolved eagerly so an unknown session is a 404, not a broken stream.
        var (entry, isNew) = Resolve(request);
        return StreamCore(entry, isNew, request.Message, cancellationToken);
    }

    public async Task<SessionResponse?> GetSessionAsync(string sessionId, CancellationToken cancellationToken)
    {
        if (_sessions.Find(sessionId) is not { } entry)
            return null;

        var session = await _agent.DeserializeSessionAsync(entry.State, cancellationToken: cancellationToken);
        var messages = _history.GetMessages(session)
            .Select(m => new MessageResponse(m.Role.Value, m.Text, ToolCalls(m.Contents)))
            .Where(m => m.Text.Length > 0 || m.ToolCalls.Count > 0)
            .ToList();

        return new SessionResponse(entry.Id, entry.UserId, entry.UpdatedAt, messages);
    }

    public async Task<bool> DeleteSessionAsync(string sessionId, CancellationToken cancellationToken)
    {
        if (_sessions.Find(sessionId) is not { } entry)
            return false;

        // Waits for an in-flight turn so it cannot save the session back.
        await entry.Gate.WaitAsync(cancellationToken);
        try
        {
            _sessions.Remove(sessionId);
            return true;
        }
        finally
        {
            entry.Gate.Release();
        }
    }

    private async IAsyncEnumerable<SseItem<StreamEvent>> StreamCore(
        SessionEntry entry, bool isNew, string message, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await entry.Gate.WaitAsync(cancellationToken);
        try
        {
            var session = await OpenAsync(entry, isNew, cancellationToken);
            yield return new(new StreamEvent(SessionId: entry.Id), "session");

            string? failure = null;
            await using var updates = _agent
                .RunStreamingAsync(message, session, cancellationToken: cancellationToken)
                .GetAsyncEnumerator(cancellationToken);

            while (true)
            {
                AgentResponseUpdate update;
                try
                {
                    if (!await updates.MoveNextAsync())
                        break;
                    update = updates.Current;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Headers are already sent, so the failure has to travel as an event.
                    _logger.LogError(ex, "Streaming failed for session {SessionId}", entry.Id);
                    var (status, detail) = ApiExceptionHandler.Describe(ex);
                    failure = status == 0 ? "The language model request failed." : detail;
                    break;
                }

                foreach (var call in ToolCalls(update.Contents))
                    yield return new(new StreamEvent(Tool: call), "tool");

                if (update.Text.Length > 0)
                    yield return new(new StreamEvent(Text: update.Text), "delta");
            }

            if (failure is not null)
            {
                yield return new(new StreamEvent(Text: failure), "error");
                yield break;
            }

            await SaveAsync(entry, session, cancellationToken);
            yield return new(new StreamEvent(SessionId: entry.Id), "done");
        }
        finally
        {
            entry.Gate.Release();
        }
    }

    private (SessionEntry Entry, bool IsNew) Resolve(ChatRequest request)
    {
        if (string.IsNullOrEmpty(request.SessionId))
            return (new SessionEntry { Id = Guid.NewGuid().ToString("N"), UserId = request.UserId }, true);

        var entry = _sessions.Find(request.SessionId);
        return entry is not null && entry.UserId == request.UserId
            ? (entry, false)
            : throw new SessionNotFoundException();
    }

    private async Task<AgentSession> OpenAsync(SessionEntry entry, bool isNew, CancellationToken cancellationToken)
    {
        // The session may have been deleted while this request waited for the gate.
        if (!isNew && _sessions.Find(entry.Id) != entry)
            throw new SessionNotFoundException();

        var session = isNew
            ? await _agent.CreateSessionAsync(cancellationToken)
            : await _agent.DeserializeSessionAsync(entry.State, cancellationToken: cancellationToken);
        session.StateBag.SetValue(UserMemoryProvider.UserIdKey, entry.UserId);
        return session;
    }

    private async Task SaveAsync(SessionEntry entry, AgentSession session, CancellationToken cancellationToken)
    {
        entry.State = await _agent.SerializeSessionAsync(session, cancellationToken: cancellationToken);
        entry.UpdatedAt = DateTimeOffset.UtcNow;
        _sessions.Save(entry);
    }

    private static List<ToolCallResponse> ToolCalls(IEnumerable<AIContent> contents) =>
        contents.OfType<FunctionCallContent>()
            .Select(c => new ToolCallResponse(c.Name, c.Arguments))
            .ToList();
}
