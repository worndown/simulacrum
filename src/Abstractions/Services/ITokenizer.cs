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
        /// Encodes input text.
        /// </summary>
        /// <param name="text">Text to encode.</param>
        /// <returns>Encoded text.</returns>
        IReadOnlyCollection<int> Encode(ReadOnlySpan<char> text);

        /// <summary>
        /// Decodes encoded data.
        /// </summary>
        /// <param name="tokens">Tokens to decode.</param>
        /// <returns>Decoded text.</returns>
        string Decode(IReadOnlyCollection<int> tokens);

        /// <summary>
        /// Decodes encoded data.
        /// </summary>
        /// <param name="tokens">Tokens to decode.</param>
        /// <returns>Decoded text.</returns>
        string Decode(ReadOnlySpan<int> tokens);

        /// <summary>
        /// Tokenizes input text.
        /// </summary>
        /// <param name="text">Input text.</param>
        /// <returns>List of tokens.</returns>
        IReadOnlyCollection<string> Tokenize(string text);
    }
}
