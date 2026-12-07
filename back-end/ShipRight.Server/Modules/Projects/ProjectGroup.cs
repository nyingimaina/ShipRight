namespace ShipRight.Modules.Projects;

/// <summary>
/// A named place projects can live. One parent at most, and it owns nothing: it never carries settings, secrets or
/// permissions, so moving a project into or out of one changes only where it is listed.
/// </summary>
public sealed record ProjectGroup
{
    public string Id { get; init; } = string.Empty;
    public string? ParentId { get; init; }
    public string Name { get; init; } = string.Empty;
    public DateTime CreatedAt { get; init; }
    public DateTime ModifiedAt { get; init; }
}

public interface IProjectGroupStore
{
    int Count { get; }
    Task<List<ProjectGroup>> GetAllAsync();
    Task<ProjectGroup?> GetByIdAsync(string id);
    Task<ProjectGroup?> GetByNameAsync(string? parentId, string name);
    Task SaveAsync(ProjectGroup group);
    Task DeleteAsync(string id);
}
