using Microsoft.Extensions.AI;

namespace Simulacrum.AI.LLama.Tests
{
    [TestClass]
    [TestCategory("NativeIntegration")]
    public sealed class Llama31GetResponseTests : GetResponseTests
    {
        private static IChatClient? client;

        protected override IChatClient Client =>
            client ?? throw new InvalidOperationException("Model not loaded.");

        [ClassInitialize]
        public static void Startup(TestContext _)
        {
            client = Util.LoadModel("Llama-3.1-8B-Instruct-BF16", 4096);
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
