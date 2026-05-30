using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Services
{
    public sealed class SummaryResponse<T>
    {
        public SummaryResponse(T response, UsageDetails usageDetails, IModelInfo modelInfo)
        {
            this.Response = response;
            this.UsageDetails = usageDetails;
            this.ModelInfo = modelInfo;
        }

        public T Response { get; }

        public UsageDetails UsageDetails { get; }

        public IModelInfo ModelInfo { get; }
    }
}