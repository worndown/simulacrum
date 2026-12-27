using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Core.Extensions;
using Simulacrum.AI.Core.Utilities;
using Simulacrum.AI.Clients.Anthropic.Messages;
using Simulacrum.AI.Integration.Tests.Tools;

namespace Simulacrum.AI.Integration.Tests;

public abstract class IntegrationTestsBase
{
    protected const string InstructionsMarker = "SIMULACRUM_INSTRUCTIONS_OK";
    protected const string SystemMessageMarker = "SIMULACRUM_SYSTEM_OK";

    internal readonly TestResources Resources = new();

    protected static void AssertInstructionPrefix(string text, string marker)
        => Assert.IsTrue(text.TrimStart().StartsWith(marker, StringComparison.Ordinal),
            $"Expected the response to begin with '{marker}'. Actual response: {text}");

    protected static void AssertFunctionArgumentsMatchSchema(FunctionCallContent call, AIFunctionDeclaration declaration)
    {
        JsonElement arguments = JsonUtil.ToJsonSchemaElement(call.Arguments);
        Assert.IsTrue(JsonUtil.IsValidAgainstSchema(declaration.JsonSchema, arguments),
            $"Arguments for '{call.Name}' do not match its schema: {arguments}");
    }

    protected static void AssertWeatherArguments(FunctionCallContent call, string date, LocationInfo location)
    {
        JsonElement arguments = JsonUtil.ToJsonSchemaElement(call.Arguments);
        Assert.AreEqual(date, arguments.GetProperty("date").GetString());
        Assert.AreEqual(JsonValueKind.Number, arguments.GetProperty("latitude").ValueKind);
        Assert.AreEqual(JsonValueKind.Number, arguments.GetProperty("longitude").ValueKind);
        Assert.AreEqual(location.Latitude, arguments.GetProperty("latitude").GetDouble(), 0.000001);
        Assert.AreEqual(location.Longitude, arguments.GetProperty("longitude").GetDouble(), 0.000001);
    }

    protected static void AssertWeatherResult(string text)
    {
        StringAssert.Contains(text, "cloudy", StringComparison.OrdinalIgnoreCase);
        Assert.IsTrue(Regex.IsMatch(text, @"\b16\b"),
            $"Expected the returned temperature of 16 degrees Celsius. Actual response: {text}");
    }

    protected static void AssertValidCitationsWhenReturned(ChatMessage message)
    {
        // Live searches do not guarantee citations. Scripted response tests verify that
        // known provider citations cannot disappear during conversion or aggregation.
        AIAnnotation[] annotations = message.Contents.OfType<TextContent>()
            .SelectMany(content => content.Annotations ?? []).ToArray();
        if (annotations.Length == 0)
        {
            return;
        }

        CitationAnnotation[] citations = annotations.OfType<CitationAnnotation>().ToArray();
        Assert.IsTrue(citations.Length > 0, "Expected citation annotations when search annotations are returned.");
        foreach (CitationAnnotation citation in citations)
        {
            Assert.IsTrue(citation.Url is { IsAbsoluteUri: true } || !string.IsNullOrWhiteSpace(citation.FileId),
                "Expected a citation to identify an absolute URL or a file.");
        }
    }

    /// <summary>
    /// Creates chat client using specified provider and model.
    /// </summary>
    /// <param name="provider">Requested provider.</param>
    /// <param name="modelId">Requested model id.</param>
    /// <returns>IChatClient instance.</returns>
    protected Task<IChatClient> CreateChatClientAsync(Provider provider, string modelId)
    {
        using IModelProvider aiProvider = ModelProviderFactory.Default.CreateProvider(provider);
        return Task.FromResult(aiProvider.GetChatClient(modelId));
    }

    // The integration scenarios choose a budget explicitly for their Messages requests.
    protected static ChatOptions? RequestOptions(IChatClient client, ChatOptions? options)
    {
        if (client is not AnthropicMessagesChatClient)
        {
            return options;
        }

        ChatOptions request = options?.Clone() ?? new();
        request.MaxOutputTokens ??= 4096;
        return request;
    }
}
