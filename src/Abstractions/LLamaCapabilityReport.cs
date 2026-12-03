namespace Simulacrum.AI;

/// <summary>
/// Available evidence about model support, independently of provider implementation.
/// </summary>
public enum LLamaSupportState
{
    Unknown,
    Unsupported,
    Supported
}

/// <summary>
/// Whether evidence has been checked against loaded native resources.
/// </summary>
public enum LLamaVerificationStatus
{
    Unverified,
    Verified
}

/// <summary>
/// Origin of a capability observation.
/// </summary>
public enum LLamaEvidenceSource
{
    Metadata,
    Configuration,
    Runtime,
    Provider
}

/// <summary>
/// A single immutable capability observation.
/// </summary>
public sealed record LLamaCapabilityEvidence(LLamaEvidenceSource Source, string Description);

/// <summary>
/// Provider availability, model evidence, and native verification for one capability.
/// </summary>
public sealed class LLamaCapability
{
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
public sealed record LLamaCapabilityReport(
    LLamaCapability Text,
    LLamaCapability Image,
    LLamaCapability Audio,
    LLamaCapability Pdf,
    LLamaCapability Functions);
