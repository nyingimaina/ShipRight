using System.Text.Json;
using Rocket.Libraries.DatabaseIntegrator;
using ShipRight.Shared.Tenancy;

namespace ShipRight.Modules.Platform;

/// <summary>
/// Feature flags in MariaDB, scoped to the signed-in person's company. A flag row is written once per
/// (company, key, scope, scope id) and updated in place. The precedence rule is shared with the in-memory store.
/// </summary>
public sealed class MariaDbFeatureFlagStore(IDatabaseHelper<Guid> db, CompanyScope scope) : IFeatureFlagStore
{
    private sealed class Row
    {
        public string FlagKey { get; set; } = string.Empty;
        public int Scope { get; set; }
        public string ScopeId { get; set; } = string.Empty;
        public bool Enabled { get; set; }
    }

    public async Task<bool> IsEnabledAsync(string key, FlagContext context, CancellationToken ct = default)
    {
        var flags = await GetAllAsync(ct);
        return FeatureFlagSelection.Best(flags, key, context)?.Enabled ?? false;
    }

    public async Task<IReadOnlyList<FeatureFlag>> GetAllAsync(CancellationToken ct = default)
    {
        var company = scope.Filter();
        var rows = await db.GetManyAsync<Row>(
            "SELECT FlagKey, Scope, ScopeId, Enabled FROM FeatureFlag " +
            "WHERE Deleted = 0 AND CompanyId = @CompanyId ORDER BY FlagKey, Scope",
            new() { ["CompanyId"] = company });

        return rows
            .Select(row => new FeatureFlag(
                row.FlagKey,
                row.Enabled,
                (FlagScope)row.Scope,
                string.IsNullOrEmpty(row.ScopeId) ? null : row.ScopeId))
            .ToList();
    }

    public async Task SetAsync(FeatureFlag flag, CancellationToken ct = default)
    {
        var company = await scope.InsertCompanyAsync();
        var now = DateTime.UtcNow;

        await db.ExecuteAsync(
            """
            INSERT INTO FeatureFlag (Id, CompanyId, FlagKey, Scope, ScopeId, Enabled, Created, Modified)
            VALUES (@Id, @CompanyId, @FlagKey, @Scope, @ScopeId, @Enabled, @Now, @Now)
            ON DUPLICATE KEY UPDATE Enabled = VALUES(Enabled), Modified = VALUES(Modified), Deleted = 0
            """,
            new Dictionary<string, object>
            {
                ["Id"] = Guid.NewGuid(),
                ["CompanyId"] = company,
                ["FlagKey"] = flag.Key,
                ["Scope"] = (int)flag.Scope,
                ["ScopeId"] = flag.ScopeId ?? string.Empty,
                ["Enabled"] = flag.Enabled,
                ["Now"] = now,
            });
    }
}

/// <summary>
/// Shadow proposals in MariaDB. They are recorded per company, never read back into a deployment, and the read is
/// bounded so a busy advisor cannot make the screen slow.
/// </summary>
public sealed class MariaDbShadowProposalStore(IDatabaseHelper<Guid> db, CompanyScope scope) : IShadowProposalStore
{
    public const int MaxReturned = 200;

    private sealed class Row
    {
        public Guid ProjectId { get; set; }
        public string MethodId { get; set; } = string.Empty;
        public string ServicesJson { get; set; } = "[]";
        public string NotesJson { get; set; } = "[]";
        public string Source { get; set; } = string.Empty;
        public DateTime ProposedAt { get; set; }
    }

    public async Task SaveAsync(DeploymentProposal proposal, CancellationToken ct = default)
    {
        var company = await scope.InsertCompanyAsync();

        await db.ExecuteAsync(
            """
            INSERT INTO ShadowProposal (Id, CompanyId, ProjectId, MethodId, ServicesJson, NotesJson, Source, ProposedAt, Created)
            VALUES (@Id, @CompanyId, @ProjectId, @MethodId, @ServicesJson, @NotesJson, @Source, @ProposedAt, @Created)
            """,
            new Dictionary<string, object>
            {
                ["Id"] = Guid.NewGuid(),
                ["CompanyId"] = company,
                ["ProjectId"] = proposal.ProjectId,
                ["MethodId"] = proposal.MethodId,
                ["ServicesJson"] = JsonSerializer.Serialize(proposal.Services),
                ["NotesJson"] = JsonSerializer.Serialize(proposal.Notes),
                ["Source"] = proposal.Source,
                ["ProposedAt"] = proposal.CreatedAt.UtcDateTime,
                ["Created"] = DateTime.UtcNow,
            });
    }

    public async Task<IReadOnlyList<DeploymentProposal>> GetAllAsync(CancellationToken ct = default)
    {
        var company = scope.Filter();
        var rows = await db.GetManyAsync<Row>(
            "SELECT ProjectId, MethodId, ServicesJson, NotesJson, Source, ProposedAt FROM ShadowProposal " +
            "WHERE CompanyId = @CompanyId ORDER BY ProposedAt DESC LIMIT @Max",
            new() { ["CompanyId"] = company, ["Max"] = MaxReturned });

        return rows.Select(row => new DeploymentProposal(
                row.ProjectId.ToString(),
                row.MethodId,
                Read(row.ServicesJson),
                Read(row.NotesJson),
                row.Source,
                new DateTimeOffset(DateTime.SpecifyKind(row.ProposedAt, DateTimeKind.Utc))))
            .ToList();
    }

    private static IReadOnlyList<string> Read(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
