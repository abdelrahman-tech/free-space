using FreeSpace.Application.Abstractions;
using FreeSpace.Application.Common;
using FreeSpace.Domain.Devices;
using FreeSpace.Infrastructure.Postgres;

namespace FreeSpace.Infrastructure.Persistence;

public sealed class PostgresDeviceRepository(PgDataSource dataSource) : IDeviceRepository
{
    private const string SelectDevices = """
        SELECT device_id, instructor_id, label, public_key, key_algorithm, key_fingerprint, attestation_verified, status::text AS status, enrolled_at, approved_at
          FROM devices
        """;

    public async Task<Device?> FindByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        await using PgSession session = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        PgResultSet result = await session.QueryAsync(SelectDevices + " WHERE device_id = $1", [id], cancellationToken).ConfigureAwait(false);
        return result.Rows.Count == 0 ? null : Map(result.Rows[0]);
    }

    public async Task<Device?> FindByFingerprintAsync(string keyFingerprint, CancellationToken cancellationToken)
    {
        await using PgSession session = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        PgResultSet result = await session.QueryAsync(SelectDevices + " WHERE key_fingerprint = $1", [keyFingerprint ?? string.Empty], cancellationToken).ConfigureAwait(false);
        return result.Rows.Count == 0 ? null : Map(result.Rows[0]);
    }

    public async Task<IReadOnlyList<Device>> ListAsync(DeviceStatus? status, Guid? instructorId, CancellationToken cancellationToken)
    {
        await using PgSession session = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        PgResultSet result = await session.QueryAsync(
            SelectDevices + " WHERE ($1::device_status IS NULL OR status = $1::device_status) AND ($2::uuid IS NULL OR instructor_id = $2::uuid) ORDER BY enrolled_at, device_id",
            [status is { } value ? EnumLabels.ToLabel(value) : null, instructorId], cancellationToken).ConfigureAwait(false);
        return result.Rows.Select(Map).ToList();
    }

    public async Task AddAsync(Device device, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        await using PgSession session = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await session.ExecuteAsync(
                """
                INSERT INTO devices (device_id, instructor_id, label, public_key, key_algorithm, key_fingerprint, attestation_verified, status, enrolled_at, approved_at)
                VALUES ($1, $2, $3, $4, $5, $6, $7, $8::device_status, $9, $10)
                """,
                [device.Id, device.InstructorId, device.Label, device.PublicKey, device.KeyAlgorithm, device.KeyFingerprint, device.AttestationVerified,
                 EnumLabels.ToLabel(device.Status), device.EnrolledAt, device.ApprovedAt], cancellationToken).ConfigureAwait(false);
        }
        catch (PgException error) when (error.IsUniqueViolation)
        {
            throw new ConflictException("This device key is already enrolled.");
        }
        catch (PgException error) when (error.IsForeignKeyViolation)
        {
            throw new NotFoundException("The instructor does not exist.");
        }
    }

    public async Task UpdateAsync(Device device, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        await using PgSession session = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        int updated = await session.ExecuteAsync("UPDATE devices SET status = $2::device_status, approved_at = $3 WHERE device_id = $1",
            [device.Id, EnumLabels.ToLabel(device.Status), device.ApprovedAt], cancellationToken).ConfigureAwait(false);
        if (updated == 0) throw new NotFoundException("The device does not exist.");
    }

    private static Device Map(PgRow row) => new(row.GetGuid("device_id"), row.GetGuid("instructor_id"), row.GetStringOrNull("label"), row.GetString("public_key"),
        row.GetString("key_algorithm"), row.GetString("key_fingerprint"), row.GetBoolean("attestation_verified"), EnumLabels.Parse<DeviceStatus>(row.GetString("status")),
        row.GetDateTimeOffset("enrolled_at"), row.GetDateTimeOffsetOrNull("approved_at"));
}

public sealed class PostgresScanChallengeRepository(PgDataSource dataSource) : IScanChallengeRepository
{
    public async Task AddAsync(ScanChallenge challenge, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(challenge);
        await using PgSession session = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await session.ExecuteAsync(
                "INSERT INTO scan_challenges (challenge_id, device_id, nonce, issued_at, expires_at, consumed) VALUES ($1, $2, $3, $4, $5, $6)",
                [challenge.Id, challenge.DeviceId, challenge.Nonce.ToArray(), challenge.IssuedAt, challenge.ExpiresAt, challenge.Consumed], cancellationToken).ConfigureAwait(false);
        }
        catch (PgException error) when (error.IsForeignKeyViolation)
        {
            throw new NotFoundException("The device does not exist.");
        }
        catch (PgException error) when (error.IsUniqueViolation)
        {
            throw new ConflictException("A challenge with this identifier or nonce already exists.");
        }
    }

    public async Task<ScanChallenge?> FindByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        await using PgSession session = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        PgResultSet result = await session.QueryAsync(
            "SELECT challenge_id, device_id, nonce, issued_at, expires_at, consumed FROM scan_challenges WHERE challenge_id = $1", [id], cancellationToken).ConfigureAwait(false);
        if (result.Rows.Count == 0) return null;
        PgRow row = result.Rows[0];
        return new ScanChallenge(row.GetGuid("challenge_id"), row.GetGuid("device_id"), row.GetBytes("nonce"), row.GetDateTimeOffset("issued_at"), row.GetDateTimeOffset("expires_at"), row.GetBoolean("consumed"));
    }

    public async Task<bool> TryConsumeAsync(Guid challengeId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using PgSession session = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        // A single conditional UPDATE is the whole race protection: of any number of concurrent callers exactly one sees "1 row".
        int updated = await session.ExecuteAsync(
            "UPDATE scan_challenges SET consumed = true WHERE challenge_id = $1 AND NOT consumed AND expires_at >= $2",
            [challengeId, now], cancellationToken).ConfigureAwait(false);
        return updated == 1;
    }

    public async Task<int> DeleteExpiredAsync(DateTimeOffset expiredBefore, CancellationToken cancellationToken)
    {
        await using PgSession session = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        return await session.ExecuteAsync("DELETE FROM scan_challenges WHERE expires_at < $1", [expiredBefore], cancellationToken).ConfigureAwait(false);
    }
}
