using Microsoft.Extensions.AI;
using Simulacrum.AI;
using Simulacrum.AI.Tests;

namespace OpenAI.Tests
{
    [TestClass]
    public class GetStreamingResponseTests : GetStreamingResponseTestsBase
    {
        public GetStreamingResponseTests()
            : base(Provider.OpenAI)
        {
        }

        [TestMethod]
        public async Task GetStreamingResponse_Ping_OptionsNull()
        {
            await this.Test_Ping_NullOptions(ModelRegistry.OpenAI.Gpt54Mini);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetStreamingResponse_BasicPrompt_OptionsDefault(ReasoningEffort reasoningEffort)
        {
            await this.Test_Prompt_OptionsDefault(ModelRegistry.OpenAI.Gpt54Mini, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetStreamingResponse_BasicPrompt_OptionsInstructions(ReasoningEffort reasoningEffort)
        {
            await this.Test_Prompt_OptionsInstructions(ModelRegistry.OpenAI.Gpt54Mini, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetStreamingResponse_BasicPrompt_OptionsSystemMessage(ReasoningEffort reasoningEffort)
        {
            await this.Test_Prompt_OptionsSystemMessage(ModelRegistry.OpenAI.Gpt54Mini, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None, ReasoningOutput.None)]
        [DataRow(ReasoningEffort.None, ReasoningOutput.Summary)]
        [DataRow(ReasoningEffort.None, ReasoningOutput.Full)]
        [DataRow(ReasoningEffort.High, ReasoningOutput.None)]
        [DataRow(ReasoningEffort.High, ReasoningOutput.Summary)]
        [DataRow(ReasoningEffort.High, ReasoningOutput.Full)]
        public async Task GetStreamingResponse_Conversation_MultipleTurns(ReasoningEffort reasoningEffort, ReasoningOutput reasoningOutput)
        {
            await this.Test_Conversation_MultipleTurns(
                ModelRegistry.OpenAI.Gpt54Mini,
                reasoningEffort,
                reasoningOutput);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetStreamingResponse_ToolCall_Single_NoArguments(ReasoningEffort reasoningEffort)
        {
            await this.Test_ToolCall_Single_NoArguments(ModelRegistry.OpenAI.Gpt54Mini, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetStreamingResponse_ToolCall_Single_WithArguments(ReasoningEffort reasoningEffort)
        {
            await this.Test_ToolCall_Single_WithArguments(ModelRegistry.OpenAI.Gpt54Mini, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetStreamingResponse_ToolCall_MultipleTurns(ReasoningEffort reasoningEffort)
        {
            await this.Test_ToolCall_MultipleTurns(ModelRegistry.OpenAI.Gpt54Mini, reasoningEffort);
        }

        [TestMethod]
        public async Task GetStreamingResponse_LengthFinishReason()
        {
            await this.Test_LengthFinishReason(ModelRegistry.OpenAI.Gpt54Mini);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetStreamingResponse_ToolCall_MultipleCalls_SameAssistantTurn(ReasoningEffort reasoningEffort)
        {
            await this.Test_ToolCall_MultipleCalls_SameAssistantTurn(ModelRegistry.OpenAI.Gpt54Mini, reasoningEffort);
        }

        [TestMethod]
        public async Task GetStreamingResponse_ResponseFormat_Json()
        {
            await this.Test_ResponseFormat_Json(ModelRegistry.OpenAI.Gpt54Mini);
        }

        [TestMethod]
        public async Task GetStreamingResponse_ResponseFormat_JsonSchema()
        {
            await this.Test_ResponseFormat_JsonSchema(ModelRegistry.OpenAI.Gpt54Mini);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetStreamingResponse_UsageDetails_Mapped(ReasoningEffort reasoningEffort)
        {
            await this.Test_UsageDetails_Mapped(ModelRegistry.OpenAI.Gpt54Mini, reasoningEffort);
        }

        [TestMethod]
        public async Task GetStreamingResponse_ReasoningEffort_ModeBehavior()
        {
            await this.Test_ReasoningEffort_ModeBehavior(ModelRegistry.OpenAI.Gpt54Mini);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetStreamingResponse_ConversationHistory_AssistantRoundTrip(ReasoningEffort reasoningEffort)
        {
            await this.Test_ConversationHistory_AssistantRoundTrip(ModelRegistry.OpenAI.Gpt54Mini, reasoningEffort);
        }

        [TestMethod]
        public async Task GetStreamingResponse_DeveloperRole_Input()
        {
            await this.Test_DeveloperRole_Input(ModelRegistry.OpenAI.Gpt54Mini);
        }

        [TestMethod]
        [Ignore("OpenAI responses API does not support stop sequences.")]
        public async Task GetStreamingResponse_StopSequences()
        {
            await this.Test_StopSequences(ModelRegistry.OpenAI.Gpt54Mini);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetStreamingResponse_ImageContent(ReasoningEffort reasoningEffort)
        {
            await this.Test_ImageContent(ModelRegistry.OpenAI.Gpt54Mini, reasoningEffort);
        }
    }
}
