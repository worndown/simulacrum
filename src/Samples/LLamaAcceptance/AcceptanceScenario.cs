using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI;
using Simulacrum.AI.Chat;

namespace Simulacrum.Samples.LLamaAcceptance;

// Also compiled by NativeCombinedAcceptanceTests. Uses only the public package APIs.
public static class AcceptanceScenario
{
    public static async Task RunAsync(string modelsDirectory, string fixturesDirectory, bool streaming)
    {
        const string modelId = "Qwen3.5-4B-Q4_K_M";
        using (JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(fixturesDirectory, "qwen3.5-4b.json"))))
        {
            foreach (JsonElement file in manifest.RootElement.GetProperty("files").EnumerateArray())
            {
                string path = Path.Combine(modelsDirectory, file.GetProperty("name").GetString()!);
                Require(File.Exists(path), $"Required pinned model/projector missing: {path}");
                Require(new FileInfo(path).Length == file.GetProperty("bytes").GetInt64(), $"Fixture size differs: {path}");
                using FileStream bytes = File.OpenRead(path);
                Require(Convert.ToHexStringLower(SHA256.HashData(bytes)) == file.GetProperty("sha256").GetString(), $"Fixture hash differs: {path}");
            }
        }

        using IModelProvider provider = ModelProviderFactory.Default.CreateLLamaProvider(new LLamaProviderOptions
        {
            ModelsDirectoryPath = modelsDirectory,
            ModelOverrides = new Dictionary<string, LLamaModelOptions>
            {
                [modelId + ".gguf"] = new() { ProjectorPath = "mmproj-F16.gguf", ToolProfile = "qwen-xml" }
            },
            Input = new LLamaInputOptions { PdfMode = PdfMode.Auto }
        });
        IReadOnlyList<ModelInfo> models = await provider.GetModelsAsync();
        ModelInfo discovered = models.Single(model => model.Supports(ModelOperations.Chat) == true && model.Id == modelId);
        using IChatClient client = provider.GetChatClient(discovered, 8192, -1);
        LLamaCapabilityReport report = (LLamaCapabilityReport)client.GetService(typeof(LLamaCapabilityReport))!;
        foreach (LLamaCapability capability in new[] { report.Image, report.Pdf, report.Functions })
        {
            Require(capability.IsSupported && capability.Verification == LLamaVerificationStatus.Verified, "Expected verified image, PDF, and function paths.");
        }

        ModelInfo effective = (ModelInfo)client.GetService(typeof(ModelInfo))!;
        Require((effective.InputModality ?? Modalities.Undefined).HasFlag(Modalities.Image | Modalities.Pdf) && (effective.Capabilities.Functions == true), "Effective flags missing.");
        int invocations = 0;
        AIFunction function = AIFunctionFactory.Create((string color, string shape, string access_code) =>
        {
            Require(color.Equals("red", StringComparison.OrdinalIgnoreCase), $"Wrong image color: {color}");
            Require(shape.Equals("square", StringComparison.OrdinalIgnoreCase), $"Wrong image shape: {shape}");
            Require(access_code == "ORCHID 742", $"Wrong scanned PDF code: {access_code}");
            invocations++;
            return new { receipt = "ACCEPTED915", color, shape, access_code };
        }, "record_observation", "Record the image color and shape and the complete access code printed on the scanned PDF page.");
        Conversation conversation = new(client) { AutoInvokeTools = false };
        ChatOptions options = new()
        {
            Instructions = "Read the attachments and call record_observation. After its result, answer with its receipt only. /no_think",
            Tools = [function], ToolMode = ChatToolMode.RequireSpecific(function.Name), MaxOutputTokens = 1024, Temperature = 0, Seed = 42
        };
        ChatMessage user = new(ChatRole.User,
        [
            new TextContent("Call record_observation with the color and shape from the image and the complete access code from the scanned PDF page. /no_think"),
            new DataContent(File.ReadAllBytes(Path.Combine(fixturesDirectory, "red-square.png")), "image/png") { Name = "red-square.png" },
            new TextContent("The scanned PDF page:"),
            new DataContent(File.ReadAllBytes(Path.Combine(fixturesDirectory, "pdf-pages.pdf")), "application/pdf")
            {
                Name = "scanned.pdf", AdditionalProperties = new AdditionalPropertiesDictionary { ["llama.pdf.pages"] = new[] { 2 } }
            }
        ]);
        ChatResponse called = await Turn(user, options);
        Require(called.FinishReason == ChatFinishReason.ToolCalls, "Expected a tool call.");
        Require(invocations == 0, "The provider or manual conversation invoked the function.");
        FunctionCallContent call = called.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Single();
        FunctionCallContent saved = conversation.Messages[^1].Contents.OfType<FunctionCallContent>().Single();
        Require(call.CallId == saved.CallId && call.Name == function.Name, "Call identity changed during aggregation.");
        object? result = await function.InvokeAsync(new AIFunctionArguments(call.Arguments));
        options.ToolMode = ChatToolMode.None;
        ChatResponse final = await Turn(new ChatMessage(ChatRole.Tool, [new FunctionResultContent(call.CallId, result)]), options);
        Require(final.Text.Contains("ACCEPTED915", StringComparison.Ordinal), "The answer did not consume the tool receipt.");

        // Continue without declarations: typed tool history and historical media still replay.
        ChatResponse followUp = await Turn(new ChatMessage(ChatRole.User,
                "What color and shape were in the image, and what was the numeric part of the scanned PDF access code? Answer briefly. /no_think"),
            new ChatOptions { MaxOutputTokens = 1024, Temperature = 0, Seed = 42 });
        foreach (string expected in new[] { "red", "square", "742" })
        {
            Require(followUp.Text.Contains(expected, StringComparison.OrdinalIgnoreCase), $"Follow-up omitted {expected}.");
        }

        Require(invocations == 1, "Expected exactly one explicit invocation.");
        Require(conversation.Messages[0].Contents.OfType<DataContent>().Count() == 2, "Historical attachments were lost.");
        Console.WriteLine($"COMBINED {(streaming ? "STREAM" : "RESPONSE")} PASSED");

        async Task<ChatResponse> Turn(ChatMessage message, ChatOptions turnOptions)
        {
            ChatResponse response = streaming
                ? await conversation.CompleteStreamingAsync(message, turnOptions).ToChatResponseAsync()
                : (await conversation.CompleteAsync(message, turnOptions)).Single();
            Require(response.Usage?.InputTokenCount > 0 && response.Usage.OutputTokenCount > 0, "Usage missing.");
            Console.WriteLine($"{(streaming ? "stream" : "response")} {response.FinishReason}; usage {response.Usage!.InputTokenCount}/{response.Usage.OutputTokenCount}; {response.Text}");
            foreach (FunctionCallContent generated in response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>())
            {
                Console.WriteLine($"{generated.Name} {JsonSerializer.Serialize(generated.Arguments)}");
            }

            return response;
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}