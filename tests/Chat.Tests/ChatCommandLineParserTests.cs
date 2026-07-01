namespace Chat.Tests;

[TestClass]
public sealed class ChatCommandLineParserTests
{
    [TestMethod]
    public void Parse_ConfigOptions_Succeeds()
    {
        CommandLineParseResult result = ChatCommandLineParser.Parse(
        [
            "config",
            "--provider", "openai",
            "--model", "gpt-5.4-mini",
            "--api-key", "secret",
            "--endpoint", "https://example.test"
        ]);

        Assert.IsTrue(result.IsSuccess);
        Assert.IsNotNull(result.Command);
        Assert.AreEqual(ChatAppMode.Config, result.Command.Mode);
        Assert.AreEqual("openai", result.Command.Config!.Provider.Value);
        Assert.AreEqual("gpt-5.4-mini", result.Command.Config.ModelId.Value);
        Assert.AreEqual("secret", result.Command.Config.ApiKey.Value);
        Assert.AreEqual("https://example.test", result.Command.Config.Endpoint.Value);
    }

    [TestMethod]
    public void Parse_RunWithSwitches_Succeeds()
    {
        CommandLineParseResult result = ChatCommandLineParser.Parse(["run", "--stream", "--verbose"]);

        Assert.IsTrue(result.IsSuccess);
        Assert.IsNotNull(result.Command);
        Assert.AreEqual(ChatAppMode.Run, result.Command.Mode);
        Assert.IsTrue(result.Command.Run!.Stream);
        Assert.IsTrue(result.Command.Run.Verbose);
    }

    [TestMethod]
    public void Parse_ConfigMissingValue_Fails()
    {
        CommandLineParseResult result = ChatCommandLineParser.Parse(["config", "--provider", "--model", "gpt-5.4-mini"]);

        Assert.IsFalse(result.IsSuccess);
        Assert.AreEqual("Missing value for option '--provider'.", result.Error);
    }

    [TestMethod]
    public void Parse_RunUnknownOption_Fails()
    {
        CommandLineParseResult result = ChatCommandLineParser.Parse(["run", "--model", "gpt-5.4-mini"]);

        Assert.IsFalse(result.IsSuccess);
        Assert.AreEqual("Unknown option '--model' for run mode.", result.Error);
    }
}
