using Rocket.Libraries.DatabaseIntegrator;
using ShipRight.Shared.Tenancy;

namespace ShipRight.Modules.Ai;

public static class AiSettingsText
{
    public const string OffMessage = "AI explanations are off. Turn them on in the AI screen.";
}

/// <summary>
/// What the AI screen may change at runtime. In cloud the answer lives in the database, per company, so a person can
/// switch explanations on without editing a deployment; in desktop the environment remains the only switch.
/// </summary>
public interface IAiSettings
{
    Task<bool> ExplainEnabledAsync(CancellationToken ct = default);
    Task SetExplainAsync(bool enabled, CancellationToken ct = default);
}

public sealed class EnvironmentAiSettings(ExplainSettings settings) : IAiSettings
{
    public Task<bool> ExplainEnabledAsync(CancellationToken ct = default) => Task.FromResult(settings.IsEnabled);

    public Task SetExplainAsync(bool enabled, CancellationToken ct = default) =>
        throw new InvalidOperationException("This desktop install reads the setting from the environment.");
}

public sealed class MariaDbAiSettings(IDatabaseHelper<Guid> db, ICompanyContext company, ExplainSettings environment) : IAiSettings
{
    private sealed class Row
    {
        public Guid CompanyId { get; set; }
        public bool ExplainEnabled { get; set; }
    }

    public async Task<bool> ExplainEnabledAsync(CancellationToken ct = default)
    {
        if (company.CompanyId is not { } id) return environment.IsEnabled;
        var rows = await db.GetManyAsync<Row>(
            "SELECT CompanyId, ExplainEnabled FROM AiSetting WHERE CompanyId = @CompanyId",
            new() { ["CompanyId"] = id });
        return rows.FirstOrDefault() is { } row ? row.ExplainEnabled : environment.IsEnabled;
    }

    public async Task SetExplainAsync(bool enabled, CancellationToken ct = default)
    {
        var id = company.RequireCompanyId();
        await db.ExecuteAsync(
            """
            INSERT INTO AiSetting (CompanyId, ExplainEnabled, UpdatedAt)
            VALUES (@CompanyId, @ExplainEnabled, @UpdatedAt)
            ON DUPLICATE KEY UPDATE ExplainEnabled = @ExplainEnabled, UpdatedAt = @UpdatedAt
            """,
            new Dictionary<string, object>
            {
                ["CompanyId"] = id,
                ["ExplainEnabled"] = enabled,
                ["UpdatedAt"] = DateTime.UtcNow,
            });
    }
}
