using LLama.Native;

namespace Simulacrum.AI.Clients.LLama;

/// <summary>
/// Installs the process-wide llama.cpp log callback before Simulacrum first uses the native backend.
/// </summary>
internal static class LLamaNativeLogging
{
    static LLamaNativeLogging()
    {
        NativeLogConfig.llama_log_set(static (_, _) => { });
    }

    /// <summary>
    /// Runs the static constructor before creating LLamaSharp model parameters, which can initialize the backend.
    /// </summary>
    internal static void EnsureInitialized()
    {
    }
}
