using LLama.Native;

namespace Simulacrum.AI.Clients.LLama;

/// <summary>
/// Model-specific preparation, execution mode, and output interpretation.
/// </summary>
internal interface ILLamaRerankingProfile
{
    bool IsCausal { get; }
    int OutputWidth { get; }
    RerankScoreKind ScoreKind { get; }
    LLamaToken[] Prepare(ILLamaRerankingBackend backend, string query, string document, string? instruction);
    float ReadScore(float[] output);
}
