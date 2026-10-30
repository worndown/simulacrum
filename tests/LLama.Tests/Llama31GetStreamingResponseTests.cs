namespace Llama.Tests
{
    using Microsoft.Extensions.AI;

    [TestClass]
    [TestCategory("NativeIntegration")]
    public sealed class Llama31GetStreamingResponseTests : GetStreamingResponseTests
    {
        private static IChatClient? client;

        protected override IChatClient Client =>
            client ?? throw new InvalidOperationException("Model not loaded.");

        [ClassInitialize]
        public static void Startup(TestContext _)
        {
            client = Util.LoadModel("Llama-3.1-8B-Instruct-bf16", 4096);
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
}
