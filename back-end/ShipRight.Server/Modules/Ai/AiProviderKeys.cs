using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Rocket.Libraries.DatabaseIntegrator;
using ShipRight.Modules.Platform;
using ShipRight.Shared.Tenancy;

namespace ShipRight.Modules.Ai;

/// <summary>The encryption key, read once. A deployment without one can still run; it just cannot store keys.</summary>
public sealed class SecretProtectorProvider
{
    private readonly string? _value;

    public SecretProtectorProvider() : this(Environment.GetEnvironmentVariable(SecretProtector.SettingName))
    {
    }

    public SecretProtectorProvider(string? value) => _value = value;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_value);

    public SecretProtector Get() => new(SecretProtector.ParseKey(_value));
}

/// <summary>Metadata only. The secret itself is never part of this record and never leaves the server.</summary>
public sealed record AiKeyMetadata(
    string Id,
    string CompanyId,
    FlagScope Scope,
    string ScopeId,
    string Provider,
    string Label,
    string? BaseUrl,
    string? Model,
    string KeyPrefix,
    DateTime Created,
    DateTime? RotatedAt,
    DateTime? LastUsedAt,
    bool Disabled);

public sealed record AiKeyWrite(
    FlagScope Scope,
    string ScopeId,
    string Provider,
    string Label,
    string? BaseUrl,
    string? Model,
    string Secret);

public sealed record ResolvedAiKey(AiKeyMetadata Key, string Secret);

public sealed record AiKeyContext(string CompanyId, string? UserId = null, string? ProjectId = null);

public interface IAiProviderKeyStore
{
    Task<IReadOnlyList<AiKeyMetadata>> ListAsync(CancellationToken ct = default);
    Task<IReadOnlyList<AiKeyMetadata>> ListForAsync(FlagScope scope, string scopeId, CancellationToken ct = default);
    Task<AiKeyMetadata> SaveAsync(AiKeyWrite write, string createdBy, CancellationToken ct = default);
    Task<AiKeyMetadata?> RotateAsync(string id, string secret, CancellationToken ct = default);
    Task<bool> DisableAsync(string id, CancellationToken ct = default);
    Task<string?> GetSecretAsync(string id, CancellationToken ct = default);
}

/// <summary>
/// AI provider keys in MariaDB, always scoped to the caller's company. The secret is encrypted before it reaches the
/// database (AES-GCM, per-company data key, bound to this row), and reads return metadata only unless the resolver
/// explicitly asks for the secret for one call.
/// </summary>
public sealed class MariaDbAiProviderKeyStore(
    IDatabaseHelper<Guid> db, CompanyScope scope, SecretProtectorProvider protector) : IAiProviderKeyStore
{
    private sealed class Row
    {
        public Guid Id { get; set; }
        public Guid CompanyId { get; set; }
        public int Scope { get; set; }
        public Guid ScopeId { get; set; }
        public string Provider { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public string? BaseUrl { get; set; }
        public string? Model { get; set; }
        public string KeyPrefix { get; set; } = string.Empty;
        public byte[] Ciphertext { get; set; } = [];
        public byte[] Nonce { get; set; } = [];
        public string KeyId { get; set; } = string.Empty;
        public DateTime Created { get; set; }
        public DateTime? RotatedAt { get; set; }
        public DateTime? LastUsedAt { get; set; }
        public bool Disabled { get; set; }
    }

    private const string Columns =
        "Id, CompanyId, Scope, ScopeId, Provider, Label, BaseUrl, Model, KeyPrefix, Ciphertext, Nonce, KeyId, Created, RotatedAt, LastUsedAt, Disabled";

    public async Task<IReadOnlyList<AiKeyMetadata>> ListAsync(CancellationToken ct = default)
    {
        var company = scope.Filter();
        var rows = await db.GetManyAsync<Row>(
            $"SELECT {Columns} FROM AiProviderKey WHERE CompanyId = @CompanyId ORDER BY Created DESC",
            new() { ["CompanyId"] = company });
        return rows.Select(ToMetadata).ToList();
    }

    public async Task<IReadOnlyList<AiKeyMetadata>> ListForAsync(FlagScope scopeKind, string scopeId, CancellationToken ct = default)
    {
        var company = scope.Filter();
        if (!Guid.TryParse(scopeId, out var owner)) return [];
        var rows = await db.GetManyAsync<Row>(
            $"SELECT {Columns} FROM AiProviderKey WHERE CompanyId = @CompanyId AND Scope = @Scope AND ScopeId = @ScopeId " +
            "ORDER BY Created DESC",
            new() { ["CompanyId"] = company, ["Scope"] = (int)scopeKind, ["ScopeId"] = owner });
        return rows.Select(ToMetadata).ToList();
    }

    public async Task<AiKeyMetadata> SaveAsync(AiKeyWrite write, string createdBy, CancellationToken ct = default)
    {
        var company = await scope.InsertCompanyAsync();
        if (!Guid.TryParse(write.ScopeId, out var owner))
            throw new InvalidOperationException("Choose who this key belongs to.");

        var id = Guid.NewGuid();
        var context = new SecretContext(id.ToString(), company.ToString(), ((int)write.Scope).ToString(),
            owner.ToString(), write.Provider);
        var sealedValue = protector.Get().Protect(write.Secret, context);

        await db.ExecuteAsync(
            """
            INSERT INTO AiProviderKey
                (Id, CompanyId, Scope, ScopeId, Provider, Label, BaseUrl, Model, KeyPrefix,
                 Ciphertext, Nonce, KeyId, CreatedBy, Created, Disabled)
            VALUES
                (@Id, @CompanyId, @Scope, @ScopeId, @Provider, @Label, @BaseUrl, @Model, @KeyPrefix,
                 @Ciphertext, @Nonce, @KeyId, @CreatedBy, @Created, 0)
            """,
            new Dictionary<string, object>
            {
                ["Id"] = id,
                ["CompanyId"] = company,
                ["Scope"] = (int)write.Scope,
                ["ScopeId"] = owner,
                ["Provider"] = write.Provider,
                ["Label"] = write.Label,
                ["BaseUrl"] = (object?)write.BaseUrl ?? DBNull.Value,
                ["Model"] = (object?)write.Model ?? DBNull.Value,
                ["KeyPrefix"] = Prefix(write.Secret),
                ["Ciphertext"] = sealedValue.Ciphertext,
                ["Nonce"] = sealedValue.Nonce,
                ["KeyId"] = sealedValue.KeyId,
                ["CreatedBy"] = Guid.TryParse(createdBy, out var who) ? who : Guid.Empty,
                ["Created"] = DateTime.UtcNow,
            });

        return new AiKeyMetadata(id.ToString(), company.ToString(), write.Scope, owner.ToString(), write.Provider,
            write.Label, write.BaseUrl, write.Model, Prefix(write.Secret), DateTime.UtcNow, null, null, false);
    }

    public async Task<AiKeyMetadata?> RotateAsync(string id, string secret, CancellationToken ct = default)
    {
        var (company, row) = await FindAsync(id, ct);
        if (row is null) return null;

        var context = Context(company, row);
        var sealedValue = protector.Get().Protect(secret, context);
        var now = DateTime.UtcNow;

        await db.ExecuteAsync(
            "UPDATE AiProviderKey SET Ciphertext = @Ciphertext, Nonce = @Nonce, KeyId = @KeyId, KeyPrefix = @KeyPrefix, " +
            "RotatedAt = @RotatedAt, Disabled = 0 WHERE Id = @Id AND CompanyId = @CompanyId",
            new Dictionary<string, object>
            {
                ["Id"] = row.Id,
                ["CompanyId"] = company,
                ["Ciphertext"] = sealedValue.Ciphertext,
                ["Nonce"] = sealedValue.Nonce,
                ["KeyId"] = sealedValue.KeyId,
                ["KeyPrefix"] = Prefix(secret),
                ["RotatedAt"] = now,
            });

        row.KeyPrefix = Prefix(secret);
        row.RotatedAt = now;
        row.Disabled = false;
        return ToMetadata(row);
    }

    public async Task<bool> DisableAsync(string id, CancellationToken ct = default)
    {
        var company = scope.Filter();
        if (!Guid.TryParse(id, out var keyId)) return false;
        var affected = await db.ExecuteAsync(
            "UPDATE AiProviderKey SET Disabled = 1 WHERE Id = @Id AND CompanyId = @CompanyId",
            new Dictionary<string, object> { ["Id"] = keyId, ["CompanyId"] = company });
        return affected > 0;
    }

    public async Task<string?> GetSecretAsync(string id, CancellationToken ct = default)
    {
        var (company, row) = await FindAsync(id, ct);
        if (row is null || row.Disabled) return null;

        try
        {
            return protector.Get().Unprotect(new EncryptedSecret(row.Ciphertext, row.Nonce, row.KeyId), Context(company, row));
        }
        catch (CryptographicException)
        {
            throw new InvalidOperationException(
                "The stored key could not be read. Check SHIPRIGHT__SECRETS__KEY, or replace the key.");
        }
    }

    private async Task<(Guid Company, Row? Row)> FindAsync(string id, CancellationToken ct)
    {
        var company = scope.Filter();
        if (!Guid.TryParse(id, out var keyId)) return (company!.Value, null);
        var rows = await db.GetManyAsync<Row>(
            $"SELECT {Columns} FROM AiProviderKey WHERE Id = @Id AND CompanyId = @CompanyId",
            new() { ["Id"] = keyId, ["CompanyId"] = company });
        return (company!.Value, rows.FirstOrDefault());
    }

    private static SecretContext Context(Guid company, Row row) =>
        new(row.Id.ToString(), company.ToString(), row.Scope.ToString(), row.ScopeId.ToString(), row.Provider, row.KeyId);

    private static AiKeyMetadata ToMetadata(Row row) => new(
        row.Id.ToString(),
        row.CompanyId.ToString(),
        (FlagScope)row.Scope,
        row.ScopeId.ToString(),
        row.Provider,
        row.Label,
        row.BaseUrl,
        row.Model,
        row.KeyPrefix,
        DateTime.SpecifyKind(row.Created, DateTimeKind.Utc),
        row.RotatedAt is { } rotated ? DateTime.SpecifyKind(rotated, DateTimeKind.Utc) : null,
        row.LastUsedAt is { } used ? DateTime.SpecifyKind(used, DateTimeKind.Utc) : null,
        row.Disabled);

    private static string Prefix(string secret) =>
        secret.Length <= 4 ? "…" : "…" + secret[^4..];
}

/// <summary>
/// Picks the key to use for one call: the person's own key first, then the project's, then the company's. A
/// disabled key is skipped and the next scope is tried, so revoking one key never breaks everything at once.
/// </summary>
public sealed class AiKeyResolver(IAiProviderKeyStore store)
{
    public async Task<ResolvedAiKey?> ResolveAsync(AiKeyContext context, CancellationToken ct = default)
    {
        var candidates = new (FlagScope Scope, string? Id)[]
        {
            (FlagScope.User, context.UserId),
            (FlagScope.Project, context.ProjectId),
            (FlagScope.Company, context.CompanyId),
        };

        foreach (var (scopeKind, owner) in candidates)
        {
            if (string.IsNullOrWhiteSpace(owner)) continue;
            var key = (await store.ListForAsync(scopeKind, owner, ct)).FirstOrDefault(candidate => !candidate.Disabled);
            if (key is null) continue;

            var secret = await store.GetSecretAsync(key.Id, ct);
            if (!string.IsNullOrWhiteSpace(secret)) return new ResolvedAiKey(key, secret);
        }

        return null;
    }
}

public static class AiKeyRegistration
{
    public static IServiceCollection AddAiKeys(this IServiceCollection services)
    {
        services.AddSingleton<SecretProtectorProvider>();
        services.AddSingleton<IAiProviderKeyStore, MariaDbAiProviderKeyStore>();
        services.AddSingleton<AiKeyResolver>();
        return services;
    }
}
