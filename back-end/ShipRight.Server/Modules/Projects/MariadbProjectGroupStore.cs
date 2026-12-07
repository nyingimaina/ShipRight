using System.Text.Json;
using Dapper.Contrib.Extensions;
using Jattac.Libraries.QBuilder;
using Rocket.Libraries.DatabaseIntegrator;
using ShipRight.Database;
using ShipRight.Shared.Tenancy;

namespace ShipRight.Modules.Projects;

/// <summary>
/// Cloud store for project groups, limited to the signed-in person's company: the company filter is part of every
/// query, like the rest of the company-scoped stores (R4).
/// </summary>
public class CompanyScopedProjectGroupStore(IDatabaseHelper<Guid> db, CompanyScope scope) : IProjectGroupStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public int Count => scope.IsScoped ? GetAllAsync().GetAwaiter().GetResult().Count : 0;

    public Task<List<ProjectGroup>> GetAllAsync() =>
        QueryAsync(qb => qb.UseTableBoundFilter<Record>().WhereEqualTo(r => r.Deleted, 0));

    public async Task<ProjectGroup?> GetByIdAsync(string id) =>
        Guid.TryParse(id, out var guid)
            ? (await QueryAsync(qb => qb.UseTableBoundFilter<Record>().WhereEqualTo(r => r.Id, guid))).FirstOrDefault()
            : null;

    public async Task<ProjectGroup?> GetByNameAsync(string? parentId, string name)
    {
        var parent = string.IsNullOrWhiteSpace(parentId) ? null : parentId.Trim();
        var all = await GetAllAsync();
        return all.FirstOrDefault(g => g.ParentId == parent && string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    public async Task SaveAsync(ProjectGroup group)
    {
        var id = Guid.Parse(group.Id);
        var parent = Guid.TryParse(group.ParentId, out var parentId) ? parentId : (Guid?)null;

        if (await GetByIdAsync(group.Id) is not null)
        {
            using var qb = AppQBuilderExtensions.NewQBuilder();
            var update = qb.UseTableBoundUpdate<Record>()
                .Set(r => r.Data, JsonSerializer.Serialize(group, JsonOpts))
                .Set(r => r.Name, group.Name)
                .Set(r => r.ParentId, parent)
                .Set(r => r.Modified, DateTime.UtcNow)
                .WhereEqualTo(r => r.Id, id);
            if (scope.Filter() is { } companyId) update = update.WhereEqualTo(r => r.CompanyId, companyId);
            var built = update.BuildWithParameters();
            await db.ExecuteAsync(built.ParameterizedSql, built.Parameters);
            return;
        }

        using var insert = AppQBuilderExtensions.NewQBuilder();
        var insertBuilt = insert
            .UseTableBoundInsert<Record>()
            .FromObject(new Record
            {
                Id = id,
                CompanyId = await scope.InsertCompanyAsync(),
                ParentId = parent,
                Name = group.Name,
                Data = JsonSerializer.Serialize(group, JsonOpts),
                Created = DateTime.UtcNow,
                Modified = DateTime.UtcNow,
            })
            .BuildWithParameters();
        await db.ExecuteAsync(insertBuilt.ParameterizedSql, insertBuilt.Parameters);
    }

    public async Task DeleteAsync(string id)
    {
        if (!Guid.TryParse(id, out var guid)) return;
        using var qb = AppQBuilderExtensions.NewQBuilder();
        var update = qb.UseTableBoundUpdate<Record>().Set(r => r.Deleted, true).WhereEqualTo(r => r.Id, guid);
        if (scope.Filter() is { } companyId) update = update.WhereEqualTo(r => r.CompanyId, companyId);
        var built = update.BuildWithParameters();
        await db.ExecuteAsync(built.ParameterizedSql, built.Parameters);
    }

    private async Task<List<ProjectGroup>> QueryAsync(Action<QBuilder> filter)
    {
        using var qb = AppQBuilderExtensions.NewQBuilder();
        qb.UseSelector().Select<Record>("*");
        filter(qb);
        if (scope.Filter() is { } companyId)
            qb.UseTableBoundFilter<Record>().WhereEqualTo(r => r.CompanyId, companyId);
        var built = qb.BuildWithParameters();
        return (await db.GetManyAsync<Record>(built.ParameterizedSql, built.Parameters)).Select(Deserialize).ToList();
    }

    private static ProjectGroup Deserialize(Record record) =>
        JsonSerializer.Deserialize<ProjectGroup>(record.Data, JsonOpts) is { } group
            ? group with { Id = record.Id.ToString(), ParentId = record.ParentId?.ToString(), Name = record.Name }
            : throw new InvalidOperationException($"Failed to deserialize project group {record.Id}");

    [Table("ProjectGroup")]
    private class Record
    {
        [ExplicitKey]
        public Guid Id { get; set; }
        public Guid CompanyId { get; set; }
        public Guid? ParentId { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Data { get; set; } = string.Empty;
        public DateTime Created { get; set; }
        public DateTime Modified { get; set; }
        public bool Deleted { get; set; }
    }
}
