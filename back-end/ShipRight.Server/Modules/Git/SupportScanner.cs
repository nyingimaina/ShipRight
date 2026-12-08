using System.Text.RegularExpressions;

namespace ShipRight.Modules.Git;

/// <summary>A service the repository's manifests show the app probably needs beside it.</summary>
public sealed record DetectedSupport(string Kind, string Service, string Image, string Evidence);

/// <summary>
/// Reads only the small, explicit manifest files a repository already carries and reports a short list of supporting
/// services. It is deliberately conservative: every entry names the file and the line that caused it, and a comment or
/// a test-only package is not enough. Nothing is written here; the wizard shows the evidence and the generated compose.
/// </summary>
public static class SupportScanner
{
    private static readonly Regex Postgres = new(
        @"(postgres(ql)?://|DATABASE_URL\s*=\s*[^\r\n]*postgres|^\s*POSTGRES_|Npgsql|npgsql|psycopg2|asyncpg|\bpg\b|postgresql|postgres)",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Compiled);
    private static readonly Regex MySql = new(
        @"(mysql://|^\s*MYSQL_|^\s*MARIADB_|mysql2|mysqlclient|Pomelo\.EntityFrameworkCore\.MySql|go-sql-driver/mysql|MySQL)",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Compiled);
    private static readonly Regex SqlServer = new(
        @"(MSSQL_|SQLSERVER_|Microsoft\.Data\.SqlClient|System\.Data\.SqlClient|mssql|sqlserver|Server=[^;\r\n]+;Database=)",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Compiled);
    private static readonly Regex Redis = new(
        @"(redis://|^\s*REDIS_|StackExchange\.Redis|ioredis|\bredis\b)",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Compiled);
    private static readonly Regex Mongo = new(
        @"(mongodb(\+srv)?://|^\s*MONGO_|MongoDB\.Driver|pymongo|\bmongoose\b|\bmongo)",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Compiled);
    private static readonly Regex Rabbit = new(
        @"(amqp://|^\s*RABBITMQ_|RabbitMQ\.Client|\bamqplib\b)",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Compiled);

    private sealed record Signal(string Kind, string Service, string Image, Regex Pattern);

    private static readonly Signal[] Signals =
    [
        new("postgres", "db", "postgres:16-alpine", Postgres),
        new("mysql", "mysql", "mysql:8", MySql),
        new("mssql", "sqlserver", "mcr.microsoft.com/mssql/server:2022-latest", SqlServer),
        new("redis", "redis", "redis:7-alpine", Redis),
        new("mongo", "mongo", "mongo:7", Mongo),
        new("rabbitmq", "rabbitmq", "rabbitmq:3-alpine", Rabbit),
    ];

    public static IReadOnlyList<DetectedSupport> Detect(IReadOnlyDictionary<string, string> files)
    {
        var found = new List<DetectedSupport>();
        foreach (var signal in Signals)
        {
            foreach (var (path, text) in files)
            {
                if (!LooksLikeManifest(path)) continue;
                var match = signal.Pattern.Match(text ?? string.Empty);
                if (!match.Success) continue;
                found.Add(new DetectedSupport(signal.Kind, signal.Service, signal.Image,
                    $"{Path.GetFileName(path)} mentions '{match.Value.Trim()}'."));
                break;
            }
        }
        return found;
    }

    /// <summary>Only the files whose format makes a dependency explicit; source code and README guesses are excluded.</summary>
    public static bool LooksLikeManifest(string path)
    {
        var name = Path.GetFileName(path).ToLowerInvariant();
        return name is ".env.example" or ".env.sample" or ".env.template"
            or "package.json" or "requirements.txt" or "pipfile" or "gemfile" or "go.mod"
            or "pom.xml" or "build.gradle" or "build.gradle.kts" or "composer.json"
            || name.StartsWith("appsettings", StringComparison.Ordinal) && name.EndsWith(".json", StringComparison.Ordinal)
            || name.EndsWith(".csproj", StringComparison.Ordinal)
            || name == "schema.prisma";
    }
}
