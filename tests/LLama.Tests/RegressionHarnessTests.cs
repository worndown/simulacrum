using System.Net;
using System.Reflection;
using LLama.Abstractions;
using LLama.Native;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class RegressionHarnessTests
{
    internal static int NativeInitializationAttempts;
    private static bool Offline => Environment.GetEnvironmentVariable("LLAMA_TEST_OFFLINE") == "1";

    [AssemblyInitialize]
    public static void Initialize(TestContext _)
    {
        if (!Offline)
        {
            return;
        }

        NativeLibraryConfig.All.WithSelectingPolicy(new RejectNativeLibraries());
        HttpClient.DefaultProxy = new RejectNetworkRequests();

        // Nonempty placeholders also prevent SystemUtil's user/machine environment fallback.
        foreach (string key in new[]
                 {
                     "OPENAI_API_KEY", "AZURE_OPENAI_API_KEY", "GEMINI_API_KEY", "ANTHROPIC_API_KEY",
                     "ANTHROPIC_AUTH_TOKEN", "DEEPSEEK_API_KEY"
                 })
        {
            Environment.SetEnvironmentVariable(key, "offline-credentials-unavailable");
        }

        Environment.SetEnvironmentVariable("LLAMA_MODELS_PATH", "__offline_models_unavailable__");
        Environment.SetEnvironmentVariable("LLAMA_VISION_FIXTURE_PATH", "__offline_vision_fixture_unavailable__");
        Environment.SetEnvironmentVariable("LLAMA_EMBEDDING_MODEL_PATH", "__offline_embedding_fixture_unavailable__");
        Environment.SetEnvironmentVariable("LLAMA_RERANKING_MODEL_PATH", "__offline_reranking_fixture_unavailable__");
    }

    [AssemblyCleanup]
    public static void Cleanup()
    {
        if (!Offline)
        {
            return;
        }

        Assert.IsFalse(NativeLibraryConfig.LLama.LibraryHasLoaded, "Offline tests attempted to load llama.cpp.");
        Assert.IsFalse(NativeLibraryConfig.Mtmd.LibraryHasLoaded, "Offline tests attempted to load MTMD.");
        Assert.AreEqual(0, NativeInitializationAttempts, "Offline tests attempted native initialization.");
    }

    [TestMethod]
    public void ConcreteTestClasses_HaveExactlyOneExecutionCategory()
    {
        Type[] classes = typeof(RegressionHarnessTests).Assembly.GetTypes()
            .Where(type => !type.IsAbstract && type.IsDefined(typeof(TestClassAttribute), inherit: true)).ToArray();
        Assert.IsNotEmpty(classes);
        foreach (Type type in classes)
        {
            string[] categories = type.GetCustomAttributes<TestCategoryAttribute>(inherit: true)
                .SelectMany(attribute => attribute.TestCategories).Distinct().ToArray();
            Assert.HasCount(1, categories, type.FullName);
            Assert.IsTrue(categories[0] is "Unit" or "NativeIntegration", type.FullName);
        }
    }

    [TestMethod]
    public async Task OfflineGuard_RejectsHttpRequests()
    {
        if (!Offline)
        {
            Assert.Inconclusive("This guard requires LLAMA_TEST_OFFLINE=1; run with offline.runsettings.");
        }

        using HttpClient client = new();
        await Assert.ThrowsExactlyAsync<NotSupportedException>(() =>
            client.GetAsync("https://offline-regression.invalid/"));
    }

    private sealed class RejectNativeLibraries : INativeLibrarySelectingPolicy
    {
        public IEnumerable<INativeLibrary> Apply(
            NativeLibraryConfig.Description description, SystemInfo systemInfo,
            NativeLogConfig.LLamaLogCallback? logCallback = null)
        {
            Interlocked.Increment(ref NativeInitializationAttempts);
            throw new InvalidOperationException("The offline LLama suite must not load native libraries.");
        }
    }

    private sealed class RejectNetworkRequests : IWebProxy
    {
        public ICredentials? Credentials { get; set; }
        public bool IsBypassed(Uri host) => false;

        public Uri GetProxy(Uri destination)

            // HttpClient suppresses exceptions thrown by GetProxy and can connect directly.
            // Returning an unsupported scheme makes its proxy validation fail before connecting.
            => new("offline://network-disabled");
    }
}
