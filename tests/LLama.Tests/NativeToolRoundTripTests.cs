using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("NativeIntegration")]
public sealed class NativeToolRoundTripTests
{
    [TestMethod]
    [DataRow("qwen-json", "Qwen3-1.7B-Q8_0")]
    [DataRow("qwen-xml", "Qwen3.5-4B-Q4_K_M")]
    [DataRow("llama3-json", "Llama-3.2-3B-Instruct-BF16")]
    [DataRow("gpt-oss-harmony", "gpt-oss-20b-BF16")]
    public async Task MatchingModel_CompletesNativeToolRoundTrip(string profile, string modelId)
    {
        Util.ConfigureLogging();
        using IModelProvider catalog = ModelProviderFactory.Default.CreateProvider(Provider.LLama);
        await catalog.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        IModelInfo descriptor = (await catalog.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).Single(m => m.Id == modelId);
        string path = (string)descriptor.Properties!["path"];
        string manifestPath = NativeFunctionTests.Fixture("models.json");
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
        JsonElement fixture = manifest.RootElement.EnumerateArray().Single(f => f.GetProperty("profile").GetString() == profile);
        Assert.AreEqual(fixture.GetProperty("bytes").GetInt64(), new FileInfo(path).Length);
        using (FileStream stream = File.OpenRead(path))
        {
            Assert.AreEqual(fixture.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(stream)), "Native tool fixture revision differs from the pinned manifest.");
        }

        using IModelProvider provider = ModelProviderFactory.Default.CreateLLamaProvider(new LLamaProviderOptions
        {
            ModelsDirectoryPath = Path.GetDirectoryName(path),
            ModelOverrides = new Dictionary<string, LLamaModelOptions> { [path] = new() { ToolProfile = profile, EnableVision = false } }
        });
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        using IChatClient client = provider.GetChatClient((await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).Single(m => m.Id == modelId), 8192, -1);
        LLamaCapabilityReport report = (LLamaCapabilityReport)client.GetService(typeof(LLamaCapabilityReport))!;
        Assert.IsTrue(report.Functions.IsSupported);
        Assert.AreEqual(LLamaVerificationStatus.Verified, report.Functions.Verification);
        int invocations = 0;
        AIFunction function = AIFunctionFactory.Create((string city) =>
        {
            invocations++;
            Assert.AreEqual("Seattle", city);
            return new { city, condition = "rain", temperature_c = 17, verification_code = "ORCHID742" };
        }, "weather", "Get the current weather and verification code for a city. Use this tool to obtain current weather.");
        foreach (bool streaming in new[] { false, true })
        {
            List<ChatMessage> history =
            [
                new(ChatRole.System, "Use weather for current weather questions. A function call must follow the declared protocol exactly, with no Markdown, commentary, semicolon, or suffix. After receiving the result, answer with its verification code."),
                new(ChatRole.User, "What is the current weather in Seattle? Include the verification code from the tool result.")
            ];
            ChatOptions options = new() { Tools = [function], MaxOutputTokens = 768, Temperature = 0, Seed = 42 };
            int priorInvocations = invocations;
            ChatResponse callResponse = await Respond(history, options, streaming);
            Assert.AreEqual(ChatFinishReason.ToolCalls, callResponse.FinishReason);
            FunctionCallContent call = callResponse.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Single();
            Assert.AreEqual("weather", call.Name);
            Assert.AreEqual("Seattle", call.Arguments!["city"]);
            Assert.AreEqual(priorInvocations, invocations, "The provider must not invoke functions.");
            object? result = await function.InvokeAsync(new AIFunctionArguments(call.Arguments));
            history.AddRange(callResponse.Messages);
            history.Add(new ChatMessage(ChatRole.Tool, [new FunctionResultContent(call.CallId, result)]));
            options.ToolMode = ChatToolMode.None;
            ChatResponse final = await Respond(history, options, streaming);
            if (profile == "llama3-json")
            {
                StringAssert.Contains(final.Text.ToLowerInvariant(), "rain", "The answer must consume the weather result.");
                StringAssert.Contains(final.Text, "17", "The answer must consume the tool's temperature.");
                history.AddRange(final.Messages);
                history.Add(new ChatMessage(ChatRole.User, "What verification code did the weather tool return? Answer with the code only."));
                ChatResponse code = await Respond(history, options, streaming);
                StringAssert.Contains(code.Text, "ORCHID742", "Tool history must retain every structured result field for follow-up questions.");
            }
            else
            {
                StringAssert.Contains(final.Text, "ORCHID742", "The final answer must consume the correlated structured result.");
            }

            Assert.AreEqual(ChatFinishReason.Stop, final.FinishReason);
            Assert.IsFalse(final.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Any());
            foreach (ChatToolMode mode in new ChatToolMode[] { ChatToolMode.RequireAny, ChatToolMode.RequireSpecific("weather") })
            {
                options.ToolMode = mode;
                ChatResponse forced = await Respond(history.Take(2), options, streaming);
                Assert.AreEqual(ChatFinishReason.ToolCalls, forced.FinishReason);
                Assert.AreEqual("Seattle", forced.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Single().Arguments!["city"]);
            }
        }

        async Task<ChatResponse> Respond(IEnumerable<ChatMessage> messages, ChatOptions options, bool streaming)
        {
            ChatResponse response;
            try
            {
                response = streaming
                    ? await client.GetStreamingResponseAsync(messages, options).ToChatResponseAsync()
                    : await client.GetResponseAsync(messages, options);
            }
            catch (SimulacrumChatException exception)
            {
                Console.WriteLine($"Rejected {profile} raw: {exception.Data[LLamaConverter.RawResponseProperty]}");
                throw;
            }

            Console.WriteLine($"{profile} {(streaming ? "stream" : "response")} {options.ToolMode}: {response.Messages[0].RawRepresentation ?? response.Messages[0].AdditionalProperties?.GetValueOrDefault(LLamaConverter.RawResponseProperty)}; usage {response.Usage?.InputTokenCount}/{response.Usage?.OutputTokenCount}; finish {response.FinishReason}");
            return response;
        }
    }
}