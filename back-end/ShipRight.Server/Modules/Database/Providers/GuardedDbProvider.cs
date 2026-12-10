using ShipRight.Modules.Projects;
using ShipRight.Shared.Security;

namespace ShipRight.Modules.Database.Providers;

/// <summary>Checks every value before the wrapped provider writes it into a command.</summary>
public sealed class GuardedDbProvider(IDbProvider inner) : IDbProvider
{
    public string ProviderName => inner.ProviderName;
    public string PasswordEnvVar => inner.PasswordEnvVar;
    public string BackupExtension => inner.BackupExtension;
    public BackupTransfer Transfer => inner.Transfer;

    public string BackupCommand(DatabaseConfig cfg) => inner.BackupCommand(WithDatabase(cfg));
    public string BackupFilePath(DatabaseConfig cfg, string opId) => inner.BackupFilePath(cfg, opId);
    public string RestoreCommand(DatabaseConfig cfg, string remoteFilePath) =>
        inner.RestoreCommand(WithDatabase(cfg), ShellInputGuard.RemoteFile(remoteFilePath));
    public string QueryCommand(DatabaseConfig cfg, string remoteFilePath) =>
        inner.QueryCommand(WithDatabase(cfg), ShellInputGuard.RemoteFile(remoteFilePath));
    public string CleanupCommand(string remoteFilePath) => inner.CleanupCommand(ShellInputGuard.RemoteFile(remoteFilePath));
    public string ListDatabasesCommand(DatabaseConfig cfg) => inner.ListDatabasesCommand(Connection(cfg));

    private DatabaseConfig WithDatabase(DatabaseConfig cfg)
    {
        ShellInputGuard.Database(cfg.DatabaseName);
        return Connection(cfg);
    }

    // The password may contain anything, so it is escaped rather than refused. It sits inside double quotes in a
    // script that is itself single-quoted; SqlServerProvider already applies the single-quote layer itself.
    private DatabaseConfig Connection(DatabaseConfig cfg)
    {
        ShellInputGuard.Container(cfg.ContainerName);
        ShellInputGuard.DatabaseUser(cfg.RootUser);
        if (string.IsNullOrEmpty(cfg.RootPassword)) return cfg;

        var password = cfg.RootPassword.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("$", "\\$").Replace("`", "\\`");
        if (inner is not SqlServerProvider) password = password.Replace("'", "'\\''");
        return cfg with { RootPassword = password };
    }
}

public sealed class GuardedDbProviderResolver(IDbProviderResolver inner) : IDbProviderResolver
{
    public IDbProvider Resolve(DbProviderType providerType) => new GuardedDbProvider(inner.Resolve(providerType));
}
