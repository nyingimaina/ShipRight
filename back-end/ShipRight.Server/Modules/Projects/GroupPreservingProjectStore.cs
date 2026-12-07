namespace ShipRight.Modules.Projects;

/// <summary>
/// The old edit wizard rebuilds a project from the fields it knows, and it does not know about groups. A save that
/// does not mention a group (null) must not quietly pull the project out of the group it is in; an empty string is
/// the explicit "ungroup" the Projects page sends.
/// </summary>
public class GroupPreservingProjectStore(IProjectStore inner) : IProjectStore
{
    public int Count => inner.Count;

    public Task<List<ProjectConfig>> GetAllAsync() => inner.GetAllAsync();

    public Task<ProjectConfig?> GetByIdAsync(string id) => inner.GetByIdAsync(id);

    public Task<ProjectConfig?> GetByNameAsync(string name) => inner.GetByNameAsync(name);

    public async Task SaveAsync(ProjectConfig project)
    {
        if (project.GroupId is null)
        {
            var existing = await inner.GetByIdAsync(project.Id);
            if (existing?.GroupId is not null)
                project = project with { GroupId = existing.GroupId };
        }

        await inner.SaveAsync(project);
    }

    public Task DeleteAsync(string id) => inner.DeleteAsync(id);
}
