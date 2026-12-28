using AgentApi;
using AgentApi.Agents;
using AgentApi.Endpoints;
using AgentApi.Memory;
using AgentApi.Middleware;
using AgentApi.Sessions;
using AgentApi.Tools;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<LlmOptions>(builder.Configuration.GetSection("Llm"));
builder.Services.AddOptions<AgentOptions>()
    .Bind(builder.Configuration.GetSection("Agent"))
    .Validate(o => o.MaxHistoryMessages > 0 && o.SessionIdleMinutes > 0, "Agent limits must be positive.")
    .ValidateOnStart();

builder.Services.AddSingleton(TimeProvider.System);
// Created on first use, so a missing key yields a 503 instead of a crash at startup.
builder.Services.AddSingleton<IChatClient>(sp =>
    ChatClientFactory.Create(sp.GetRequiredService<IOptions<LlmOptions>>().Value));
builder.Services.AddSingleton<AgentTools>();
builder.Services.AddSingleton<UserMemoryStore>();
builder.Services.AddSingleton<SessionStore>();
builder.Services.AddSingleton<IAgentService, AgentService>();

builder.Services.AddValidation();
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddHealthChecks();

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapOpenApi();
app.MapScalarApiReference();
app.MapHealthChecks("/health");
app.MapAgent();

app.Run();
