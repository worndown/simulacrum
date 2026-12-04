namespace Simulacrum.AI;

/// <summary>
/// Available evidence about model support, independently of provider implementation.
/// </summary>
public enum LLamaSupportState
{
    /// <summary>
    /// Available evidence does not establish model support.
    /// </summary>
    Unknown,

    /// <summary>
    /// Available evidence indicates that the model does not support the capability.
    /// </summary>
    Unsupported,

    /// <summary>
    /// Available evidence indicates model support, which may still require native verification.
    /// </summary>
    Supported
}

/// <summary>
/// Whether evidence has been checked against loaded native resources.
/// </summary>
public enum LLamaVerificationStatus
{
    /// <summary>
    /// Support has not been checked against loaded native resources.
    /// </summary>
    Unverified,

    /// <summary>
    /// Support has been checked against loaded native resources.
    /// </summary>
    Verified
}

/// <summary>
/// Origin of a capability observation.
/// </summary>
public enum LLamaEvidenceSource
{
    /// <summary>
    /// Evidence obtained from model metadata.
    /// </summary>
    Metadata,

    /// <summary>
    /// Evidence supplied through configuration.
    /// </summary>
    Configuration,

    /// <summary>
    /// Evidence obtained from loaded runtime resources.
    /// </summary>
    Runtime,

    /// <summary>
    /// Evidence supplied by the provider implementation.
    /// </summary>
    Provider
}

/// <summary>
/// A single immutable capability observation.
/// </summary>
/// <param name="Source">The origin of the capability observation.</param>
/// <param name="Description">The evidence supporting the observation.</param>
public sealed record LLamaCapabilityEvidence(LLamaEvidenceSource Source, string Description);

/// <summary>
/// Provider availability, model evidence, and native verification for one capability.
/// </summary>
public sealed class LLamaCapability
{
    /// <summary>
    /// Initializes a capability with provider availability, model support, verification, and supporting evidence.
    /// </summary>
    public LLamaCapability(bool isSupported, LLamaSupportState modelSupport,
        LLamaVerificationStatus verification, IEnumerable<LLamaCapabilityEvidence> evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        this.IsSupported = isSupported;
        this.ModelSupport = modelSupport;
        this.Verification = verification;
        this.Evidence = Array.AsReadOnly(evidence.ToArray());
    }

    /// <summary>
    /// Whether the provider currently offers this capability.
    /// </summary>
    public bool IsSupported { get; }

    /// <summary>
    /// Model evidence; Supported with Unverified verification is only an inference.
    /// </summary>
    public LLamaSupportState ModelSupport { get; }
    
    /// <summary>
    /// Verification status.
    /// </summary>
    public LLamaVerificationStatus Verification { get; }
    
    /// <summary>
    /// Capabilities report.
    /// </summary>
    public IReadOnlyList<LLamaCapabilityEvidence> Evidence { get; }
}

/// <summary>
/// Immutable snapshot stored in model Properties["llama.capabilities"] and client services.
/// </summary>
/// <param name="Text">The model's text capability.</param>
/// <param name="Image">The model's image capability.</param>
/// <param name="Audio">The model's audio capability.</param>
/// <param name="Pdf">The model's PDF capability.</param>
/// <param name="Functions">The model's function-calling capability.</param>
public sealed record LLamaCapabilityReport(
    LLamaCapability Text,
    LLamaCapability Image,
    LLamaCapability Audio,
    LLamaCapability Pdf,
    LLamaCapability Functions);
