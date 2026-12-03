using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Tests.Chat
{
    /// <summary>
    /// Builders for chat messages, responses, and tools used across domain unit tests.
    /// </summary>
    public static class Chat
    {
        public static ChatMessage User(string text) => new(ChatRole.User, text);

        public static ChatResponse AssistantText(string text, UsageDetails? usage = null, string? modelId = null)
            => new(new ChatMessage(ChatRole.Assistant, text)) { Usage = usage, ModelId = modelId };

        public static ChatResponse AssistantMessages(params ChatMessage[] messages)
            => new(messages.ToList());

        public static ChatResponse AssistantCalls(params FunctionCallContent[] calls)
            => new(new ChatMessage(ChatRole.Assistant, calls.Cast<AIContent>().ToList()));

        public static FunctionCallContent CallTool(string name, string callId, IDictionary<string, object?>? arguments = null)
            => new(callId, name, arguments ?? new Dictionary<string, object?>());

        public static UsageDetails Usage(int input, int output)
            => new() { InputTokenCount = input, OutputTokenCount = output };
    }

    public static class Tools
    {
        public static AIFunction Echo(string name = "echo")
            => AIFunctionFactory.Create((string value) => value, name);

        public static AIFunction Throwing(string name = "boom", string message = "tool failed")
            => AIFunctionFactory.Create(string () => throw new InvalidOperationException(message), name);

        public static ChatOptions With(params AITool[] tools)
            => new() { Tools = tools.ToList() };
    }
}