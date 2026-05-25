using Microsoft.Extensions.AI;
using Simulacrum.AI;
using Simulacrum.AI.Tests;

namespace Google.Tests
{
    [TestClass]
    public class GetResponseTests : GetResponseTestsBase
    {
        public GetResponseTests()
            : base(Provider.Google)
        {
        }

        [TestMethod]
        public async Task GetResponse_Ping_OptionsNull()
        {
            await this.Test_Ping_NullOptions(ModelRegistry.Google.Gemini3Flash);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_BasicPrompt_OptionsDefault(ReasoningEffort reasoningEffort)
        {
            await this.Test_Prompt_OptionsDefault(ModelRegistry.Google.Gemini3Flash, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_BasicPrompt_OptionsInstructions(ReasoningEffort reasoningEffort)
        {
            await this.Test_Prompt_OptionsInstructions(ModelRegistry.Google.Gemini3Flash, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_BasicPrompt_OptionsSystemMessage(ReasoningEffort reasoningEffort)
        {
            await this.Test_Prompt_OptionsSystemMessage(ModelRegistry.Google.Gemini3Flash, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_Conversation_MultipleTurns(ReasoningEffort reasoningEffort)
        {
            await this.Test_Conversation_MultipleTurns(ModelRegistry.Google.Gemini3Flash, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_ToolCall_Single_NoArguments(ReasoningEffort reasoningEffort)
        {
            await this.Test_ToolCall_Single_NoArguments(ModelRegistry.Google.Gemini3Flash, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_ToolCall_Single_WithArguments(ReasoningEffort reasoningEffort)
        {
            await this.Test_ToolCall_Single_WithArguments(ModelRegistry.Google.Gemini3Flash, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_ToolCall_MultipleTurns(ReasoningEffort reasoningEffort)
        {
            await this.Test_ToolCall_MultipleTurns(ModelRegistry.Google.Gemini3Flash, reasoningEffort);
        }

        [TestMethod]
        public async Task GetResponse_LengthFinishReason()
        {
            await this.Test_LengthFinishReason(ModelRegistry.Google.Gemini3Flash);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_ToolCall_MultipleCalls_SameAssistantTurn(ReasoningEffort reasoningEffort)
        {
            await this.Test_ToolCall_MultipleCalls_SameAssistantTurn(ModelRegistry.Google.Gemini3Flash, reasoningEffort);
        }

        [TestMethod]
        public async Task GetResponse_ResponseFormat_Json()
        {
            await this.Test_ResponseFormat_Json(ModelRegistry.Google.Gemini3Flash);
        }

        [TestMethod]
        public async Task GetResponse_ResponseFormat_JsonSchema()
        {
            await this.Test_ResponseFormat_JsonSchema(ModelRegistry.Google.Gemini3Flash);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_HostedWebSearch_Annotations(ReasoningEffort reasoningEffort)
        {
            await this.Test_HostedWebSearch_Annotations(ModelRegistry.Google.Gemini3Flash, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_UsageDetails_Mapped(ReasoningEffort reasoningEffort)
        {
            await this.Test_UsageDetails_Mapped(ModelRegistry.Google.Gemini3Flash, reasoningEffort);
        }

        [TestMethod]
        public async Task GetResponse_ReasoningEffort_ModeBehavior()
        {
            await this.Test_ReasoningEffort_ModeBehavior(ModelRegistry.Google.Gemini3Flash);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_ConversationHistory_AssistantRoundTrip(ReasoningEffort reasoningEffort)
        {
            await this.Test_ConversationHistory_AssistantRoundTrip(ModelRegistry.Google.Gemini3Flash, reasoningEffort);
        }

        [TestMethod]
        public async Task GetResponse_DeveloperRole_Input()
        {
            await this.Test_DeveloperRole_Input(ModelRegistry.Google.Gemini3Flash);
        }

        [TestMethod]
        public async Task GetResponse_StopSequences()
        {
            await this.Test_StopSequences(ModelRegistry.Google.Gemini3Flash);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_ImageContent(ReasoningEffort reasoningEffort)
        {
            await this.Test_ImageContent(ModelRegistry.Google.Gemini3Flash, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_PdfContent(ReasoningEffort reasoningEffort)
        {
            await this.Test_PdfContent(ModelRegistry.Google.Gemini3Flash, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_DocxContent(ReasoningEffort reasoningEffort)
        {
            await this.Test_DocxContent(ModelRegistry.Google.Gemini3Flash, reasoningEffort);
        }

        [TestMethod]
        [DataRow(ReasoningEffort.None)]
        [DataRow(ReasoningEffort.High)]
        public async Task GetResponse_XlsxContent(ReasoningEffort reasoningEffort)
        {
            await this.Test_XlsxContent(ModelRegistry.Google.Gemini3Flash, reasoningEffort);
        }
    }
}
