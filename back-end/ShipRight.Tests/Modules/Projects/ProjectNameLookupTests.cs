using System.Collections.Immutable;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rocket.Libraries.DatabaseIntegrator;
using ShipRight.Modules.Projects;
using ShipRight.Shared.Tenancy;

namespace ShipRight.Tests.Modules.Projects;

/// <summary>
/// A soft-deleted project is invisible everywhere else, so it must not reserve its name either. Both lookups are
/// checked through the SQL they build: a deleted row in any company used to block a rename and forced the importer
/// to rename a project to "(imported)".
/// </summary>
[TestClass]
public class ProjectNameLookupTests
{
    private sealed class CapturingDb : IDatabaseHelper<Guid>
    {
        public string Sql { get; private set; } = string.Empty;
        public Dictionary<string, object> Parameters { get; private set; } = new();

        public Task<ImmutableList<TModel>> GetManyAsync<TModel>(string query, Dictionary<string, object> parameters = null)
        {
            Sql = query;
            Parameters = parameters ?? new();
            return Task.FromResult(ImmutableList<TModel>.Empty);
        }

        public Task<int> ExecuteAsync(string sql, object param = null) => Task.FromResult(1);
        public Task<T> ExecuteScalarAsync<T>(string sql, object param = null) => Task.FromResult(default(T))!;
        public Task<TModel> GetSingleAsync<TModel>(string query, Dictionary<string, object> parameters = null)
            where TModel : ModelBase<Guid> => Task.FromResult<TModel>(null)!;
        public Task SaveAsync<TModel>(TModel model, bool isUpdate) where TModel : ModelBase<Guid> => Task.CompletedTask;
        public void BeginTransaction() { }
        public void CommitTransaction() { }
        public void RollBackTransaction() { }
        public void Dispose() { }
    }

    [TestMethod]
    public async Task NameLookup_IgnoresDeletedProjects()
    {
        var db = new CapturingDb();

        await new MariaDbProjectStore(db).GetByNameAsync("Milele Forever");

        StringAssert.Contains(db.Sql, "Deleted", "a deleted project must not reserve its name");
    }

    [TestMethod]
    public async Task CompanyScopedNameLookup_IgnoresDeletedProjectsAndKeepsTheCompanyFilter()
    {
        var db = new CapturingDb();
        var company = Guid.NewGuid();
        CompanyContext.Set(company);
        try
        {
            var store = new CompanyScopedProjectStore(db, new CompanyScope(new CompanyContext(), db));
            await store.GetByNameAsync("Milele Forever");
        }
        finally
        {
            CompanyContext.Set(null);
        }

        StringAssert.Contains(db.Sql, "Deleted", "a deleted project must not reserve its name");
        StringAssert.Contains(db.Sql, "CompanyId", "a name is only taken inside the owning company");
    }
}
