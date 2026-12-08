using System.Text.RegularExpressions;

namespace ShipRight.Modules.Git;

/// <summary>A kind the person may choose for a database signal, with the image the generated block would use.</summary>
public sealed record SupportCandidate(string Kind, string Image);

/// <summary>
/// A service the repository's manifests show the app probably needs beside it. When the evidence allows more than one
/// product (MySQL and MariaDB are interchangeable; a bare connection string often names none), <see cref="Candidates"/>
/// lists the choices and <see cref="Kind"/> is the best guess, empty when there is none.
/// </summary>
public sealed record DetectedSupport(
    string Kind,
    string Service,
    string Image,
    string Evidence,
    IReadOnlyList<SupportCandidate>? Candidates = null);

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
        @"(MSSQL_|SQLSERVER_|Microsoft\.Data\.SqlClient|System\.Data\.SqlClient|mssql|sqlserver|Initial Catalog\s*=|Integrated Security\s*=|Trusted_Connection\s*=|TrustServerCertificate\s*=|MultipleActiveResultSets\s*=)",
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

    /// <summary>A key/value connection string: Server=…, Data Source=… or Host=… up to the line or quote.</summary>
    private static readonly Regex ConnectionString = new(
        @"\b(?:Server|Data Source|Host|Address|Addr)\s*=\s*[^;""\r\n]+(?:;[^;""\r\n]*)*",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Matches the parts of a connection string that hold a secret, so evidence never carries one.</summary>
    private static readonly Regex SecretSegment = new(
        @"(?<key>\b(?:password|pwd|pass|secret|token|api[_-]?key|access[_-]?key)\b\s*=\s*)(?<value>[^;""\r\n]*)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Matches the password inside a URI such as postgres://user:secret@host/db.</summary>
    private static readonly Regex UriSecret = new(
        @"(?<scheme>[a-z][a-z0-9+.-]*://)(?<user>[^/\s:@]+):[^/\s@]+@",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private const string MySqlImage = "mysql:8";
    private const string MariaDbImage = "mariadb:11";
    private const string SqlServerImage = "mcr.microsoft.com/mssql/server:2022-latest";
    private const string PostgresImage = "postgres:16-alpine";

    private static readonly Signal[] Signals =
    [
        new("postgres", "db", PostgresImage, Postgres),
        new("mysql", "mysql", MySqlImage, MySql),
        new("mssql", "sqlserver", SqlServerImage, SqlServer),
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
                    $"{Path.GetFileName(path)} mentions '{Redact(match.Value.Trim())}'.", CandidatesFor(signal.Kind)));
                break;
            }
        }

        // A manifest can name no database product at all. The connection string is then the only evidence, and a bare
        // "Server=…;Database=…" fits several products, so it is reported with choices rather than guessed.
        if (!found.Any(item => item.Kind is "postgres" or "mysql" or "mssql"))
            found.AddRange(FromConnectionStrings(files));
        return found;
    }

    private static IEnumerable<DetectedSupport> FromConnectionStrings(IReadOnlyDictionary<string, string> files)
    {
        foreach (var (path, text) in files)
        {
            if (!LooksLikeManifest(path)) continue;
            foreach (Match match in ConnectionString.Matches(text ?? string.Empty))
            {
                var (kind, choices) = Classify(match.Value);
                if (choices.Length == 0) continue;
                var name = Path.GetFileName(path);
                var redacted = Redact(match.Value);
                var evidence = kind.Length > 0
                    ? $"{name} has a {Label(kind)} connection string: '{redacted}'."
                    : $"{name} has a connection string that could be {JoinLabels(choices)}. Pick the one your app uses: '{redacted}'.";
                yield return new DetectedSupport(kind, "db", kind.Length > 0 ? choices[0].Image : string.Empty, evidence,
                    kind is "mssql" or "postgres" ? null : choices);
                yield break;
            }
        }
    }

    /// <summary>
    /// Reads the product a connection string fits. Only the keys one product uses and the others do not are trusted;
    /// anything else (a bare Server and Database) stays open so the person can pick.
    /// </summary>
    private static (string Kind, SupportCandidate[] Choices) Classify(string value)
    {
        var text = value.ToLowerInvariant();

        if (Has(text, "initial catalog=") || Has(text, "integrated security=") || Has(text, "trusted_connection=")
            || Has(text, "trustservercertificate=") || Has(text, "multipleactiveresultsets="))
            return ("mssql", [new("mssql", SqlServerImage)]);

        if (Has(text, "port=3306") || Has(text, "uid=") || Has(text, "pwd=")
            || Has(text, "sslmode=") && (Has(text, "server=") || Has(text, "data source=")))
            return ("mysql", [new("mysql", MySqlImage), new("mariadb", MariaDbImage)]);

        if (Has(text, "host=") || Has(text, "username=") || Has(text, "port=5432") || Has(text, "search path="))
            return ("postgres", [new("postgres", PostgresImage)]);

        if (Has(text, "database=") && (Has(text, "server=") || Has(text, "data source=")))
            return ("", [
                new("mssql", SqlServerImage), new("mysql", MySqlImage),
                new("mariadb", MariaDbImage), new("postgres", PostgresImage),
            ]);

        return ("", []);
    }

    private static bool Has(string text, string term) => text.Contains(term, StringComparison.Ordinal);

    private static string Redact(string value) =>
        SecretSegment.Replace(UriSecret.Replace(value, "${scheme}${user}:***@"), "${key}***");

    private static string Label(string kind) => kind switch
    {
        "postgres" => "PostgreSQL",
        "mysql" => "MySQL",
        "mariadb" => "MariaDB",
        "mssql" => "SQL Server",
        _ => kind,
    };

    private static string JoinLabels(SupportCandidate[] choices)
    {
        var labels = choices.Select(choice => Label(choice.Kind)).ToList();
        return labels.Count <= 1
            ? string.Join(string.Empty, labels)
            : string.Join(", ", labels.Take(labels.Count - 1)) + " or " + labels[^1];
    }

    private static IReadOnlyList<SupportCandidate>? CandidatesFor(string kind) =>
        kind == "mysql" ? [new("mysql", MySqlImage), new("mariadb", MariaDbImage)] : null;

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
