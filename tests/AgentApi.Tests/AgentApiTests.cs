using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using AgentApi.Tools;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace AgentApi.Tests;

public sealed class AgentApiTests : IDisposable
{
    private readonly string _memoryFile = Path.Combine(Path.GetTempPath(), $"agent-{Guid.NewGuid():N}.json");
    private readonly ScriptedChatClient _llm = new();

    [Fact]
    public async Task Tool_call_is_executed_and_reported()
    {
        _llm.Enqueue(ToolCall("calculate", ("expression", "(2 + 3) * 4")));
        _llm.Enqueue(Text("It is 20."));
        using var app = CreateApp();

        var reply = await Chat(app.CreateClient(), "alice", "What is (2+3)*4?");

        Assert.Equal("It is 20.", reply.Reply);
        Assert.Equal("calculate", Assert.Single(reply.ToolCalls).Name);
        var result = _llm.Requests[1].Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Single();
        Assert.Equal("20", result.Result?.ToString());
    }

    [Fact]
    public async Task Follow_up_turn_sees_earlier_messages()
    {
        _llm.Enqueue(Text("Hi An."));
        _llm.Enqueue(Text("You are An."));
        using var app = CreateApp();
        var client = app.CreateClient();

        var first = await Chat(client, "alice", "I am An");
        var second = await Chat(client, "alice", "Who am I?", first.SessionId);

        Assert.Equal(first.SessionId, second.SessionId);
        Assert.Equal(["I am An", "Hi An.", "Who am I?"], _llm.Requests[1].Messages.Select(m => m.Text));

        var session = await client.GetFromJsonAsync<SessionResponse>($"/api/sessions/{first.SessionId}");
        Assert.Equal(["user", "assistant", "user", "assistant"], session!.Messages.Select(m => m.Role));
    }

    [Fact]
    public async Task History_sent_to_the_model_is_bounded()
    {
        using var app = CreateApp(("Agent:MaxHistoryMessages", "4"));
        var client = app.CreateClient();
        string? sessionId = null;

        for (var turn = 0; turn < 8; turn++)
        {
            _llm.Enqueue(Text($"answer {turn}"));
            sessionId = (await Chat(client, "alice", $"question {turn}", sessionId)).SessionId;
        }

        var sent = _llm.Requests[^1].Messages.Select(m => m.Text).ToList();
        Assert.InRange(sent.Count, 2, 5);
        Assert.Equal("question 7", sent[^1]);
        Assert.DoesNotContain("question 0", sent);
    }

    [Fact]
    public async Task Remembered_fact_reaches_a_new_session_after_restart_but_not_another_user()
    {
        _llm.Enqueue(ToolCall("remember", ("key", "name"), ("value", "An")));
        _llm.Enqueue(Text("Saved."));
        using (var app = CreateApp())
            await Chat(app.CreateClient(), "alice", "My name is An");

        _llm.Enqueue(Text("An."));
        _llm.Enqueue(Text("No idea."));
        using var restarted = CreateApp();
        var client = restarted.CreateClient();

        await Chat(client, "alice", "What is my name?");
        await Chat(client, "bob", "What is my name?");

        Assert.Contains("\"name\":\"An\"", _llm.Requests[2].Options!.Instructions);
        Assert.DoesNotContain("\"name\":\"An\"", _llm.Requests[3].Options!.Instructions);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/api/users/alice/memories")).StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<Dictionary<string, string>>("/api/users/alice/memories"))!);
    }

    [Fact]
    public async Task Sessions_are_private_to_their_user_and_can_be_deleted()
    {
        _llm.Enqueue(Text("Hello."));
        using var app = CreateApp();
        var client = app.CreateClient();
        var reply = await Chat(client, "alice", "Hi");

        var intruder = await client.PostAsJsonAsync("/api/chat",
            new { userId = "bob", message = "Hi", sessionId = reply.SessionId });
        Assert.Equal(HttpStatusCode.NotFound, intruder.StatusCode);

        var url = $"/api/sessions/{reply.SessionId}";
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync(url)).StatusCode);
    }

    [Fact]
    public async Task Failed_turn_leaves_history_unchanged()
    {
        _llm.Enqueue(Text("Hello."));
        using var app = CreateApp();
        var client = app.CreateClient();
        var reply = await Chat(client, "alice", "Hi");

        _llm.EnqueueFailure(new HttpRequestException("boom"));
        var failed = await client.PostAsJsonAsync("/api/chat",
            new { userId = "alice", message = "again", sessionId = reply.SessionId });

        Assert.Equal(HttpStatusCode.BadGateway, failed.StatusCode);
        var session = await client.GetFromJsonAsync<SessionResponse>($"/api/sessions/{reply.SessionId}");
        Assert.Equal(2, session!.Messages.Count);
    }

    [Fact]
    public async Task Stream_emits_events_and_saves_the_turn()
    {
        _llm.Enqueue(ToolCall("get_weather", ("city", "Hanoi")));
        _llm.Enqueue(Text("Sunny in Hanoi."));
        using var app = CreateApp();
        var client = app.CreateClient();

        var response = await client.PostAsJsonAsync("/api/chat/stream", new { userId = "alice", message = "Weather?" });
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        var events = body.Split('\n').Where(l => l.StartsWith("event: ")).Select(l => l[7..].Trim()).ToList();
        Assert.Equal(["session", "tool", "delta", "done"], events);

        var sessionId = System.Text.RegularExpressions.Regex.Match(body, "\"sessionId\":\"(\\w+)\"").Groups[1].Value;
        var session = await client.GetFromJsonAsync<SessionResponse>($"/api/sessions/{sessionId}");
        Assert.Equal("Sunny in Hanoi.", session!.Messages[^1].Text);
    }

    [Fact]
    public async Task Stream_reports_a_rate_limit_as_such()
    {
        _llm.EnqueueFailure(new HttpRequestException("quota", null, HttpStatusCode.TooManyRequests));
        using var app = CreateApp();

        var response = await app.CreateClient()
            .PostAsJsonAsync("/api/chat/stream", new { userId = "alice", message = "hi" });
        var body = await response.Content.ReadAsStringAsync();

        Assert.Contains("event: error", body);
        Assert.Contains("rate limit", body);
    }

    [Fact]
    public async Task Chat_page_is_served_at_root()
    {
        using var app = CreateApp();

        var page = await app.CreateClient().GetStringAsync("/");

        Assert.Contains("<title>Agent Chat</title>", page);
    }

    [Theory]
    [InlineData("""{ "userId": "alice", "message": "" }""")]
    [InlineData("""{ "userId": "bad user!", "message": "hi" }""")]
    [InlineData("""{ "message": "hi" }""")]
    public async Task Invalid_requests_are_rejected(string json)
    {
        using var app = CreateApp();

        var response = await app.CreateClient().PostAsync(
            "/api/chat", new StringContent(json, System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(_llm.Requests);
    }

    [Fact]
    public async Task Misconfigured_provider_gives_503_while_health_stays_up()
    {
        using var app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("Llm:Provider", "nope");
            b.UseSetting("Agent:MemoryFile", "");
        });
        var client = app.CreateClient();

        var chat = await client.PostAsJsonAsync("/api/chat", new { userId = "alice", message = "hi" });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, chat.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
    }

    [Theory]
    [InlineData("7 / 2", "3.5")]
    [InlineData("1 / 0", "undefined")]
    [InlineData("Sum(x)", "Invalid expression")]
    [InlineData("2 +", "Could not evaluate")]
    [InlineData("99999999999 * 99999999999", "Could not evaluate")]
    public void Calculator_handles_edge_cases(string expression, string expected) =>
        Assert.Contains(expected, new AgentTools(TimeProvider.System).Calculate(expression));

    public void Dispose() => File.Delete(_memoryFile);

    private WebApplicationFactory<Program> CreateApp(params (string Key, string Value)[] settings) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Agent:MemoryFile", _memoryFile);
            foreach (var (key, value) in settings)
                builder.UseSetting(key, value);
            builder.ConfigureTestServices(services => services.AddSingleton<IChatClient>(_llm));
        });

    private static async Task<ChatReplyResponse> Chat(
        HttpClient client, string userId, string message, string? sessionId = null)
    {
        var response = await client.PostAsJsonAsync("/api/chat", new { userId, message, sessionId });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ChatReplyResponse>())!;
    }

    private static ChatMessage Text(string text) => new(ChatRole.Assistant, text);

    private static ChatMessage ToolCall(string name, params (string Key, object Value)[] arguments) =>
        new(ChatRole.Assistant,
        [
            new FunctionCallContent(
                Guid.NewGuid().ToString("N"), name, arguments.ToDictionary(a => a.Key, a => (object?)a.Value)),
        ]);

    private sealed class ScriptedChatClient : IChatClient
    {
        private readonly Queue<Func<ChatMessage>> _script = new();

        public List<(List<ChatMessage> Messages, ChatOptions? Options)> Requests { get; } = [];

        public void Enqueue(ChatMessage message) => _script.Enqueue(() => message);

        public void EnqueueFailure(Exception exception) => _script.Enqueue(() => throw exception);

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Requests.Add((messages.ToList(), options));
            return Task.FromResult(new ChatResponse(_script.Dequeue()()));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var response = await GetResponseAsync(messages, options, cancellationToken);
            foreach (var update in response.ToChatResponseUpdates())
                yield return update;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
