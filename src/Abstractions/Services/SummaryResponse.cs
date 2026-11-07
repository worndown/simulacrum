using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Services
{
    public sealed class SummaryResponse<T>
    {
        public SummaryResponse(T response, UsageDetails usageDetails, IModelInfo modelInfo, ChatClientMetadata? clientMetadata = null)
        {
            this.Response = response;
            this.UsageDetails = usageDetails;
            this.ModelInfo = modelInfo;
            this.ClientMetadata = clientMetadata;
        }

        public T Response { get; }

        public UsageDetails UsageDetails { get; }

        public IModelInfo ModelInfo { get; }

        /// <summary>The summarizing client's hosting service and request model metadata, when available.</summary>
        public ChatClientMetadata? ClientMetadata { get; }
    }
}