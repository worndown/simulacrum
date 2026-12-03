using Chat;

namespace Simulacrum.AI.Chat.Tests;

[TestClass]
public sealed class ChatCommandLineParserTests
{
    [TestMethod]
    [DataRow("--context-size", "0")]
    [DataRow("--context-size", "-1")]
    [DataRow("--context-size", "2147483648")]
    [DataRow("--context-size", "1.5")]
    [DataRow("--gpu-layers", "-2")]
    [DataRow("--gpu-layers", "oops")]
    public void Parse_InvalidLocalNumbers_Fails(string option, string value)
    {
        Assert.IsFalse(ChatCommandLineParser.Parse(["config", option, value]).IsSuccess);
    }

    [TestMethod]
    public void Parse_LocalOptions_PreservesValues()
    {
        CommandLineParseResult result = ChatCommandLineParser.Parse(["config", "--provider", "llama", "--models-path", @"E:\My Models", "--model", @"nested\model.gguf", "--context-size", "8192", "--gpu-layers", "-1"]);
        Assert.IsTrue(result.IsSuccess);
        Assert.AreEqual(@"E:\My Models", result.Command!.Config!.ModelsPath.Value);
        Assert.AreEqual(8192, result.Command.Config.ContextSize.Value);
        Assert.AreEqual(-1, result.Command.Config.GpuLayers.Value);
        Assert.IsFalse(ChatCommandLineParser.Parse(["config", "--gpu-layers", "0", "--gpu-layers", "1"]).IsSuccess);
        Assert.IsFalse(ChatCommandLineParser.Parse(["config", "--models-path"]).IsSuccess);
        Assert.IsFalse(ChatCommandLineParser.Parse(["run", "--context-size", "128"]).IsSuccess);
    }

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
