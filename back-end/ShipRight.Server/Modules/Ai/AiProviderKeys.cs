using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Rocket.Libraries.DatabaseIntegrator;
using ShipRight.Modules.Platform;
using ShipRight.Shared.Tenancy;

namespace ShipRight.Modules.Ai;

/// <summary>
/// The root encryption key. It comes from the environment when a deployment sets it; otherwise ShipRight creates one
/// in its own data directory on first use, so a novice never has to run a command. Each company still gets its own
/// data key derived from this root, so one company's ciphertext cannot be read by another.
/// </summary>
public sealed class SecretProtectorProvider
{
    private readonly object _gate = new();
    private readonly string? _managedPath;
    private readonly bool _environmentSet;
    private SecretProtector? _protector;
    private string? _problem;

    public SecretProtectorProvider() : this(Environment.GetEnvironmentVariable(SecretProtector.SettingName), null)
    {
    }

    public SecretProtectorProvider(string? value) : this(value, null)
    {
    }

    public SecretProtectorProvider(string? value, string? managedKeyPath)
    {
        _managedPath = managedKeyPath;
        _environmentSet = !string.IsNullOrWhiteSpace(value);
        if (_environmentSet)
        {
            TryUse(value!, "environment");
            return;
        }

        LoadOrCreateManaged();
    }

    /// <summary>True when a usable key is loaded (from the environment or the server's own file).</summary>
    public bool IsConfigured => _protector is not null;

    /// <summary>"environment" or "server"; null when no key could be loaded.</summary>
    public string? Source { get; private set; }

    /// <summary>A plain reason the key could not be used, so the screen can say what to do next.</summary>
    public string? Problem => _problem;

    public SecretProtector Get() => _protector
        ?? throw new InvalidOperationException(_problem ?? "No encryption key is available on this server.");

    /// <summary>
    /// Makes sure a server-managed key exists. Returns true only when it had to create one; an environment key or an
    /// existing file is left exactly as it is, so stored keys keep working.
    /// </summary>
    public bool EnsureManagedKey()
    {
        lock (_gate)
        {
            if (_protector is not null) return false;
            if (_environmentSet) return false;   // a broken environment value is fixed there, never overridden

            // A managed file that cannot be read is set aside, never overwritten: an expert can still find the bytes,
            // and the button restores a working server for everyone else.
            if (_managedPath is not null && _problem is not null && File.Exists(_managedPath))
            {
                try
                {
                    File.Move(_managedPath, $"{_managedPath}.damaged-{DateTime.UtcNow:yyyyMMddHHmmss}");
                    _problem = null;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _problem = $"ShipRight could not replace the damaged key file at {_managedPath}: {ex.Message}";
                    return false;
                }
            }

            if (LoadOrCreateManaged()) return Source == "server";
            return false;
        }
    }

    private bool LoadOrCreateManaged()
    {
        if (_managedPath is null) return false;

        lock (_gate)
        {
            try
            {
                if (File.Exists(_managedPath))
                {
                    TryUse(File.ReadAllText(_managedPath), "server");
                    return _protector is not null;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(_managedPath)!);
                var value = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
                try
                {
                    using (var stream = new FileStream(_managedPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    using (var writer = new StreamWriter(stream))
                        writer.Write(value);
                    RestrictToOwner(_managedPath);
                }
                catch (IOException) when (File.Exists(_managedPath))
                {
                    // Another instance created it a moment earlier: use that one, never overwrite it.
                    value = File.ReadAllText(_managedPath);
                }

                TryUse(value, "server");
                return _protector is not null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _problem = $"ShipRight could not create its encryption key at {_managedPath}: {ex.Message}";
                return false;
            }
        }
    }

    private void TryUse(string value, string source)
    {
        try
        {
            _protector = new SecretProtector(SecretProtector.ParseKey(value));
            Source = source;
            _problem = null;
        }
        catch (InvalidOperationException ex)
        {
            _protector = null;
            Source = null;
            _problem = ex.Message;
        }
    }

    private static void RestrictToOwner(string path)
    {
        if (OperatingSystem.IsWindows()) return;   // the data directory already sits under the service account
        try { File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
        catch (Exception) { /* best effort: the file is still under the service account */ }
    }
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
    public static IServiceCollection AddAiKeys(this IServiceCollection services, string dataDir)
    {
        services.AddSingleton(_ => new SecretProtectorProvider(
            Environment.GetEnvironmentVariable(SecretProtector.SettingName),
            Path.Combine(dataDir, "secrets.key")));
        services.AddSingleton<IAiProviderKeyStore, MariaDbAiProviderKeyStore>();
        services.AddSingleton<AiKeyResolver>();
        services.AddSingleton<IAiSettings, MariaDbAiSettings>();
        return services;
    }
}
