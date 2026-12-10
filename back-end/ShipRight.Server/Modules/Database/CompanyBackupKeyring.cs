using System.Collections.Concurrent;
using ShipRight.Shared.Tenancy;

namespace ShipRight.Modules.Database;

/// <summary>
/// The hosted version's keyring: one per company, so a recovery file opens only that company's backups. The older
/// shared keyring is kept for reading backups made before the split. It is never listed, exported or used to write.
/// </summary>
public sealed class CompanyBackupKeyring(string dataDir, ICompanyContext context, Func<string, Task<Guid>> companyOfProject)
    : BackupKeyring(dataDir)
{
    private readonly ConcurrentDictionary<Guid, BackupKeyring> _rings = new();
    private readonly BackupKeyring _shared = new(dataDir);
    private readonly bool _hasSharedRing = File.Exists(Path.Combine(dataDir, "backup-keyring.json"));

    private BackupKeyring For(Guid company) =>
        _rings.GetOrAdd(company, id => new BackupKeyring(Path.Combine(dataDir, "companies", id.ToString("N"))));

    private BackupKeyring Mine => For(context.RequireCompanyId());

    public override async Task<BackupKey> GetActiveForProjectAsync(string projectId, CancellationToken ct = default) =>
        await For(await companyOfProject(projectId)).GetActiveAsync(ct);

    public override Task<BackupKey> GetActiveAsync(CancellationToken ct = default) => Mine.GetActiveAsync(ct);

    public override async Task<byte[]?> FindKeyAsync(string keyId, CancellationToken ct = default) =>
        await Mine.FindKeyAsync(keyId, ct) ?? (_hasSharedRing ? await _shared.FindKeyAsync(keyId, ct) : null);

    public override Task<IReadOnlyList<BackupKeyInfo>> ListAsync(CancellationToken ct = default) => Mine.ListAsync(ct);
    public override Task<BackupKey> RotateAsync(CancellationToken ct = default) => Mine.RotateAsync(ct);
    public override Task RetireAsync(string keyId, CancellationToken ct = default) => Mine.RetireAsync(keyId, ct);
    public override Task<RecoveryFile> ExportAsync(CancellationToken ct = default) => Mine.ExportAsync(ct);
}
