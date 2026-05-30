namespace Simulacrum.AI.Services
{
    /// <summary>
    /// Tokenizer interface
    /// </summary>
    public interface ITokenizer
    {
        /// <summary>
        /// Gets tokenizer name.
        /// </summary>
        string Name { get; }

        /// <summary>
        /// Encodes input text.
        /// </summary>
        /// <param name="text">Text to encode.</param>
        /// <returns>Encoded text.</returns>
        IReadOnlyCollection<int> Encode(string text);

        /// <summary>
        /// Tokenizes input text.
        /// </summary>
        /// <param name="text">Input text.</param>
        /// <returns>List of tokens.</returns>
        IReadOnlyCollection<string> Tokenize(string text);
    }
}
