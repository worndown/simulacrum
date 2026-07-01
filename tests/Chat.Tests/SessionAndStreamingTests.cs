using Microsoft.Extensions.AI;

namespace Chat.Tests;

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

        diagnostics.Add(new ChatMessage(ChatRole.Assistant, "Hello"));

        Assert.AreEqual("Hello", diagnostics.Text);
        Assert.AreEqual("thinking", diagnostics.Reasoning);
        Assert.AreEqual("gpt-5.4-mini", diagnostics.ModelId);
        Assert.AreEqual("resp_1", diagnostics.ResponseId);
        Assert.AreEqual(ChatFinishReason.Stop, diagnostics.FinishReason);
        Assert.IsNotNull(diagnostics.Usage);
        Assert.AreEqual(3, diagnostics.Usage.InputTokenCount);
        Assert.AreEqual(5, diagnostics.Usage.OutputTokenCount);
    }
}
