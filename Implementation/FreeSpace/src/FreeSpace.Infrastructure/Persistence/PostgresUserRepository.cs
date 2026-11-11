using System.Text.Json;
using FreeSpace.Application.Abstractions;
using FreeSpace.Application.Common;
using FreeSpace.Domain.Users;
using FreeSpace.Infrastructure.Postgres;

namespace FreeSpace.Infrastructure.Persistence;

public sealed class PostgresUserRepository(PgDataSource dataSource) : IUserRepository
{
    // One round trip and one snapshot: the permissions of each user are aggregated into a JSON array.
    private const string SelectUsers = """
        SELECT u.user_id, u.user_type::text AS user_type, u.username, u.password_hash, u.full_name, u.email, u.is_active, u.created_at,
               i.employee_id, i.title::text AS title, i.department, a.office,
               COALESCE((SELECT json_agg(json_build_object('code', p.code, 'description', p.description) ORDER BY p.code)
                           FROM user_permissions up JOIN permissions p ON p.permission_id = up.permission_id
                          WHERE up.user_id = u.user_id), '[]'::json)::text AS permissions
          FROM users u
          LEFT JOIN instructors i ON i.user_id = u.user_id
          LEFT JOIN admins a ON a.user_id = u.user_id
        """;

    public async Task<User?> FindByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        await using PgSession session = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        PgResultSet result = await session.QueryAsync(SelectUsers + " WHERE u.user_id = $1", [id], cancellationToken).ConfigureAwait(false);
        return result.Rows.Count == 0 ? null : Map(result.Rows[0]);
    }

    public async Task<User?> FindByUsernameAsync(string username, CancellationToken cancellationToken)
    {
        await using PgSession session = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        PgResultSet result = await session.QueryAsync(SelectUsers + " WHERE lower(u.username) = lower($1)", [username?.Trim() ?? string.Empty], cancellationToken).ConfigureAwait(false);
        return result.Rows.Count == 0 ? null : Map(result.Rows[0]);
    }

    public async Task<IReadOnlyList<User>> ListAsync(UserType? type, CancellationToken cancellationToken)
    {
        await using PgSession session = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        PgResultSet result = await session.QueryAsync(
            SelectUsers + " WHERE ($1::user_type IS NULL OR u.user_type = $1::user_type) ORDER BY lower(u.full_name), u.user_id",
            [type is { } value ? EnumLabels.ToLabel(value) : null], cancellationToken).ConfigureAwait(false);
        return result.Rows.Select(Map).ToList();
    }

    public async Task AddAsync(User user, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        await using PgSession session = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await session.InTransactionAsync(async () =>
            {
                await session.ExecuteAsync(
                    "INSERT INTO users (user_id, user_type, username, password_hash, full_name, email, is_active, created_at) VALUES ($1, $2::user_type, $3, $4, $5, $6, $7, $8)",
                    [user.Id, EnumLabels.ToLabel(user.UserType), user.Username, user.PasswordHash.ToStorageString(), user.FullName, user.Email, user.IsActive, user.CreatedAt],
                    cancellationToken).ConfigureAwait(false);
                switch (user)
                {
                    case Instructor instructor:
                        await session.ExecuteAsync("INSERT INTO instructors (user_id, employee_id, title, department) VALUES ($1, $2, $3::instructor_title, $4)",
                            [instructor.Id, instructor.EmployeeId, EnumLabels.ToLabel(instructor.Title), instructor.Department], cancellationToken).ConfigureAwait(false);
                        break;
                    case Admin admin:
                        await session.ExecuteAsync("INSERT INTO admins (user_id, office) VALUES ($1, $2)", [admin.Id, admin.Office], cancellationToken).ConfigureAwait(false);
                        break;
                    default:
                        throw new NotSupportedException($"Unknown user type {user.GetType().Name}.");
                }
                await ReplacePermissionsAsync(session, user, cancellationToken).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (PgException error) when (error.IsUniqueViolation)
        {
            throw error.ConstraintName switch
            {
                "ux_users_username_ci" => new ConflictException($"The username '{user.Username}' is already taken."),
                "ux_users_email_ci" => new ConflictException("That email address is already used by another account."),
                _ when error.ConstraintName?.StartsWith("instructors_employee_id", StringComparison.Ordinal) == true => new ConflictException("That employee ID is already registered."),
                _ => new ConflictException("The account conflicts with an existing one."),
            };
        }
    }

    public async Task UpdateAsync(User user, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        await using PgSession session = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await session.InTransactionAsync(async () =>
            {
                int updated = await session.ExecuteAsync(
                    "UPDATE users SET full_name = $2, email = $3, password_hash = $4, is_active = $5 WHERE user_id = $1",
                    [user.Id, user.FullName, user.Email, user.PasswordHash.ToStorageString(), user.IsActive], cancellationToken).ConfigureAwait(false);
                if (updated == 0) throw new NotFoundException("The user does not exist.");
                await ReplacePermissionsAsync(session, user, cancellationToken).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (PgException error) when (error.IsUniqueViolation)
        {
            throw new ConflictException("That email address is already used by another account.");
        }
    }

    public async Task<int> CountActiveWithPermissionAsync(string permissionCode, Guid excludingUserId, CancellationToken cancellationToken)
    {
        await using PgSession session = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        PgResultSet result = await session.QueryAsync(
            """
            SELECT count(*) AS n
              FROM users u
              JOIN user_permissions up ON up.user_id = u.user_id
              JOIN permissions p ON p.permission_id = up.permission_id
             WHERE p.code = $1 AND u.is_active AND u.user_id <> $2
            """, [permissionCode, excludingUserId], cancellationToken).ConfigureAwait(false);
        return checked((int)result.Rows[0].GetInt64("n"));
    }

    private static async Task ReplacePermissionsAsync(PgSession session, User user, CancellationToken cancellationToken)
    {
        await session.ExecuteAsync("DELETE FROM user_permissions WHERE user_id = $1", [user.Id], cancellationToken).ConfigureAwait(false);
        foreach (Permission permission in user.Permissions.OrderBy(permission => permission.Code, StringComparer.Ordinal))
        {
            int inserted = await session.ExecuteAsync(
                "INSERT INTO user_permissions (user_id, permission_id) SELECT $1, permission_id FROM permissions WHERE code = $2",
                [user.Id, permission.Code], cancellationToken).ConfigureAwait(false);
            if (inserted == 0) throw new FreeSpace.Domain.Common.DomainValidationException("permissions", $"'{permission.Code}' is not a known permission.");
        }
    }

    private static User Map(PgRow row)
    {
        List<Permission> permissions = [];
        using (JsonDocument document = JsonDocument.Parse(row.GetString("permissions")))
        {
            foreach (JsonElement element in document.RootElement.EnumerateArray())
                permissions.Add(new Permission(element.GetProperty("code").GetString()!, element.GetProperty("description").GetString()));
        }

        Guid id = row.GetGuid("user_id");
        PasswordHash passwordHash = PasswordHash.Parse(row.GetString("password_hash"));
        return EnumLabels.Parse<UserType>(row.GetString("user_type")) switch
        {
            UserType.Instructor => new Instructor(id, row.GetString("username"), row.GetString("full_name"), row.GetStringOrNull("email"), passwordHash,
                row.GetBoolean("is_active"), row.GetDateTimeOffset("created_at"), row.GetString("employee_id"),
                EnumLabels.Parse<InstructorTitle>(row.GetString("title")), row.GetStringOrNull("department"), permissions),
            UserType.Admin => new Admin(id, row.GetString("username"), row.GetString("full_name"), row.GetStringOrNull("email"), passwordHash,
                row.GetBoolean("is_active"), row.GetDateTimeOffset("created_at"), row.GetStringOrNull("office"), permissions),
            var other => throw new InvalidDataException($"Unsupported user type {other}."),
        };
    }
}

public sealed class PostgresPermissionRepository(PgDataSource dataSource) : IPermissionRepository
{
    public async Task<IReadOnlyList<Permission>> ListAsync(CancellationToken cancellationToken)
    {
        await using PgSession session = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        PgResultSet result = await session.QueryAsync("SELECT code, description FROM permissions ORDER BY code", null, cancellationToken).ConfigureAwait(false);
        return result.Rows.Select(row => new Permission(row.GetString("code"), row.GetStringOrNull("description"))).ToList();
    }
}
