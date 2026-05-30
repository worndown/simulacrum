using Simulacrum.AI;
using Simulacrum.AI.Services;
using Tiktoken;
using Encoder = Tiktoken.Encoder;

namespace Simulacrum.AI.Providers
{
    /// <summary>
    /// OpenAI byte pair encoding (BPE).
    /// </summary>
    internal class OpenAITokenizer : ITokenizer
    {
        private readonly Encoder encoder;

        /// <summary>
        /// Initializes a new instance of the OpenAITokenizer class.
        /// </summary>
        /// <param name="modelInfo">Model information.</param>
        public OpenAITokenizer(IModelInfo modelInfo)
        {
            // TODO: add model check when new models introduce different tokenizers.
            //   For now, it is the same tokenizer used by all OpenAI models since GPT-4o.
            this.encoder = ModelToEncoder.For("gpt-4o");
            this.Name = "OpenAI O200K BPE";
        }

        /// <summary>
        /// Gets tokenizer name.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Encodes input text.
        /// </summary>
        /// <param name="text">Text to encode.</param>
        /// <returns>Encoded text.</returns>
        public IReadOnlyCollection<int> Encode(string text)
        {
            return this.encoder.Encode(text);
        }

        /// <summary>
        /// Tokenizes input text.
        /// </summary>
        /// <param name="text">Input text.</param>
        /// <returns>List of tokens.</returns>
        public IReadOnlyCollection<string> Tokenize(string text)
        {
            return this.encoder.Explore(text);
        }
    }
}
