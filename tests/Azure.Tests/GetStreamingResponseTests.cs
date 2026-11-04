using Microsoft.Extensions.AI;
using Simulacrum.AI;
using Simulacrum.AI.Tests;

namespace Azure.Tests
{
    [TestClass]
    public class GetStreamingResponseTests : GetStreamingResponseTestsBase
    {
        public GetStreamingResponseTests()
            : base(Provider.Azure)
        {
        }

        [TestMethod]
        public async Task GetStreamingResponse_Ping_OptionsNull()
        {
            await this.Test_Ping_NullOptions(ModelRegistry.AzureOpenAI.Gpt54Mini);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetStreamingResponse_BasicPrompt_OptionsDefault(ReasoningEffort reasoningEffort)
        {
            await this.Test_Prompt_OptionsDefault(ModelRegistry.AzureOpenAI.Gpt54Mini, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetStreamingResponse_BasicPrompt_OptionsInstructions(ReasoningEffort reasoningEffort)
        {
            await this.Test_Prompt_OptionsInstructions(ModelRegistry.AzureOpenAI.Gpt54Mini, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetStreamingResponse_BasicPrompt_OptionsSystemMessage(ReasoningEffort reasoningEffort)
        {
            await this.Test_Prompt_OptionsSystemMessage(ModelRegistry.AzureOpenAI.Gpt54Mini, reasoningEffort);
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
                ModelRegistry.AzureOpenAI.Gpt54Mini,
                reasoningEffort,
                reasoningOutput);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetStreamingResponse_ToolCall_Single_NoArguments(ReasoningEffort reasoningEffort)
        {
            await this.Test_ToolCall_Single_NoArguments(ModelRegistry.AzureOpenAI.Gpt54Mini, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetStreamingResponse_ToolCall_Single_WithArguments(ReasoningEffort reasoningEffort)
        {
            await this.Test_ToolCall_Single_WithArguments(ModelRegistry.AzureOpenAI.Gpt54Mini, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetStreamingResponse_ToolCall_MultipleTurns(ReasoningEffort reasoningEffort)
        {
            await this.Test_ToolCall_MultipleTurns(ModelRegistry.AzureOpenAI.Gpt54Mini, reasoningEffort);
        }

        [TestMethod]
        public async Task GetStreamingResponse_LengthFinishReason()
        {
            await this.Test_LengthFinishReason(ModelRegistry.AzureOpenAI.Gpt54Mini);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetStreamingResponse_ToolCall_MultipleCalls_SameAssistantTurn(ReasoningEffort reasoningEffort)
        {
            await this.Test_ToolCall_MultipleCalls_SameAssistantTurn(ModelRegistry.AzureOpenAI.Gpt54Mini, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.Medium)]
        public async Task GetResponse_HostedWebSearch_Annotations(ReasoningEffort reasoningEffort)
        {
            await this.Test_HostedWebSearch_Annotations(ModelRegistry.AzureOpenAI.Gpt54Mini, reasoningEffort);
        }

        [TestMethod]
        public async Task GetStreamingResponse_ResponseFormat_Json()
        {
            await this.Test_ResponseFormat_Json(ModelRegistry.AzureOpenAI.Gpt54Mini);
        }

        [TestMethod]
        public async Task GetStreamingResponse_ResponseFormat_JsonSchema()
        {
            await this.Test_ResponseFormat_JsonSchema(ModelRegistry.AzureOpenAI.Gpt54Mini);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetStreamingResponse_UsageDetails_Mapped(ReasoningEffort reasoningEffort)
        {
            await this.Test_UsageDetails_Mapped(ModelRegistry.AzureOpenAI.Gpt54Mini, reasoningEffort);
        }

        [TestMethod]
        public async Task GetStreamingResponse_ReasoningEffort_ModeBehavior()
        {
            await this.Test_ReasoningEffort_ModeBehavior(ModelRegistry.AzureOpenAI.Gpt54Mini);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetStreamingResponse_ConversationHistory_AssistantRoundTrip(ReasoningEffort reasoningEffort)
        {
            await this.Test_ConversationHistory_AssistantRoundTrip(ModelRegistry.AzureOpenAI.Gpt54Mini, reasoningEffort);
        }

        [TestMethod]
        public async Task GetStreamingResponse_DeveloperRole_Input()
        {
            await this.Test_DeveloperRole_Input(ModelRegistry.AzureOpenAI.Gpt54Mini);
        }

        [TestMethod]
        [Ignore("OpenAI responses API does not support stop sequences.")]
        public async Task GetStreamingResponse_StopSequences()
        {
            await this.Test_StopSequences(ModelRegistry.AzureOpenAI.Gpt54Mini);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetStreamingResponse_ImageContent(ReasoningEffort reasoningEffort)
        {
            await this.Test_ImageContent(ModelRegistry.AzureOpenAI.Gpt54Mini, reasoningEffort);
        }
    }
}
