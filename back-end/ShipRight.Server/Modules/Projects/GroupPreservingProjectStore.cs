namespace ShipRight.Modules.Projects;

/// <summary>
/// The old edit wizard rebuilds a project from the fields it knows, and it does not know about groups or public
/// networking. A save that does not mention them (null) must not quietly remove the project from its group or take a
/// live app off the internet; an empty group string is the explicit "ungroup" the Projects page sends.
/// </summary>
public class GroupPreservingProjectStore(IProjectStore inner) : IProjectStore
{
    public int Count => inner.Count;

    public Task<List<ProjectConfig>> GetAllAsync() => inner.GetAllAsync();

    public Task<ProjectConfig?> GetByIdAsync(string id) => inner.GetByIdAsync(id);

    public Task<ProjectConfig?> GetByNameAsync(string name) => inner.GetByNameAsync(name);

    public async Task SaveAsync(ProjectConfig project)
    {
        if (project.GroupId is null || project.Networking is null)
        {
            var existing = await inner.GetByIdAsync(project.Id);
            if (existing is null)
            {
                await inner.SaveAsync(project);
                return;
            }
            if (project.GroupId is null && existing.GroupId is not null)
                project = project with { GroupId = existing.GroupId };
            if (project.Networking is null && existing.Networking is not null)
                project = project with { Networking = existing.Networking };
        }

        await inner.SaveAsync(project);
    }

    public Task DeleteAsync(string id) => inner.DeleteAsync(id);
}
