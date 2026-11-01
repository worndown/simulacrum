namespace Simulacrum.AI
{
    public interface IPricing
    {
        /// <summary>
        /// Price per 1M input tokens.
        /// </summary>
        float? Input { get; }

        /// <summary>
        /// Price per 1M output tokens.
        /// </summary>
        float? Output { get; }

        /// <summary>
        /// Price per 1M input cache tokens read.
        /// </summary>
        float? InputCacheRead { get; }

        /// <summary>
        /// Price per 1M input cache tokens write.
        /// </summary>
        float? InputCacheWrite { get; }

        /// <summary>
        /// Price of a single web search.
        /// </summary>
        float? WebSearch { get; }
    }
}
