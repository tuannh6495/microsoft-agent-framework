using System.ComponentModel;
using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace AgentApi.Tools;

public sealed partial class AgentTools(TimeProvider clock)
{
    public IList<AITool> All() =>
    [
        AIFunctionFactory.Create(GetCurrentTime, "get_current_time"),
        AIFunctionFactory.Create(Calculate, "calculate"),
        AIFunctionFactory.Create(GetWeather, "get_weather"),
    ];

    [Description("Gets the current date and time in a time zone.")]
    public string GetCurrentTime(
        [Description("IANA time zone id, e.g. 'Asia/Ho_Chi_Minh' or 'Asia/Tokyo'.")] string timeZone = "UTC")
    {
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var zone))
            return $"Unknown time zone '{timeZone}'. Use an IANA id.";

        var now = TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zone);
        return now.ToString("yyyy-MM-dd HH:mm:ss zzz (dddd)", CultureInfo.InvariantCulture);
    }

    [Description("Evaluates an arithmetic expression using + - * / % and parentheses.")]
    public string Calculate([Description("Expression, e.g. '(12.5 + 3) * 4'.")] string expression)
    {
        // The whitelist keeps DataTable.Compute away from its function and column syntax.
        if (expression.Length > 200 || !ArithmeticOnly().IsMatch(expression))
            return "Invalid expression: only digits, + - * / % . ( ) and spaces are allowed.";

        try
        {
            using var table = new DataTable { Locale = CultureInfo.InvariantCulture };
            var result = Convert.ToString(table.Compute(expression, null), CultureInfo.InvariantCulture);
            return result is null or "" or "∞" or "-∞" or "Infinity" or "-Infinity" or "NaN"
                ? "The result is undefined."
                : result;
        }
        catch (Exception ex) when (ex is EvaluateException or SyntaxErrorException or ArithmeticException)
        {
            return $"Could not evaluate the expression: {ex.Message}";
        }
    }

    [Description("Gets today's weather for a city. The data is simulated demo data.")]
    public string GetWeather([Description("City name.")] string city)
    {
        // Deterministic mock: swap for a real weather API when one is needed.
        var seed = city.Trim().ToUpperInvariant().Sum(c => c);
        string[] conditions = ["sunny", "cloudy", "rainy", "windy"];
        return $"{city}: {conditions[seed % conditions.Length]}, {18 + seed % 15}°C (simulated data).";
    }

    [GeneratedRegex(@"^[0-9+\-*/%(). ]+$")]
    private static partial Regex ArithmeticOnly();
}
