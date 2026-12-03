using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat.Context;

namespace Simulacrum.AI.Tests.Chat.Context
{
    [TestClass]
    public sealed class ContextBuilderTests
    {
        private static readonly ContextProcessingContext Ctx = new();

        [TestMethod]
        public async Task EmptyPipeline_ReturnsInputUnchanged()
        {
            IReadOnlyList<ChatMessage> history = [new ChatMessage(ChatRole.User, "hi")];
            var builder = new ContextBuilder(Array.Empty<IContextProcessor>());

            var result = await builder.BuildAsync(history, Ctx);

            Assert.AreSame(history, result);
        }

        [TestMethod]
        public async Task Processors_RunInRegisteredOrder()
        {
            var builder = new ContextBuilder([
                new AppendProcessor("a"),
                new AppendProcessor("b")
            ]);

            var result = await builder.BuildAsync(Array.Empty<ChatMessage>(), Ctx);

            CollectionAssert.AreEqual(new[] { "a", "b" }, result.Select(m => m.Text).ToArray());
        }

        /// <summary>Appends one user message; used to observe pipeline ordering.</summary>
        private sealed class AppendProcessor(string text) : IContextProcessor
        {
            public ValueTask<IReadOnlyList<ChatMessage>> ProcessAsync(
                IReadOnlyList<ChatMessage> messages,
                ContextProcessingContext context,
                CancellationToken cancellationToken = default)
            {
                var next = new List<ChatMessage>(messages) { new(ChatRole.User, text) };
                return new ValueTask<IReadOnlyList<ChatMessage>>(next);
            }
        }
    }
}