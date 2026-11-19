namespace Llama.Tests;

using Microsoft.Extensions.AI;

[TestClass]
[TestCategory("NativeIntegration")]
public sealed class MistralSmallGetResponseTests : GetResponseTests
{
    private static IChatClient? client;

    protected override IChatClient Client =>
        client ?? throw new InvalidOperationException("Model not loaded.");

    [ClassInitialize]
    public static void Startup(TestContext _)
    {
        client = Util.LoadModel("Mistral-Small-24B-Instruct-2501-BF16", 4096);
    }

    [ClassCleanup]
    public static void Cleanup()
    {
        try
        {
            client?.Dispose();
        }
        finally
        {
            client = null;
        }
    }
}