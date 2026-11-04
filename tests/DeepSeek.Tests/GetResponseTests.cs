using Microsoft.Extensions.AI;
using Simulacrum.AI;
using Simulacrum.AI.Tests;

namespace DeepSeek.Tests
{
    [TestClass]
    public class GetResponseTests : GetResponseTestsBase
    {
        public GetResponseTests()
            : base(Provider.DeepSeek)
        {
        }

        [TestMethod]
        public async Task GetResponse_Ping_OptionsNull()
        {
            await this.Test_Ping_NullOptions(ModelRegistry.DeepSeek.DeepSeek4Flash);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_BasicPrompt_OptionsDefault(ReasoningEffort reasoningEffort)
        {
            await this.Test_Prompt_OptionsDefault(ModelRegistry.DeepSeek.DeepSeek4Flash, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_BasicPrompt_OptionsInstructions(ReasoningEffort reasoningEffort)
        {
            await this.Test_Prompt_OptionsInstructions(ModelRegistry.DeepSeek.DeepSeek4Flash, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_BasicPrompt_OptionsSystemMessage(ReasoningEffort reasoningEffort)
        {
            await this.Test_Prompt_OptionsSystemMessage(ModelRegistry.DeepSeek.DeepSeek4Flash, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None, null)]
        [DataRow(ReasoningEffort.None, ReasoningOutput.None)]
        [DataRow(ReasoningEffort.None, ReasoningOutput.Full)]
        [DataRow(ReasoningEffort.High, null)]
        [DataRow(ReasoningEffort.High, ReasoningOutput.None)]
        [DataRow(ReasoningEffort.High, ReasoningOutput.Full)]
        public async Task GetResponse_Conversation_MultipleTurns(ReasoningEffort reasoningEffort, ReasoningOutput? reasoningOutput)
        {
            await this.Test_Conversation_MultipleTurns(ModelRegistry.DeepSeek.DeepSeek4Flash, reasoningEffort, reasoningOutput);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_ToolCall_Single_NoArguments(ReasoningEffort reasoningEffort)
        {
            await this.Test_ToolCall_Single_NoArguments(ModelRegistry.DeepSeek.DeepSeek4Flash, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_ToolCall_Single_WithArguments(ReasoningEffort reasoningEffort)
        {
            await this.Test_ToolCall_Single_WithArguments(ModelRegistry.DeepSeek.DeepSeek4Flash, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_ToolCall_MultipleTurns(ReasoningEffort reasoningEffort)
        {
            await this.Test_ToolCall_MultipleTurns(ModelRegistry.DeepSeek.DeepSeek4Flash, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.Low)]
        public async Task GetResponse_LengthFinishReason(ReasoningEffort reasoningEffort)
        {
            await this.Test_LengthFinishReason(ModelRegistry.DeepSeek.DeepSeek4Flash, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_ToolCall_MultipleCalls_SameAssistantTurn(ReasoningEffort reasoningEffort)
        {
            await this.Test_ToolCall_MultipleCalls_SameAssistantTurn(ModelRegistry.DeepSeek.DeepSeek4Flash, reasoningEffort);
        }

        [TestMethod]
        public async Task GetResponse_ResponseFormat_Json()
        {
            await this.Test_ResponseFormat_Json(ModelRegistry.DeepSeek.DeepSeek4Flash);
        }

        [TestMethod]
        [Ignore("Currently DeepSeek don't support json schema response format.")]
        public async Task GetResponse_ResponseFormat_JsonSchema()
        {
            await this.Test_ResponseFormat_JsonSchema(ModelRegistry.DeepSeek.DeepSeek4Flash);
        }

        [TestMethod]
        [Ignore("Not supported by DeepSeek")]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_HostedWebSearch_Annotations(ReasoningEffort reasoningEffort)
        {
            await this.Test_HostedWebSearch_Annotations(ModelRegistry.DeepSeek.DeepSeek4Flash, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_UsageDetails_Mapped(ReasoningEffort reasoningEffort)
        {
            await this.Test_UsageDetails_Mapped(ModelRegistry.DeepSeek.DeepSeek4Flash, reasoningEffort);
        }

        [TestMethod]
        public async Task GetResponse_ReasoningEffort_ModeBehavior()
        {
            await this.Test_ReasoningEffort_ModeBehavior(ModelRegistry.DeepSeek.DeepSeek4Flash);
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
                ModelRegistry.DeepSeek.DeepSeek4Flash,
                reasoningEffort,
                reasoningOutput);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.Low)]
        public async Task GetResponse_StopSequences(ReasoningEffort reasoningEffort)
        {
            await this.Test_StopSequences(ModelRegistry.DeepSeek.DeepSeek4Flash, reasoningEffort);
        }

        [TestMethod]
        [Ignore("DeepSeek only supports text input.")]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_ImageContent(ReasoningEffort reasoningEffort)
        {
            await this.Test_ImageContent(ModelRegistry.DeepSeek.DeepSeek4Flash, reasoningEffort);
        }
    }
}
