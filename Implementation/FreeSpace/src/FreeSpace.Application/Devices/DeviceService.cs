using FreeSpace.Application.Abstractions;
using FreeSpace.Application.Common;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Devices;
using FreeSpace.Domain.Users;

namespace FreeSpace.Application.Devices;

public sealed record DeviceOptions(int MaximumLiveDevicesPerInstructor = 5, TimeSpan? ChallengeLifetime = null)
{
    public TimeSpan EffectiveChallengeLifetime => ChallengeLifetime ?? ScanChallenge.DefaultLifetime;
}

/// <summary>UC-6 / UC-8: enrol, approve and revoke devices; issue scan challenges and verify signed scans.</summary>
public sealed class DeviceService
{
    private static readonly TimeSpan ChallengeRetention = TimeSpan.FromHours(1);

    private readonly IDeviceRepository _devices;
    private readonly IScanChallengeRepository _challenges;
    private readonly IAttestationVerifier _attestation;
    private readonly TimeProvider _clock;
    private readonly DeviceOptions _options;

    public DeviceService(IDeviceRepository devices, IScanChallengeRepository challenges, IAttestationVerifier attestation,
        TimeProvider clock, DeviceOptions? options = null)
    {
        _devices = devices;
        _challenges = challenges;
        _attestation = attestation;
        _clock = clock;
        _options = options ?? new DeviceOptions();
        if (_options.MaximumLiveDevicesPerInstructor < 1)
            throw new DomainValidationException(nameof(options), "MaximumLiveDevicesPerInstructor must be at least 1.");
    }

    /// <summary>An instructor registers a phone/browser key pair; it stays PENDING until an administrator approves it.</summary>
    public async Task<Device> EnrollDeviceAsync(Actor actor, string publicKeyBase64, string? label, byte[]? attestationEvidence, CancellationToken cancellationToken)
    {
        actor.RequireUserType(UserType.Instructor);
        string fingerprint = Device.ComputeFingerprint(publicKeyBase64); // validates the key before any lookup

        if (await _devices.FindByFingerprintAsync(fingerprint, cancellationToken) is not null)
            throw new ConflictException("This device key is already enrolled.");
        IReadOnlyList<Device> own = await _devices.ListAsync(null, actor.UserId, cancellationToken);
        if (own.Count(device => device.Status != DeviceStatus.Revoked) >= _options.MaximumLiveDevicesPerInstructor)
            throw new ConflictException($"You can have at most {_options.MaximumLiveDevicesPerInstructor} active devices. Revoke one first.");

        bool attested = attestationEvidence is { Length: > 0 }
                        && await _attestation.VerifyAsync(attestationEvidence, publicKeyBase64, cancellationToken);
        Device device = Device.Enroll(actor.UserId, label, publicKeyBase64, attested, _clock.GetUtcNow());
        await _devices.AddAsync(device, cancellationToken);
        return device;
    }

    public async Task<Device> ApproveDeviceAsync(Actor actor, Guid deviceId, CancellationToken cancellationToken)
    {
        actor.Require(PermissionCodes.ManageDevices);
        Device device = await _devices.FindByIdAsync(deviceId, cancellationToken) ?? throw new NotFoundException("Device not found.");
        device.Approve(_clock.GetUtcNow());
        await _devices.UpdateAsync(device, cancellationToken);
        return device;
    }

    /// <summary>Administrators can revoke any device; an instructor can revoke their own (lost phone).</summary>
    public async Task<Device> RevokeDeviceAsync(Actor actor, Guid deviceId, CancellationToken cancellationToken)
    {
        Device device = await _devices.FindByIdAsync(deviceId, cancellationToken) ?? throw new NotFoundException("Device not found.");
        if (device.InstructorId != actor.UserId && !actor.Has(PermissionCodes.ManageDevices))
            throw new NotFoundException("Device not found."); // do not reveal other people's devices
        device.Revoke();
        await _devices.UpdateAsync(device, cancellationToken);
        return device;
    }

    public Task<IReadOnlyList<Device>> ListDevicesAsync(Actor actor, DeviceStatus? status, Guid? instructorId, CancellationToken cancellationToken)
    {
        actor.Require(PermissionCodes.ManageDevices);
        return _devices.ListAsync(status, instructorId, cancellationToken);
    }

    public Task<IReadOnlyList<Device>> ListMyDevicesAsync(Actor actor, CancellationToken cancellationToken)
    {
        actor.RequireUserType(UserType.Instructor);
        return _devices.ListAsync(null, actor.UserId, cancellationToken);
    }

    /// <summary>Issues a short-lived single-use nonce that the approved device must sign for its next scan.</summary>
    public async Task<ScanChallenge> IssueChallengeAsync(Actor actor, Guid deviceId, CancellationToken cancellationToken)
    {
        actor.RequireUserType(UserType.Instructor);
        actor.Require(PermissionCodes.CheckIn);
        Device device = await _devices.FindByIdAsync(deviceId, cancellationToken) ?? throw new NotFoundException("Device not found.");
        if (device.InstructorId != actor.UserId)
            throw new NotFoundException("Device not found.");
        if (!device.IsUsable())
            throw new ForbiddenException("This device is not approved.");

        ScanChallenge challenge = ScanChallenge.Issue(device.Id, _clock.GetUtcNow(), _options.EffectiveChallengeLifetime);
        await _challenges.AddAsync(challenge, cancellationToken);
        return challenge;
    }

    /// <summary>
    /// True only when the device is approved and owned by the caller, the challenge belongs to it and is still valid, and the
    /// signature over <c>nonce ‖ qrToken ‖ deviceId</c> checks out. The challenge is burned <em>before</em> the signature is
    /// examined, so a failed attempt cannot be retried with the same nonce.
    /// </summary>
    public async Task<bool> VerifyScanAsync(Actor actor, Guid deviceId, Guid challengeId, string? qrToken, byte[]? signature, CancellationToken cancellationToken)
    {
        if (actor.UserType != UserType.Instructor) return false;
        Device? device = await _devices.FindByIdAsync(deviceId, cancellationToken);
        if (device is null || device.InstructorId != actor.UserId || !device.IsUsable()) return false;

        ScanChallenge? challenge = await _challenges.FindByIdAsync(challengeId, cancellationToken);
        if (challenge is null || challenge.DeviceId != device.Id) return false;
        if (!await _challenges.TryConsumeAsync(challengeId, _clock.GetUtcNow(), cancellationToken)) return false;

        try { return device.VerifySignature(ScanMessage.Build(challenge.Nonce.Span, qrToken!, device.Id), signature); }
        catch (DomainValidationException) { return false; } // blank or oversized token
    }

    /// <summary>Housekeeping: removes challenges that expired more than an hour ago.</summary>
    public Task<int> PurgeExpiredChallengesAsync(CancellationToken cancellationToken)
        => _challenges.DeleteExpiredAsync(_clock.GetUtcNow() - ChallengeRetention, cancellationToken);
}
