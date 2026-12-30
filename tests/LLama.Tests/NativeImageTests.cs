using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LLama;
using LLama.Common;
using LLama.Native;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core;
using Simulacrum.AI.Core.Utilities;
using Simulacrum.AI.Providers.LLama;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("NativeIntegration")]
public sealed class NativeImageTests
{
    private const string FixtureModelId = "Qwen3.5-4B-Q4_K_M";
    private static IModelProvider provider = null!;
    private static IChatClient client = null!;
    private static string FixtureDirectory = null!;

    [ClassInitialize]
    public static async Task Initialize(TestContext _)
    {
        Util.ConfigureLogging();
        FixtureDirectory = FindFixtureDirectory();
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "qwen3.5-4b.json")));
        foreach (JsonElement file in manifest.RootElement.GetProperty("files").EnumerateArray())
        {
            string path = Path.Combine(FixtureDirectory, file.GetProperty("name").GetString()!);
            Assert.IsTrue(File.Exists(path), $"Required pinned native fixture missing: {path}. Place the matching model/projector files together under LLAMA_MODELS_PATH, or set LLAMA_VISION_FIXTURE_PATH; see Fixtures/qwen3.5-4b.json.");
            Assert.AreEqual(file.GetProperty("bytes").GetInt64(), new FileInfo(path).Length);
            using FileStream stream = File.OpenRead(path);
            Assert.AreEqual(file.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(stream)));
        }

        provider = ModelProviderFactory.Default.CreateLLamaProvider(new LLamaProviderOptions
        {
            ModelsDirectoryPath = FixtureDirectory,
            ModelOverrides = new Dictionary<string, LLamaModelOptions>
            {
                [FixtureModelId + ".gguf"] = new() { ProjectorPath = "mmproj-F16.gguf" }
            }
        });
        try
        {
            await provider.GetModelsAsync(refresh: true);
            client = provider.GetChatClient((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single(model => model.Id == FixtureModelId), 8192, -1);
        }
        catch
        {
            provider.Dispose();
            throw;
        }
    }

    [ClassCleanup]
    public static void Cleanup()
    {
        client?.Dispose();
        provider?.Dispose();
    }

    [TestMethod]
    public async Task VisionClient_GeneratesTextWithFreshContext()
    {
        ChatResponse response = await Respond([new ChatMessage(ChatRole.User, "Say hello. /no_think")], false);
        Console.WriteLine($"Text raw: {response.Messages[0].RawRepresentation}; usage: {response.Usage?.OutputTokenCount}");
        StringAssert.Contains(response.Text.ToLowerInvariant(), "hello");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task KnownImage_IsDescribed(bool streaming)
    {
        ChatResponse response = await Respond([
            new ChatMessage(ChatRole.User,
                [new TextContent("Describe the shape and its color in this image. Answer briefly. /no_think"), Image("red-square.png")])
        ], streaming);
        Console.WriteLine(response.Text);
        Console.WriteLine($"Raw: {response.Messages[0].RawRepresentation}; usage: {response.Usage?.InputTokenCount}/{response.Usage?.OutputTokenCount}; finish: {response.FinishReason}");
        StringAssert.Contains(response.Text.ToLowerInvariant(), "red");
        StringAssert.Contains(response.Text.ToLowerInvariant(), "square");
        Assert.IsGreaterThan(100L, response.Usage!.InputTokenCount!.Value);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        LLamaCapabilityReport report = (LLamaCapabilityReport)client.GetService(typeof(LLamaCapabilityReport))!;
        Assert.IsTrue(report.Image.IsSupported);
        Assert.AreEqual(LLamaVerificationStatus.Verified, report.Image.Verification);
        Assert.AreEqual(Modalities.Text | Modalities.Image | Modalities.Pdf, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single(model => model.Id == FixtureModelId).InputModality);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MultipleImages_AreAcceptedAndReplayedInHistory(bool streaming)
    {
        ChatMessage first = new(ChatRole.User,
        [
            new TextContent("What shape and color are in the first image and in the second image? Answer briefly. /no_think"),
            Image("red-square.png"), new TextContent("Second image:"), Image("blue-circle.png")
        ]);
        ChatResponse initial = await Respond([first], streaming);
        Console.WriteLine(initial.Text);
        foreach (string expected in new[] { "red", "square", "blue", "circle" })
        {
            StringAssert.Contains(initial.Text.ToLowerInvariant(), expected);
        }

        ChatResponse continuation = await Respond([
            first, initial.Messages[0],
            new ChatMessage(ChatRole.User, "Which image contains the circle, the first or the second? State its color too. /no_think")
        ], streaming);
        Console.WriteLine(continuation.Text);
        StringAssert.Contains(continuation.Text.ToLowerInvariant(), "second");
        StringAssert.Contains(continuation.Text.ToLowerInvariant(), "blue");
        Assert.IsGreaterThan(initial.Usage!.InputTokenCount!.Value, continuation.Usage!.InputTokenCount!.Value);
    }

    [TestMethod]
    public async Task IncompatibleProjector_FailsClearlyDuringClientCreation()
    {
        using IModelProvider text = ModelProviderFactory.Default.CreateProvider(Provider.LLama);
        await text.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        ModelInfo model = (await text.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single(m => m.Id == "Llama-3.2-3B-Instruct-BF16");
        Dictionary<string, object> properties = model.Properties!.ToDictionary();
        properties["llama.options"] = new LLamaModelOptions { ProjectorPath = Path.Combine(FixtureDirectory, "mmproj-F16.gguf") };
        ModelInfo incompatible = new ModelInfo(model.Id)
        {
            Publisher = model.Publisher,
            Name = model.Name,
            MaxOutputTokens = model.MaxOutputTokens,
            ContextLength = model.ContextLength!.Value,
            InputModality = model.InputModality,
            OutputModality = model.OutputModality,
            Properties = properties,
            Capabilities = new ModelCapabilities { Chat = true, Functions = model.Capabilities.Functions },
            Reasoning = ReasoningCapabilities.None
        };
        InvalidOperationException exception = Assert.ThrowsExactly<InvalidOperationException>(() => new LLamaChatClient(incompatible, 4096));
        Assert.IsNotNull(exception.InnerException);
        StringAssert.Contains(exception.Message, "matching model/projector pair");
        StringAssert.Contains(exception.Message, "mmproj-F16.gguf");
    }

    [TestMethod]
    public void MtmdText_MatchesVocabularyWithoutImplicitBosEosOrNul()
    {
        using LLamaWeights vocabulary = LLamaWeights.LoadFromFile(new ModelParams(Path.Combine(FixtureDirectory, "Qwen3.5-4B-Q4_K_M.gguf"))
            { VocabOnly = true, GpuLayerCount = 0, LoadMTP = false });
        MtmdContextParams parameters = MtmdContextParams.Default();
        parameters.UseGpu = false;
        parameters.Warmup = false;
        using MtmdWeights projector = MtmdWeights.LoadFromFile(Path.Combine(FixtureDirectory, "mmproj-F16.gguf"), vocabulary, parameters);
        foreach (int length in new[] { 1, 80, 260, 600 })
        {
            string prompt = "<|im_start|>user\n東京 😀 " + new string('x', length) + "<|im_end|>\n<|im_start|>assistant\n";
            using SafeMtmdInputChunks chunks = LLamaMtmdTokenizer.Tokenize(projector, prompt, []);
            using SafeMtmdInputChunk chunk = SafeMtmdInputChunk.Wrap(chunks.GetChunkPtr(0))!;
            int[] expected = vocabulary.NativeHandle.Tokenize(prompt, addBos: false, special: true, Encoding.UTF8).Select(t => (int)t).ToArray();
            CollectionAssert.AreEqual(expected, chunk.GetTextTokensSpan().ToArray());
            Assert.AreEqual((ulong)expected.Length, chunks.CountTokens());
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ScannedPdf_IsUnderstoodAndReplayedInHistory(bool streaming)
    {
        ChatMessage first = new(ChatRole.User, [
            new TextContent("Transcribe all the text visible on the scanned PDF page, exactly as printed. /no_think"),
            PdfTestSupport.Pdf(new[] { 2 }, PdfTestSupport.Fixture())
        ]);
        ChatResponse response = await Respond([first], streaming);
        Console.WriteLine($"Scanned PDF: {response.Text}; usage: {response.Usage?.InputTokenCount}/{response.Usage?.OutputTokenCount}; finish: {response.FinishReason}");
        StringAssert.Contains(response.Text.ToUpperInvariant(), "ORCHID");
        StringAssert.Contains(response.Text, "742");
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        ChatResponse continuation = await Respond([first, response.Messages[0], new ChatMessage(ChatRole.User, "What is the numeric part of the access code? /no_think")], streaming);
        StringAssert.Contains(continuation.Text, "742");
        Console.WriteLine($"PDF continuation: {continuation.Text}");
        LLamaCapabilityReport report = (LLamaCapabilityReport)client.GetService(typeof(LLamaCapabilityReport))!;
        Assert.IsTrue(report.Pdf.IsSupported);
        Assert.AreEqual(LLamaVerificationStatus.Verified, report.Pdf.Verification);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PdfChart_IsUnderstoodFromRenderedBarHeights(bool streaming)
    {
        ChatResponse response = await Respond([
            new ChatMessage(ChatRole.User,
            [
                new TextContent("Which fruit has the tallest bar in this chart? State the fruit and the color of its bar. /no_think"),
                PdfTestSupport.Pdf(new[] { 3 }, PdfTestSupport.Fixture())
            ])
        ], streaming);
        Console.WriteLine($"PDF chart: {response.Text}; usage: {response.Usage?.InputTokenCount}/{response.Usage?.OutputTokenCount}; finish: {response.FinishReason}");
        StringAssert.Contains(response.Text.ToLowerInvariant(), "banana");
        StringAssert.Contains(response.Text.ToLowerInvariant(), "blue");
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
    }

    private static string FindFixtureDirectory()
    {
        string? root = SystemUtil.GetEnvironmentVariableValue("LLAMA_VISION_FIXTURE_PATH")
                       ?? SystemUtil.GetEnvironmentVariableValue(LLamaModelProvider.ModelsPathEnvVar);
        Assert.IsFalse(string.IsNullOrWhiteSpace(root), "Set LLAMA_MODELS_PATH to your models directory, or LLAMA_VISION_FIXTURE_PATH to the pinned vision fixture directory.");
        Assert.IsTrue(Directory.Exists(root), $"Native fixture search directory does not exist: {root}");
        string[] models = Directory.EnumerateFiles(root!, FixtureModelId + ".gguf", new EnumerationOptions
        {
            RecurseSubdirectories = true, MatchCasing = MatchCasing.CaseInsensitive
        }).Take(2).ToArray();
        Assert.HasCount(1, models, $"Expected one {FixtureModelId}.gguf under '{root}'. Set LLAMA_VISION_FIXTURE_PATH to the desired model/projector directory if the model is missing or duplicated.");
        return Path.GetDirectoryName(Path.GetFullPath(models[0]))!;
    }

    private static DataContent Image(string name) => new(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name)), "image/png") { Name = name };

    private static async Task<ChatResponse> Respond(ChatMessage[] messages, bool streaming)
    {
        ChatOptions options = new() { MaxOutputTokens = 2048, Temperature = 0.7f, TopP = 0.8f, TopK = 20, Seed = 42 };
        if (!streaming)
        {
            return await client.GetResponseAsync(messages, options);
        }

        List<ChatResponseUpdate> updates = [];
        await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync(messages, options))
        {
            updates.Add(update);
        }

        return updates.ToChatResponseWithRawRepresentation();
    }
}
