using System.ClientModel;
using AgentApi.Agents;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace AgentApi.Middleware;

internal sealed class ApiExceptionHandler(IProblemDetailsService problems, ILogger<ApiExceptionHandler> logger)
    : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var (status, detail) = Describe(exception);

        if (status == 0)
            return false;

        logger.LogWarning(exception, "Request failed with {Status}", status);
        httpContext.Response.StatusCode = status;
        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = new ProblemDetails { Status = status, Detail = detail },
        });
    }

    /// <summary>Maps a known failure to what the client may see; status 0 means unknown.</summary>
    internal static (int Status, string Detail) Describe(Exception exception) => exception switch
    {
        // Malformed bodies throw in Development; keep their 4xx instead of a 500.
        BadHttpRequestException e => (e.StatusCode, "The request is invalid."),
        SessionNotFoundException => (StatusCodes.Status404NotFound, exception.Message),
        LlmNotConfiguredException => (StatusCodes.Status503ServiceUnavailable, exception.Message),
        Google.GenAI.ClientError e => Upstream(e.StatusCode),
        Google.GenAI.ServerError e => Upstream(e.StatusCode),
        ClientResultException e => Upstream(e.Status),
        HttpRequestException e => Upstream((int?)e.StatusCode ?? 0),
        _ => (0, string.Empty),
    };

    // Provider messages stay in the log; they can contain request details.
    private static (int, string) Upstream(int providerStatus) =>
        providerStatus == StatusCodes.Status429TooManyRequests
            ? (StatusCodes.Status429TooManyRequests, "The language model rate limit was reached. Retry later.")
            : (StatusCodes.Status502BadGateway, "The language model request failed.");
}
