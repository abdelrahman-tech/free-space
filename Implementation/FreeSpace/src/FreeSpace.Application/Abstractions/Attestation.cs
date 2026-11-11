namespace FreeSpace.Application.Abstractions;

/// <summary>
/// Verifies platform key attestation (Android Key Attestation / iOS App Attest) proving that a device key lives in hardware.
/// Browsers cannot produce such evidence, so the default implementation reports "not verified".
/// </summary>
public interface IAttestationVerifier
{
    Task<bool> VerifyAsync(byte[] attestation, string publicKeyBase64, CancellationToken cancellationToken);
}

/// <summary>Default verifier for web enrolment: no attestation is ever accepted.</summary>
public sealed class NoAttestationVerifier : IAttestationVerifier
{
    public Task<bool> VerifyAsync(byte[] attestation, string publicKeyBase64, CancellationToken cancellationToken) => Task.FromResult(false);
}
