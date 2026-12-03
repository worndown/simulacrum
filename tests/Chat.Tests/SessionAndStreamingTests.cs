using Chat;
using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Chat.Tests;

[TestClass]
public sealed class SessionAndStreamingTests
{
    [TestMethod]
    public void SessionParser_RecognizesBuiltInCommands()
    {
        Assert.AreEqual(SessionCommandKind.Help, SessionCommandParser.Parse("/help").Kind);
        Assert.AreEqual(SessionCommandKind.New, SessionCommandParser.Parse("/new").Kind);
        Assert.AreEqual(SessionCommandKind.History, SessionCommandParser.Parse("/history").Kind);
        Assert.AreEqual(SessionCommandKind.Config, SessionCommandParser.Parse("/config").Kind);
        Assert.AreEqual(SessionCommandKind.Exit, SessionCommandParser.Parse("/quit").Kind);
    }

    [TestMethod]
    public void SessionParser_PreservesUnknownSlashCommand()
    {
        SessionInput input = SessionCommandParser.Parse("/wat");

        Assert.AreEqual(SessionCommandKind.Unknown, input.Kind);
        Assert.AreEqual("/wat", input.Value);
    }

    [TestMethod]
    public void TryGetRoleColor_ColorsOnlyUserMessages()
    {
        Assert.IsTrue(ChatApplication.TryGetRoleColor(ChatRole.User, out ConsoleColor userColor));
        Assert.AreEqual(ConsoleColor.Cyan, userColor);
        Assert.IsFalse(ChatApplication.TryGetRoleColor(ChatRole.Assistant, out _));
        Assert.IsFalse(ChatApplication.TryGetRoleColor(ChatRole.Tool, out _));
    }

    [TestMethod]
    public void StreamingDiagnostics_AggregatesUpdates()
    {
        StreamingTurnDiagnostics diagnostics = new();

        diagnostics.Add(new ChatResponseUpdate(ChatRole.Assistant, "Hel")
        {
            ModelId = "gpt-5.4-mini",
            ResponseId = "resp_1",
            CreatedAt = new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.Zero)
        });

        diagnostics.Add(new ChatResponseUpdate(
            ChatRole.Assistant,
            [
                new TextContent("lo"),
                new TextReasoningContent("thinking"),
                new UsageContent(new UsageDetails { InputTokenCount = 3, OutputTokenCount = 5 })
            ])
        {
            FinishReason = ChatFinishReason.Stop
        });

        Assert.AreEqual("Hello", diagnostics.Text);
        Assert.AreEqual("thinking", diagnostics.Reasoning);
        Assert.AreEqual("gpt-5.4-mini", diagnostics.ModelId);
        Assert.AreEqual("resp_1", diagnostics.ResponseId);
        Assert.AreEqual(ChatFinishReason.Stop, diagnostics.FinishReason);
        Assert.IsNotNull(diagnostics.Usage);
        Assert.AreEqual(3, diagnostics.Usage.InputTokenCount);
        Assert.AreEqual(5, diagnostics.Usage.OutputTokenCount);
        Assert.AreEqual(new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.Zero), diagnostics.CreatedAt);

        diagnostics.Add(new ChatMessage(ChatRole.Assistant, "Hello"));
        Assert.AreEqual("Hello", diagnostics.Text);
        Assert.AreEqual("thinking", diagnostics.Reasoning);
    }

    [TestMethod]
    public void StreamingOutput_OmitsTextAndShowsReasoning()
    {
        ChatMessage message = new(
            ChatRole.Assistant,
            new List<AIContent>
            {
                new TextContent("Hello"),
                new TextReasoningContent("thinking")
            });

        string output = CaptureConsoleOutput(() =>
            ChatApplication.WriteStreamingCompletionMessages(
                [message],
                verbose: true,
                suppressFirstAssistantHeader: true,
                suppressFirstAssistantText: true,
                suppressFirstAssistantReasoning: false));

        StringAssert.Contains(output, "[reasoning] thinking");
        Assert.IsFalse(output.Contains("Hello", StringComparison.Ordinal));
        Assert.IsFalse(output.Contains("[assistant]", StringComparison.Ordinal));
    }

    [TestMethod]
    public void StreamingOutput_OmitsTextAndShowsToolCalls()
    {
        ChatMessage message = new(
            ChatRole.Assistant,
            new List<AIContent>
            {
                new TextContent("Hello"),
                new FunctionCallContent("call-1", "lookup", new Dictionary<string, object?> { ["city"] = "Seattle" })
            });

        string output = CaptureConsoleOutput(() =>
            ChatApplication.WriteStreamingCompletionMessages(
                [message],
                verbose: false,
                suppressFirstAssistantHeader: true,
                suppressFirstAssistantText: true,
                suppressFirstAssistantReasoning: false));

        StringAssert.Contains(output, "[tool call] lookup(city=Seattle)");
        Assert.IsFalse(output.Contains("Hello", StringComparison.Ordinal));
        Assert.IsFalse(output.Contains("[assistant]", StringComparison.Ordinal));
    }

    [TestMethod]
    public void StreamingOutput_OmitsStreamedReasoning()
    {
        ChatMessage message = new(
            ChatRole.Assistant,
            new List<AIContent>
            {
                new TextReasoningContent("thinking"),
                new FunctionCallContent("call-1", "lookup", new Dictionary<string, object?>())
            });

        string output = CaptureConsoleOutput(() =>
            ChatApplication.WriteStreamingCompletionMessages(
                [message],
                verbose: true,
                suppressFirstAssistantHeader: true,
                suppressFirstAssistantText: false,
                suppressFirstAssistantReasoning: true));

        Assert.IsFalse(output.Contains("[reasoning] thinking", StringComparison.Ordinal));
        StringAssert.Contains(output, "[tool call] lookup");
        Assert.IsFalse(output.Contains("[assistant]", StringComparison.Ordinal));
    }


    [TestMethod]
    public void StreamingDiagnostics_FallsBackToCompletedMessageWhenUpdatesHaveNoText()
    {
        StreamingTurnDiagnostics diagnostics = new();
        diagnostics.Add(new ChatResponseUpdate(ChatRole.Assistant,
            [new UsageContent(new UsageDetails { InputTokenCount = 3, OutputTokenCount = 5 })]));
        Assert.AreEqual(string.Empty, diagnostics.Text);
        Assert.AreEqual(string.Empty, diagnostics.Reasoning);

        diagnostics.Add(new ChatMessage(ChatRole.Assistant,
            [new TextContent("complete answer"), new TextReasoningContent("complete reasoning")]));
        Assert.AreEqual("complete answer", diagnostics.Text);
        Assert.AreEqual("complete reasoning", diagnostics.Reasoning);
        Assert.AreEqual(3, diagnostics.Usage!.InputTokenCount);
        Assert.AreEqual(5, diagnostics.Usage.OutputTokenCount);
    }

    private static string CaptureConsoleOutput(Action action)
    {
        StringWriter writer = new();
        TextWriter original = Console.Out;

        try
        {
            Console.SetOut(writer);
            action();
            return writer.ToString();
        }
        finally
        {
            Console.SetOut(original);
        }
    }
}
