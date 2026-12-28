using System.Net.ServerSentEvents;
using AgentApi.Agents;
using AgentApi.Memory;
using Microsoft.AspNetCore.Http.HttpResults;

namespace AgentApi.Endpoints;

public static class AgentEndpoints
{
    public static void MapAgent(this WebApplication app)
    {
        var chat = app.MapGroup("/api/chat").WithTags("Chat");

        chat.MapPost("/", async Task<Ok<ChatReplyResponse>> (
                ChatRequest request, IAgentService agent, CancellationToken cancellationToken) =>
            TypedResults.Ok(await agent.ChatAsync(request, cancellationToken)))
            .WithName("Chat")
            .WithSummary("Send a message and get the full reply")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        chat.MapPost("/stream", ServerSentEventsResult<StreamEvent> (
                ChatRequest request, IAgentService agent, CancellationToken cancellationToken) =>
            TypedResults.ServerSentEvents(agent.Stream(request, cancellationToken)))
            .WithName("ChatStream")
            .WithSummary("Send a message and stream the reply as server-sent events")
            .WithDescription("Events: session, tool, delta, done, error.")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        var sessions = app.MapGroup("/api/sessions/{sessionId}").WithTags("Sessions");

        sessions.MapGet("/", async Task<Results<Ok<SessionResponse>, NotFound>> (
                string sessionId, IAgentService agent, CancellationToken cancellationToken) =>
            await agent.GetSessionAsync(sessionId, cancellationToken) is { } session
                ? TypedResults.Ok(session)
                : TypedResults.NotFound())
            .WithName("GetSession")
            .WithSummary("Get the retained history of a conversation");

        sessions.MapDelete("/", async Task<Results<NoContent, NotFound>> (
                string sessionId, IAgentService agent, CancellationToken cancellationToken) =>
            await agent.DeleteSessionAsync(sessionId, cancellationToken)
                ? TypedResults.NoContent()
                : TypedResults.NotFound())
            .WithName("DeleteSession")
            .WithSummary("Delete a conversation");

        var memories = app.MapGroup("/api/users/{userId}/memories").WithTags("Memory");

        memories.MapGet("/", (string userId, UserMemoryStore store) => TypedResults.Ok(store.Get(userId)))
            .WithName("GetMemories")
            .WithSummary("Get the long-term facts remembered about a user");

        memories.MapDelete("/", Results<NoContent, NotFound> (string userId, UserMemoryStore store) =>
                store.Clear(userId) ? TypedResults.NoContent() : TypedResults.NotFound())
            .WithName("DeleteMemories")
            .WithSummary("Forget everything about a user");
    }
}
