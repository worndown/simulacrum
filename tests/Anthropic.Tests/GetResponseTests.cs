using Microsoft.Extensions.AI;
using Simulacrum.AI;
using Simulacrum.AI.Tests;

namespace Anthropic.Tests
{
    [TestClass]
    public class GetResponseTests : GetResponseTestsBase
    {
        public GetResponseTests()
            : base(Provider.Anthropic)
        {
        }

        [TestMethod]
        public async Task GetResponse_Ping_OptionsNull()
        {
            await this.Test_Ping_NullOptions(ModelRegistry.Anthropic.ClaudeSonnet55);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_BasicPrompt_OptionsDefault(ReasoningEffort reasoningEffort)
        {
            await this.Test_Prompt_OptionsDefault(ModelRegistry.Anthropic.ClaudeHaiku55, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.Low)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_BasicPrompt_OptionsInstructions(ReasoningEffort reasoningEffort)
        {
            await this.Test_Prompt_OptionsInstructions(ModelRegistry.Anthropic.ClaudeSonnet55, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.Low)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_BasicPrompt_OptionsSystemMessage(ReasoningEffort reasoningEffort)
        {
            await this.Test_Prompt_OptionsSystemMessage(ModelRegistry.Anthropic.ClaudeSonnet55, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.Low, null)]
        [DataRow(ReasoningEffort.Low, ReasoningOutput.None)]
        [DataRow(ReasoningEffort.Low, ReasoningOutput.Full)]
        [DataRow(ReasoningEffort.High, null)]
        [DataRow(ReasoningEffort.High, ReasoningOutput.None)]
        [DataRow(ReasoningEffort.High, ReasoningOutput.Full)]
        public async Task GetResponse_Conversation_MultipleTurns(ReasoningEffort reasoningEffort, ReasoningOutput? reasoningOutput)
        {
            await this.Test_Conversation_MultipleTurns(ModelRegistry.Anthropic.ClaudeSonnet55, reasoningEffort, reasoningOutput);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.Low)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_ToolCall_Single_NoArguments(ReasoningEffort reasoningEffort)
        {
            await this.Test_ToolCall_Single_NoArguments(ModelRegistry.Anthropic.ClaudeSonnet55, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.Low)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_ToolCall_Single_WithArguments(ReasoningEffort reasoningEffort)
        {
            await this.Test_ToolCall_Single_WithArguments(ModelRegistry.Anthropic.ClaudeSonnet55, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.Low)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_ToolCall_MultipleTurns(ReasoningEffort reasoningEffort)
        {
            await this.Test_ToolCall_MultipleTurns(ModelRegistry.Anthropic.ClaudeSonnet55, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.Low)]
        public async Task GetResponse_LengthFinishReason(ReasoningEffort reasoningEffort)
        {
            await this.Test_LengthFinishReason(ModelRegistry.Anthropic.ClaudeSonnet55, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.Low)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_ToolCall_MultipleCalls_SameAssistantTurn(ReasoningEffort reasoningEffort)
        {
            await this.Test_ToolCall_MultipleCalls_SameAssistantTurn(ModelRegistry.Anthropic.ClaudeSonnet55, reasoningEffort);
        }

        [TestMethod]
        [Ignore("Anthropic does not support lose JSON response format")]
        public async Task GetResponse_ResponseFormat_Json()
        {
            await this.Test_ResponseFormat_Json(ModelRegistry.Anthropic.ClaudeSonnet55);
        }

        [TestMethod]
        public async Task GetResponse_ResponseFormat_JsonSchema()
        {
            await this.Test_ResponseFormat_JsonSchema(ModelRegistry.Anthropic.ClaudeSonnet55);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.Low)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_HostedWebSearch_Annotations(ReasoningEffort reasoningEffort)
        {
            await this.Test_HostedWebSearch_Annotations(ModelRegistry.Anthropic.ClaudeSonnet55, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_UsageDetails_Mapped(ReasoningEffort reasoningEffort)
        {
            await this.Test_UsageDetails_Mapped(ModelRegistry.Anthropic.ClaudeHaiku55, reasoningEffort);
        }

        [TestMethod]
        public async Task GetResponse_ReasoningEffort_ModeBehavior()
        {
            await this.Test_ReasoningEffort_ModeBehavior(ModelRegistry.Anthropic.ClaudeSonnet55);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.Low, null)]
        [DataRow(ReasoningEffort.Low, ReasoningOutput.None)]
        [DataRow(ReasoningEffort.Low, ReasoningOutput.Full)]
        [DataRow(ReasoningEffort.High, null)]
        [DataRow(ReasoningEffort.High, ReasoningOutput.None)]
        [DataRow(ReasoningEffort.High, ReasoningOutput.Full)]
        public async Task GetResponse_ConversationHistory_AssistantRoundTrip(
            ReasoningEffort reasoningEffort,
            ReasoningOutput? reasoningOutput)
        {
            await this.Test_ConversationHistory_AssistantRoundTrip(
                ModelRegistry.Anthropic.ClaudeSonnet55,
                reasoningEffort,
                reasoningOutput);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.Medium)]
        public async Task GetResponse_StopSequences(ReasoningEffort reasoningEffort)
        {
            await this.Test_StopSequences(ModelRegistry.Anthropic.ClaudeSonnet55, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.Low)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_ImageContent(ReasoningEffort reasoningEffort)
        {
            await this.Test_ImageContent(ModelRegistry.Anthropic.ClaudeSonnet55, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.Low)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_PdfContent(ReasoningEffort reasoningEffort)
        {
            await this.Test_PdfContent(ModelRegistry.Anthropic.ClaudeSonnet55, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.Low)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_DocxContent(ReasoningEffort reasoningEffort)
        {
            await this.Test_DocxContent(ModelRegistry.Anthropic.ClaudeSonnet55, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.Low)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_XlsxContent(ReasoningEffort reasoningEffort)
        {
            await this.Test_XlsxContent(ModelRegistry.Anthropic.ClaudeSonnet55, reasoningEffort);
        }
    }
}
