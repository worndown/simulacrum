namespace Simulacrum.AI
{
    public class SimulacrumException : Exception
    {
        public SimulacrumException(Provider? provider)
            : this(provider, null, null)
        {
        }

        public SimulacrumException(Provider? provider, string? message)
            :this(provider, message, null)
        {
        }

        public SimulacrumException(Provider? provider, string? message, Exception? innerException)
            : base(message, innerException)
        {
            this.Provider = provider;
        }

        public Provider? Provider { get; }
    }

    public class SimulacrumChatException : SimulacrumException
    {
        public SimulacrumChatException(IModelInfo model)
            : this(model, null, null)
        {
        }

        public SimulacrumChatException(IModelInfo model, string? message)
            : this(model, message, null)
        {
        }

        public SimulacrumChatException(IModelInfo model, string? message, Exception? innerException, Provider? provider = null)
            : base(provider, message, innerException)
        {
            this.Model = model;
        }

        public IModelInfo Model { get; }
    }
}
