using Microsoft.Extensions.AI;

namespace Simulacrum.AI.LLama.Tests
{
    [TestClass]
    [TestCategory("NativeIntegration")]
    public sealed class GptOssGetStreamingResponseTests : GetStreamingResponseTests
    {
        private static IChatClient? client;

        protected override IChatClient Client =>
            client ?? throw new InvalidOperationException("Model not loaded.");

        [ClassInitialize]
        public static void Startup(TestContext _)
        {
            client = Util.LoadModel("gpt-oss-20b-BF16", 4096);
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
