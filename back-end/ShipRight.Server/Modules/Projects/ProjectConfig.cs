using ShipRight.Modules.Platform;

namespace ShipRight.Modules.Projects;

public record DetectRequest(string RootPath);

public enum DbProviderType { MariaDb, SqlServer }

public record DatabaseConfig
{
    public DbProviderType Provider    { get; init; } = DbProviderType.MariaDb;
    public string ContainerName       { get; init; } = string.Empty;
    public string DatabaseName        { get; init; } = string.Empty;
    public string RootUser            { get; init; } = "root";
    public int    BackupRetainCount   { get; init; } = 10;
    /// <summary>Delete backups older than this many days even when the count is not reached. 0 = no age cap.</summary>
    public int    BackupRetainDays    { get; init; } = 0;
    /// <summary>zstd level for stored backups: 0 stores raw, 1–19 compress. Default 12.</summary>
    public int    BackupCompressionLevel { get; init; } = 12;
    /// <summary>Encrypt backups at rest with the server-managed backup key.</summary>
    public bool   BackupEncrypt       { get; init; } = true;
    /// <summary>
    /// Optional explicit password. When set, overrides the container's env-var
    /// (MYSQL_ROOT_PASSWORD / SA_PASSWORD). Stored encrypted at rest.
    /// </summary>
    public string RootPassword        { get; init; } = string.Empty;
}

public record ServiceConfig
{
    public string Name { get; init; } = string.Empty;
    public string VersionFilePath { get; init; } = string.Empty;
    public string BuildContextPath { get; init; } = string.Empty;
    public string DockerImageName { get; init; } = string.Empty;
    /// <summary>
    /// Docker registry host (e.g. "ghcr.io", "myregistry.azurecr.io").
    /// When empty, the registry is inferred from DockerImageName. When the
    /// image name has no explicit registry (e.g. "nyingi/app"), docker.io is used.
    /// </summary>
    public string DockerRegistry { get; init; } = string.Empty;
    /// <summary>
    /// The service key in docker-compose.yml (e.g. "api", "web").
    /// When set on all built services, deploy uses targeted --no-deps restart
    /// instead of bringing the whole stack down and up.
    /// </summary>
    public string ComposeServiceName { get; init; } = string.Empty;
    /// <summary>Port the container listens on; used only when ShipRight writes the docker-compose.yml itself.</summary>
    public int? ContainerPort { get; init; }
    /// <summary>
    /// Pre-configured Docker registry username. When set alongside DockerPassword,
    /// the build pipeline uses these credentials directly instead of prompting.
    /// </summary>
    public string DockerUsername { get; init; } = string.Empty;
    /// <summary>
    /// Pre-configured Docker registry password/token. Stored in projects.json
    /// alongside other config. Leave empty to enter credentials at build time.
    /// </summary>
    public string DockerPassword { get; init; } = string.Empty;
    /// <summary>
    /// When set, Docker credentials are resolved from the referenced
    /// DockerRegistryResource at build time instead of using inline values.
    /// </summary>
    public Guid? DockerRegistryResourceId { get; init; }
    /// <summary>
    /// How many image tags to keep in the registry for this service (newest N),
    /// e.g. 5 keeps the newest 5 tags and prunes the 6th on the next push.
    /// 0 = keep all tags. Only applies to Amazon ECR repositories; other
    /// registries are skipped. When null, defaults to 5.
    /// </summary>
    public int? ImageRetentionCount { get; init; }
    /// <summary>
    /// How many recent built image tags to keep on this build machine (newest N
    /// by build history). 0 = remove every unused image for this service.
    /// When null, defaults to 2.
    /// </summary>
    public int? LocalImageKeepCount { get; init; }
    /// <summary>True = never delete this service's images from the build machine, whatever the keep count says.</summary>
    public bool? SkipLocalCleanup { get; init; }
    /// <summary>
    /// Which Dockerfile builds this service: a path relative to the build context, or absolute. Empty = the file named
    /// Dockerfile in the context, as it has always been.
    /// </summary>
    public string? DockerfilePath { get; init; }
    /// <summary>Which stage of a multi-stage Dockerfile to build (docker build --target). Empty = the last stage.</summary>
    public string? BuildTarget { get; init; }
    /// <summary>Build arguments (docker build --build-arg NAME=value). Empty = none.</summary>
    public Dictionary<string, string>? BuildArgs { get; init; }
}

public record GitConfig
{
    public string RepoPath { get; init; } = string.Empty;
    public string DeployBranch { get; init; } = "master";
    /// <summary>
    /// Optional extra arguments to append to every git push command for this repo,
    /// e.g. "--no-verify" to bypass pre-push hooks. Supports quoted values.
    /// </summary>
    public string PushArgs { get; init; } = string.Empty;
    /// <summary>
    /// When set, references a CredentialResource whose value (e.g. a PAT) is
    /// injected via GIT_ASKPASS before every git push for this repo.
    /// </summary>
    public Guid? CredentialResourceId { get; init; }
}

public record WslConfig
{
    public string WorkingDir { get; init; } = string.Empty;
    /// <summary>
    /// The compose repo's OWN clone URL, captured from its `origin` remote whenever the
    /// repo is seen healthy, and editable from the project detail screen. This must not be
    /// derived from GitRepos[0] — that is the app source repo, a different repository.
    /// </summary>
    public string ComposeRepoUrl { get; init; } = string.Empty;
}

/// <summary>
/// GitScript  — ShipRight syncs docker-compose.yml via git; server runs git pull + your script.
/// GitCompose — ShipRight syncs docker-compose.yml via git; server runs git pull + docker compose up.
/// EnvCompose — ShipRight injects image tags as env vars at deploy time; no compose-repo git round-trip.
/// </summary>
public enum DeployMode { GitScript, GitCompose, EnvCompose }

public record ServerConfig
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Host { get; init; } = string.Empty;
    public string Username { get; init; } = string.Empty;
    public string SshKeyPath { get; init; } = string.Empty;
    /// <summary>A domain this server can give apps a name under, for example apps.example.com. Empty means ask per app.</summary>
    public string BaseDomain { get; init; } = string.Empty;
    /// <summary>Optional tailnet connection. Empty means the normal direct network path.</summary>
    public string TailnetId { get; init; } = string.Empty;
    public string RemoteWorkingDir { get; init; } = string.Empty;
    public string RebuildScript { get; init; } = "rebuild.sh";
    public DeployMode DeployMode { get; init; } = DeployMode.GitScript;
    /// When true, SshKeyPath points to a key generated and managed by ShipRight (via Managed SSH Key).
    public bool ManagedSshKey { get; init; } = false;
    /// <summary>
    /// When true the managed key has been authorized on this server once, so ShipRight connects without
    /// being prompted again (R1/R2). Regenerating the managed key resets this to false.
    /// </summary>
    public bool ManagedSshKeyAuthorized { get; init; } = false;
    /// <summary>
    /// When set, the rebuild script content is resolved from the referenced
    /// ScriptResource at deploy time instead of using inline RebuildScript.
    /// </summary>
    public Guid? RebuildScriptResourceId { get; init; }
    /// <summary>
    /// When set, the build pipeline is driven by the referenced PipelineResource.
    /// Pipeline steps define script injection points, build, push, and deploy order.
    /// Takes precedence over RebuildScriptResourceId when both are set.
    /// </summary>
    public Guid? PipelineResourceId { get; init; }

    // ── Remote bootstrap / deploy (EC2) ──────────────────────────────────────
    /// <summary>Git URL of the compose repo to clone into RemoteWorkingDir.</summary>
    public string ComposeRepoUrl { get; init; } = string.Empty;
    /// <summary>AWS region used for `aws ecr get-login-password` on the server (instance role).</summary>
    public string EcrRegion { get; init; } = string.Empty;
    /// <summary>ECR registry host, e.g. 123456789012.dkr.ecr.us-east-2.amazonaws.com. Blank skips ECR login.</summary>
    public string EcrRegistry { get; init; } = string.Empty;
    /// <summary>Full contents of the .env file written to RemoteWorkingDir. Blank leaves any existing file alone.</summary>
    public string EnvFile { get; init; } = string.Empty;
    /// <summary>URL probed (from the server itself) after deploy. Blank uses http://localhost:5200/api/health.</summary>
    public string HealthCheckUrl { get; init; } = string.Empty;
    /// <summary>When true the post-deploy health check is skipped. Default false so existing servers keep checking.</summary>
    public bool SkipHealthCheck { get; init; } = false;
}

/// <summary>
/// Pipeline — full guided setup (server + git info always expected).
/// Freeform — the user picks only the components they need (Docker, Git, Deploy, Database);
/// server/git info is only required when the corresponding component is selected.
/// </summary>
/// <summary>
/// How a project is published. A generated HTTPS site points the server's shared Caddy at a loopback port that the
/// deploy publishes, so the app itself does not need a proxy in its compose file.
/// </summary>
public record ProjectNetworking
{
    public bool Enabled { get; init; }
    public string Hostname { get; init; } = string.Empty;
    /// <summary>The compose service the proxy forwards to.</summary>
    public string Service { get; init; } = string.Empty;
    /// <summary>The port the app listens on inside its container.</summary>
    public int Port { get; init; }
    /// <summary>The port published on 127.0.0.1 for the proxy; chosen by ShipRight when the project is written.</summary>
    public int HostPort { get; init; }
}

public enum ProjectType { Pipeline, Freeform }

/// <summary>
/// Which components a Freeform project opts into. Only these determine what
/// configuration is required at validation time.
/// </summary>
public record FreeformFeatures
{
    public bool Docker   { get; init; }
    public bool Git      { get; init; }
    public bool Deploy   { get; init; }
    public bool Database { get; init; }
}

/// <summary>
/// Where a build's source code comes from. InPlace builds straight from the project folder on disk
/// (how ShipRight has always worked). CleanSnapshot builds a throwaway Linux-side checkout of the exact
/// committed version, so uncommitted files can never end up in an image.
/// </summary>
public enum BuildSource { InPlace, CleanSnapshot }

public record ProjectConfig
{
    /// <summary>
    /// Null means "never chosen" and behaves as InPlace. Kept nullable so a client that does not know
    /// about this setting (it simply omits it) can be told apart from one that chose InPlace on purpose.
    /// </summary>
    public BuildSource? BuildSource { get; init; }
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public int Version { get; init; } = 2;
    public string ServerId { get; init; } = string.Empty;
    /// <summary>The group this project is listed in. Null means ungrouped; "not sent" is kept by the store.</summary>
    public string? GroupId { get; init; }
    public ProjectType Type { get; init; } = ProjectType.Pipeline;
    /// <summary>
    /// Where the files come from. Null keeps the legacy fields (GitRepos / Wsl) authoritative, so an existing project
    /// behaves exactly as before.
    /// </summary>
    public ProjectSource? Source { get; init; }
    public FreeformFeatures Features { get; init; } = new();
    public List<ServiceConfig> Services { get; init; } = new();
    public List<GitConfig> GitRepos { get; init; } = new();
    public WslConfig Wsl { get; init; } = new();
    public ServerConfig Server { get; init; } = new();
    /// <summary>How the app is reached from the internet. Null means "not sent": the stored value is kept.</summary>
    public ProjectNetworking? Networking { get; init; }
    public DatabaseConfig? Database { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime ModifiedAt { get; set; }
    /// IANA timezone captured from the browser used to configure this project; the app default when none was captured.
    public string TimeZone { get; init; } = Shared.Time.AppTimeZone.DefaultId;
    /// Remote branch to watch for SHA changes. Null means watching is disabled for this project.
    public string? WatchBranch { get; init; }
    /// How often (in seconds) to poll the remote. Defaults to 5 minutes.
    public int WatchPollSeconds { get; init; } = 300;
    /// Which pipeline steps to run when a SHA change is detected: "Build", "BuildAndPush", or "BuildPushAndDeploy".
    public string WatchSteps { get; init; } = "Build";
    /// <summary>
    /// Maximum time in seconds to wait for a git push to complete. Defaults to 300 (5 minutes).
    /// Set to 0 for no timeout.
    /// </summary>
    public int GitPushTimeoutSeconds { get; init; } = 300;
    /// <summary>
    /// BuildKit cache budget in GB to retain when pruning the local docker cache
    /// (docker builder prune --keep-storage). 0 = never prune the build cache.
    /// </summary>
    public int LocalCachePruneKeepGb { get; init; } = 5;
}
