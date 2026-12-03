using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Core.Utilities;
using Simulacrum.AI.Integration.Tests.Tools;

namespace Simulacrum.AI.Integration.Tests.Conversations;

internal sealed class ConversationTools(RecordingChatClient client)
{
    public const string Today = "2026-05-19";
    public const string Tomorrow = "2026-05-20";
    public const double Latitude = 47.5301;
    public const double Longitude = -122.0326;
    public string TodayReceipt { get; } = "ORCHID742";
    public string TomorrowReceipt { get; } = "MAPLE381";
    public List<Invocation> Invocations { get; } = [];
    public Action? CancelInsideTool { get; set; }

    public IList<AITool> Functions => [this.Wrap(new LocationTool()), this.Wrap(new DateTimeTool()), this.Wrap(new WeatherTool())];

    public async Task<FunctionResultContent> InvokeAsync(FunctionCallContent call, CancellationToken token)
    {
        AIFunction function = this.Functions.OfType<AIFunction>().Single(f => f.Name == call.Name);
        return new FunctionResultContent(call.CallId, await function.InvokeAsync(new AIFunctionArguments(call.Arguments), token));
    }

    private AIFunction Wrap(AIFunctionDeclaration declaration) => new Executable(declaration, (arguments, token) =>
    {
        FunctionCallContent call = client.Responses.Last().Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>()
            .First(c => c.Name == declaration.Name && JsonUtil.ToJsonSchemaElement(c.Arguments).GetRawText() == JsonUtil.ToJsonSchemaElement(arguments).GetRawText());
        JsonElement json = JsonUtil.ToJsonSchemaElement(arguments);
        object? result = null;
        string? error = null;
        try
        {
            Assert.IsTrue(JsonUtil.IsValidAgainstSchema(declaration.JsonSchema, json), $"Invalid arguments for {declaration.Name}: {json}");
            this.CancelInsideTool?.Invoke();
            token.ThrowIfCancellationRequested();
            result = declaration.Name switch
            {
                "get_location" => new LocationInfo { City = "Issaquah", Region = "Washington", RegionCode = "WA", Country = "United States", CountryCode = "US", Latitude = Latitude, Longitude = Longitude },
                "get_datetime" => new { date = Today, time = "12:00:00", timezone = "America/Los_Angeles" },
                "weather_info" => this.Weather(json),
                _ => throw new AssertFailedException($"Unknown tool {declaration.Name}")
            };

            // Structured JSON also preserves the result when an adapter renders it via ToString().
            result = JsonSerializer.SerializeToElement(result);
            return ValueTask.FromResult<object?>(result);
        }
        catch (Exception exception)
        {
            error = exception.ToString();
            throw;
        }
        finally
        {
            this.Invocations.Add(new Invocation(declaration.Name, call.CallId, json, result, error));
        }
    });

    private object Weather(JsonElement arguments)
    {
        HashSet<string> availableResults = client.Requests[^1].Messages.SelectMany(m => m.Contents)
            .OfType<FunctionResultContent>().Select(r => r.CallId).ToHashSet();
        foreach (string dependency in new[] { "get_location", "get_datetime" })
        {
            Assert.IsTrue(this.Invocations.Any(i => i.Name == dependency && i.Error is null && availableResults.Contains(i.CallId)),
                $"Weather requires a {dependency} result in the model's outbound history.");
        }

        Assert.AreEqual(Latitude, arguments.GetProperty("latitude").GetDouble(), 0.000001);
        Assert.AreEqual(Longitude, arguments.GetProperty("longitude").GetDouble(), 0.000001);
        string? date = arguments.GetProperty("date").GetString();
        Assert.IsTrue(date is Today or Tomorrow, $"Unexpected weather date {date}");
        return new { date, latitude = Latitude, longitude = Longitude, condition = date == Today ? "Cloudy" : "Sunny", temperature_c = date == Today ? 16 : 21, receipt_code = date == Today ? this.TodayReceipt : this.TomorrowReceipt };
    }

    internal sealed record Invocation(string Name, string CallId, JsonElement Arguments, object? Result, string? Error);

    private sealed class Executable(AIFunctionDeclaration declaration, Func<AIFunctionArguments, CancellationToken, ValueTask<object?>> invoke) : AIFunction
    {
        public override string Name => declaration.Name;
        public override string Description => declaration.Description;
        public override JsonElement JsonSchema => declaration.JsonSchema;
        protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken) => invoke(arguments, cancellationToken);
    }
}