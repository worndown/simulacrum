namespace Simulacrum.AI
{
    /// <summary>
    /// AI provider base class.
    /// </summary>
    public abstract class AIProvider
    {
        /// <summary>
        /// Initializes a new instance of the AIProvider class.
        /// </summary>
        /// <param name="type"></param>
        protected AIProvider(Provider type)
        {
            this.Type = type;
        }

        /// <summary>
        /// Gets provider type.
        /// </summary>
        public Provider Type { get; }

        /// <summary>
        /// Returns list of supported models.
        /// </summary>
        public IReadOnlyList<IModelInfo> SupportedModels { get; protected set; } = [];
    }
}
