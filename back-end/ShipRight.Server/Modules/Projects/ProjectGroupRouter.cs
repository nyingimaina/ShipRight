using Serilog;

namespace ShipRight.Modules.Projects;

/// <summary>
/// Named places a project can be listed in. A group is navigation only: it never owns settings, secrets or
/// permissions, so moving a project into or out of one changes only where it appears.
/// </summary>
public static class ProjectGroupRouter
{
    public sealed record GroupInput(string? Name, string? ParentId);

    private const string Ungroup = "none";

    public static void MapProjectGroupRoutes(this WebApplication app)
    {
        app.MapGet("/api/project-groups", async (IProjectGroupStore store) =>
            Results.Ok((await store.GetAllAsync()).OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)));

        app.MapPost("/api/project-groups", (GroupInput input, IProjectGroupStore store) =>
            HandleCreateAsync(input, store));

        app.MapPut("/api/project-groups/{id}", (string id, GroupInput input, IProjectGroupStore store) =>
            HandleUpdateAsync(id, input, store));

        // Empty by default. A group that holds projects needs a destination: ?moveTo=<group id> or ?moveTo=none.
        app.MapDelete("/api/project-groups/{id}", (string id, string? moveTo, IProjectGroupStore groups, IProjectStore projects) =>
            HandleDeleteAsync(id, moveTo, groups, projects));
    }

    internal static async Task<IResult> HandleCreateAsync(GroupInput input, IProjectGroupStore store)
    {
        var errors = await ValidateAsync(input, store, selfId: null);
        if (errors.Count > 0) return Results.BadRequest(errors);

        var now = DateTime.UtcNow;
        var group = new ProjectGroup
        {
            Id = Guid.NewGuid().ToString(),
            ParentId = Clean(input.ParentId),
            Name = input.Name!.Trim(),
            CreatedAt = now,
            ModifiedAt = now,
        };
        await store.SaveAsync(group);
        Log.Information("Project group created: {GroupId} ({GroupName})", group.Id, group.Name);
        return Results.Created($"/api/project-groups/{group.Id}", group);
    }

    internal static async Task<IResult> HandleUpdateAsync(string id, GroupInput input, IProjectGroupStore store)
    {
        var existing = await store.GetByIdAsync(id);
        if (existing is null)
            return Results.NotFound(ProjectRouter.Error($"Group '{id}' not found."));

        var errors = await ValidateAsync(input, store, selfId: id);
        if (errors.Count > 0) return Results.BadRequest(errors);

        var updated = existing with
        {
            ParentId = Clean(input.ParentId),
            Name = input.Name!.Trim(),
            ModifiedAt = DateTime.UtcNow,
        };
        await store.SaveAsync(updated);
        Log.Information("Project group updated: {GroupId} ({GroupName})", id, updated.Name);
        return Results.Ok(updated);
    }

    internal static async Task<IResult> HandleDeleteAsync(
        string id, string? moveTo, IProjectGroupStore groups, IProjectStore projects)
    {
        var group = await groups.GetByIdAsync(id);
        if (group is null)
            return Results.NotFound(ProjectRouter.Error($"Group '{id}' not found."));

        var children = (await groups.GetAllAsync()).Where(g => g.ParentId == id).ToList();
        if (children.Count > 0)
            return Results.Conflict(ProjectRouter.Error(
                $"'{group.Name}' contains {children.Count} other group(s). Move or delete them first.", "groups"));

        var held = (await projects.GetAllAsync()).Where(p => p.GroupId == id).ToList();
        var destination = moveTo?.Trim();

        if (held.Count > 0 && string.IsNullOrEmpty(destination))
            return Results.Conflict(ProjectRouter.Error(
                $"'{group.Name}' holds {held.Count} project(s). Say where they should go.", "moveTo"));

        if (!string.IsNullOrEmpty(destination))
        {
            var target = destination.Equals(Ungroup, StringComparison.OrdinalIgnoreCase) ? null : destination;
            if (target is not null && await groups.GetByIdAsync(target) is null)
                return Results.BadRequest(ProjectRouter.Error("That group no longer exists.", "moveTo"));

            foreach (var project in held)
                await projects.SaveAsync(project with { GroupId = target, ModifiedAt = DateTime.UtcNow });
        }

        await groups.DeleteAsync(id);
        Log.Information("Project group deleted: {GroupId} ({GroupName}); {Count} project(s) moved", id, group.Name, held.Count);
        return Results.NoContent();
    }

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static async Task<List<object>> ValidateAsync(GroupInput input, IProjectGroupStore store, string? selfId)
    {
        var errors = new List<object>();
        void Err(string field, string message) => errors.Add(ProjectRouter.Error(message, field));

        var name = (input.Name ?? string.Empty).Trim();
        if (name.Length == 0) Err("name", "Give this group a name.");
        else if (name.Length > 80) Err("name", "Use 80 characters or fewer.");

        var parentId = Clean(input.ParentId);
        if (parentId is not null)
        {
            if (selfId is not null && parentId == selfId)
                Err("parentId", "A group cannot sit inside itself.");
            else
            {
                var parent = await store.GetByIdAsync(parentId);
                if (parent is null) Err("parentId", "That group no longer exists.");
                else if (parent.ParentId is not null) Err("parentId", "Groups can only sit one level deep.");
            }
        }

        if (name.Length > 0)
        {
            var duplicate = await store.GetByNameAsync(parentId, name);
            if (duplicate is not null && duplicate.Id != selfId)
                Err("name", "A group with that name already exists here.");
        }

        return errors;
    }
}
