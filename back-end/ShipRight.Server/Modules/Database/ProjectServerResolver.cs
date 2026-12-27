using ShipRight.Modules.Projects;
using ShipRight.Modules.Servers;

namespace ShipRight.Modules.Database;

/// <summary>
/// The server a project connects to. A project keeps its own snapshot of its server, which can be older or emptier
/// than the server record: database-only and imported projects may carry no SSH key there while the linked server
/// record holds it. Connection work therefore reads the server record when there is one, and only falls back to the
/// project's snapshot for values the record does not have.
/// </summary>
public static class ProjectServerResolver
{
    public static async Task<ProjectConfig> ResolveAsync(ProjectConfig project, IServerStore? servers)
    {
        if (servers is null) return project;

        var serverId = string.IsNullOrWhiteSpace(project.ServerId) ? project.Server.Id : project.ServerId;
        if (string.IsNullOrWhiteSpace(serverId)) return project;

        if (await servers.GetByIdAsync(serverId) is not { } stored) return project;

        var local = project.Server;
        static string Prefer(string storedValue, string localValue) =>
            string.IsNullOrWhiteSpace(storedValue) ? localValue : storedValue;

        return project with
        {
            ServerId = string.IsNullOrWhiteSpace(project.ServerId) ? serverId : project.ServerId,
            Server = local with
            {
                Id = Prefer(stored.Id, string.IsNullOrWhiteSpace(local.Id) ? serverId : local.Id),
                Name = Prefer(stored.Name, local.Name),
                Host = Prefer(stored.Host, local.Host),
                Username = Prefer(stored.Username, local.Username),
                SshKeyPath = Prefer(stored.SshKeyPath, local.SshKeyPath),
                BaseDomain = Prefer(stored.BaseDomain, local.BaseDomain),
                TailnetId = Prefer(stored.TailnetId, local.TailnetId),
                RemoteWorkingDir = Prefer(stored.RemoteWorkingDir, local.RemoteWorkingDir),
                RebuildScript = Prefer(stored.RebuildScript, local.RebuildScript),
                ManagedSshKey = stored.ManagedSshKey || local.ManagedSshKey,
                ManagedSshKeyAuthorized = stored.ManagedSshKeyAuthorized || local.ManagedSshKeyAuthorized,
            },
        };
    }
}
