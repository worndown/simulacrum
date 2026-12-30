namespace Simulacrum.AI;

/// <summary>
/// Input and output modalities.
/// </summary>
[Flags]
public enum Modalities
{
    /// <summary>
    /// Modality is not defined.
    /// </summary>
    Undefined = 0,

    /// <summary>
    /// Text content.
    /// </summary>
    Text = 1,

    /// <summary>
    /// Image content.
    /// </summary>
    Image = 2,

    /// <summary>
    /// Audio content.
    /// </summary>
    Audio = 4,

    /// <summary>
    /// Video content.
    /// </summary>
    Video = 8,

    /// <summary>
    /// PDF documents.
    /// </summary>
    Pdf = 16,

    /// <summary>
    /// File attachments.
    /// </summary>
    File = 32,

    /// <summary>
    /// Embedding vectors.
    /// </summary>
    Vector = 64,

    /// <summary>
    /// Scalar numeric output, such as a candidate relevance score from a reranker.
    /// </summary>
    Scalar = 128,
}
