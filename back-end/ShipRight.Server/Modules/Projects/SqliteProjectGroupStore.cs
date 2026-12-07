using Microsoft.Data.Sqlite;
using Newtonsoft.Json;
using Serilog;
using ShipRight.Shared.Store;

namespace ShipRight.Modules.Projects;

/// <summary>Desktop store for project groups: one SQLite file, cached in memory like the server store.</summary>
public class SqliteProjectGroupStore : IProjectGroupStore
{
    private readonly string _dbPath;
    private List<ProjectGroup> _cache = [];
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public SqliteProjectGroupStore() : this(DataDirectory.Resolve()) { }

    internal SqliteProjectGroupStore(string dataDir)
    {
        _dbPath = Path.Combine(dataDir, "project-groups.db");
        EnsureSchema();
        LoadCache();
    }

    public int Count => _cache.Count;

    public Task<List<ProjectGroup>> GetAllAsync() => Task.FromResult(_cache.ToList());

    public Task<ProjectGroup?> GetByIdAsync(string id) =>
        Task.FromResult(_cache.FirstOrDefault(g => g.Id == id));

    public Task<ProjectGroup?> GetByNameAsync(string? parentId, string name) =>
        Task.FromResult(_cache.FirstOrDefault(g =>
            string.Equals(g.ParentId, string.IsNullOrWhiteSpace(parentId) ? null : parentId, StringComparison.Ordinal)
            && string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase)));

    public async Task SaveAsync(ProjectGroup group)
    {
        await _writeLock.WaitAsync();
        try
        {
            var index = _cache.FindIndex(g => g.Id == group.Id);
            if (index >= 0) _cache[index] = group;
            else _cache.Add(group);

            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO project_groups (id, parent_id, name, data)
                VALUES ($id, $parent, $name, $data)
                ON CONFLICT(id) DO UPDATE SET parent_id = $parent, name = $name, data = $data
                """;
            command.Parameters.AddWithValue("$id", group.Id);
            command.Parameters.AddWithValue("$parent", (object?)group.ParentId ?? DBNull.Value);
            command.Parameters.AddWithValue("$name", group.Name);
            command.Parameters.AddWithValue("$data", JsonConvert.SerializeObject(group));
            await command.ExecuteNonQueryAsync();
        }
        finally { _writeLock.Release(); }
    }

    public async Task DeleteAsync(string id)
    {
        await _writeLock.WaitAsync();
        try
        {
            _cache.RemoveAll(g => g.Id == id);
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM project_groups WHERE id = $id";
            command.Parameters.AddWithValue("$id", id);
            await command.ExecuteNonQueryAsync();
        }
        finally { _writeLock.Release(); }
    }

    private void EnsureSchema()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS project_groups (
                id        TEXT NOT NULL PRIMARY KEY,
                parent_id TEXT NULL,
                name      TEXT NOT NULL,
                data      TEXT NOT NULL
            )
            """;
        command.ExecuteNonQuery();
    }

    private void LoadCache()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT data FROM project_groups ORDER BY name COLLATE NOCASE";
        using var reader = command.ExecuteReader();
        var groups = new List<ProjectGroup>();
        while (reader.Read())
        {
            var group = JsonConvert.DeserializeObject<ProjectGroup>(reader.GetString(0));
            if (group is not null) groups.Add(group);
        }

        _cache = groups;
        Log.Information("Loaded {Count} project groups from {Path}", _cache.Count, _dbPath);
    }

    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection($"Data Source={_dbPath}");
        connection.Open();
        return connection;
    }
}
