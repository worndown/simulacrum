namespace Simulacrum.AI
{
    /// <summary>
    /// Model pricing.
    /// </summary>
    public sealed class Pricing : IPricing
    {
        /// <summary>
        /// Price per 1M input tokens.
        /// </summary>
        public float? Input { get; set; }

        /// <summary>
        /// Price per 1M output tokens.
        /// </summary>
        public float? Output { get; set; }

        /// <summary>
        /// Price per 1M input cache tokens read.
        /// </summary>
        public float? InputCacheRead { get; set; }

        /// <summary>
        /// Price per 1M input cache tokens write.
        /// </summary>
        public float? InputCacheWrite { get; set; }

        /// <summary>
        /// Price of a single web search.
        /// </summary>
        public float? WebSearch { get; set; }
    }
}
