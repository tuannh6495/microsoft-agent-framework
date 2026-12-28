using System.ClientModel;
using Microsoft.Extensions.AI;

namespace AgentApi.Agents;

public sealed class LlmNotConfiguredException(string message) : Exception(message);

public static class ChatClientFactory
{
    public static IChatClient Create(LlmOptions options) => options.Provider.ToUpperInvariant() switch
    {
        "GEMINI" => CreateGemini(options),
        "OPENAI" => CreateOpenAI(options),
        _ => throw new LlmNotConfiguredException($"Unknown Llm:Provider '{options.Provider}'."),
    };

    // The native SDK round-trips the thought signatures Gemini requires for tool calls.
    private static IChatClient CreateGemini(LlmOptions options)
    {
        var apiKey = RequireKey(options.ApiKey, "GEMINI_API_KEY");
        var http = string.IsNullOrWhiteSpace(options.Endpoint)
            ? null
            : new Google.GenAI.Types.HttpOptions { BaseUrl = options.Endpoint };

        return new Google.GenAI.Client(vertexAI: false, apiKey: apiKey, httpOptions: http)
            .AsIChatClient(options.Model);
    }

    private static IChatClient CreateOpenAI(LlmOptions options)
    {
        var apiKey = RequireKey(options.ApiKey, "OPENAI_API_KEY");
        var clientOptions = new OpenAI.OpenAIClientOptions();
        if (!string.IsNullOrWhiteSpace(options.Endpoint))
            clientOptions.Endpoint = new Uri(options.Endpoint);

        return new OpenAI.Chat.ChatClient(options.Model, new ApiKeyCredential(apiKey), clientOptions)
            .AsIChatClient();
    }

    private static string RequireKey(string? configured, string environmentVariable)
    {
        var key = string.IsNullOrWhiteSpace(configured)
            ? Environment.GetEnvironmentVariable(environmentVariable)
            : configured;

        return string.IsNullOrWhiteSpace(key)
            ? throw new LlmNotConfiguredException(
                $"No API key. Set Llm:ApiKey (user secrets) or the {environmentVariable} environment variable.")
            : key;
    }
}
