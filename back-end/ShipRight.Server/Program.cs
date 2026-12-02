using System.Diagnostics;
using System.Reflection;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Dapper.Contrib.Extensions;
using Jattac.Libs.Tempo;
using Jattac.Libs.Tempo.Scheduling;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Logging;
using Rocket.Libraries.DatabaseIntegrator;
using Serilog;
using Serilog.Formatting.Json;
using ShipRight.Database;
using ShipRight.Database.Models;
using ShipRight.Modules.Auth.Services;
using ShipRight.Modules.Ai;
using ShipRight.Modules.BootstrapDeployment;
using ShipRight.Modules.Builds;
using ShipRight.Modules.Git;
using ShipRight.Modules.Notifications;
using ShipRight.Modules.Platform;
using ShipRight.Shared;
using ShipRight.Modules.ComposeRepo;
using ShipRight.Modules.Database;
using ShipRight.Modules.Database.Providers;
using ShipRight.Modules.Filesystem;
using ShipRight.Modules.Identity;
using ShipRight.Modules.BuildRecipes;
using ShipRight.Modules.ConnectionTest;
using ShipRight.Modules.DockerAdoption;
using ShipRight.Modules.JitDeploy;
using ShipRight.Modules.Projects;
using ShipRight.Modules.RepoMaintenance;
using ShipRight.Modules.RemoteHost;
using ShipRight.Modules.Resources;
using ShipRight.Modules.Resources.Models;
using ShipRight.Modules.Resources.Stores;
using ShipRight.Modules.Scheduler;
using ShipRight.Modules.ServerNetwork;
using ShipRight.Modules.Setup;
using ShipRight.Modules.Tailscale;
using ShipRight.Modules.WatchBranch;
using ShipRight.Modules.Services;
using ShipRight.Modules.Servers;
using ShipRight.Modules.Transfer;
using ShipRight.Modules.Ssh;
using ShipRight.Modules.System;
using ShipRight.Modules.System.DockerCleanup;
using ShipRight.Modules.System.SystemCheck;
using ShipRight.Modules.System.WslDisk;
using ShipRight.Shared.CommandExecution;
using ShipRight.Shared.Events;
using ShipRight.Shared.ProcessRunner;
using ShipRight.Shared.SshRunner;
using ShipRight.Shared.Store;
using ShipRight.Shared.Tenancy;
using ShipRight.Server;
using ShipRight.RuntimeConfig;

var profile = AppProfile.Resolve(
    args,
    Environment.GetEnvironmentVariable("SHIPRIGHT_PROFILE"),
    Environment.GetEnvironmentVariable("SHIPRIGHT_PORT"),
    Environment.GetEnvironmentVariable("SHIPRIGHT_DATA_DIR"),
    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

var dataDir = DataDirectory.Resolve(profile);
var cloudMode = args.Contains("--cloud") || string.Equals(
    Environment.GetEnvironmentVariable("SHIPRIGHT__MODE"), "cloud", StringComparison.OrdinalIgnoreCase);

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Warning)
    .MinimumLevel.Override("Microsoft.Hosting.Lifetime", Serilog.Events.LogEventLevel.Information)
    .MinimumLevel.Override("System", Serilog.Events.LogEventLevel.Warning)
    .Enrich.FromLogContext()
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}")
    .WriteTo.File(
        new JsonFormatter(),
        Path.Combine(dataDir, "logs", "shipright-.log"),
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: ShipRight.Shared.LogRetention.Days)
    .CreateLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);

    // Kestrel's 30 MB default is smaller than the files ShipRight legitimately handles: project bundles (50 MB) and
    // server-file uploads (200 MB). Routes that accept backups raise this further per request (see BackupToolRouter).
    builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 256L * 1024 * 1024);

    if (cloudMode)
    {
        builder.WebHost.UseUrls($"http://0.0.0.0:{profile.Port}");
        Log.Information("Starting in CLOUD mode on port {Port}", profile.Port);
    }
    else
    {
        builder.WebHost.UseUrls($"http://127.0.0.1:{profile.Port}");
        Log.Information("Starting in DESKTOP mode on port {Port}", profile.Port);
    }

    builder.Host.UseSerilog();

    builder.Services.ConfigureHttpJsonOptions(o =>
        o.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));

    var allowedOrigins = cloudMode
        ? CloudConfiguration.ResolveAllowedOrigins(
            builder.Configuration,
            Environment.GetEnvironmentVariable("SHIPRIGHT__CORS_ORIGINS"))
        : [$"http://localhost:{profile.Port}", $"http://127.0.0.1:{profile.Port}"];

    if (cloudMode)
    {
        CloudConfiguration.ValidateCloudSettings(
            Environment.GetEnvironmentVariable("SHIPRIGHT__DB_CONNECTION"),
            Environment.GetEnvironmentVariable("SHIPRIGHT__CORS_ORIGINS"),
            Environment.GetEnvironmentVariable("SHIPRIGHT__GOOGLE_CLIENT_ID"),
            Environment.GetEnvironmentVariable("SHIPRIGHT__GOOGLE_CLIENT_SECRET"));
    }

    builder.Services.AddCors(options =>
        options.AddPolicy("ShipRightPolicy", policy =>
        {
            if (cloudMode)
            {
                policy.WithOrigins(allowedOrigins)
                      .AllowAnyHeader()
                      .AllowAnyMethod()
                      .AllowCredentials();
            }
            else
            {
                policy.WithOrigins(allowedOrigins)
                      .AllowAnyHeader()
                      .AllowAnyMethod();
            }
        }));

    // ─── DI Registration ───────────────────────────────────────────

    if (cloudMode)
    {
        CloudDiRegistrar.Register(builder.Services, builder.Configuration, dataDir);
    }
    else
    {
        RegisterDesktopServices(builder.Services, dataDir);
    }
    builder.Services.AddSingleton<IHostStatsProvider, HostStatsService>();
    builder.Services.AddSingleton<ErrorJournal>();
    builder.Services.AddSingleton<IHostSwapTargetProvider, HostSwapTargetProvider>();
    builder.Services.AddSingleton<IHostSwapStatsProvider, HostSwapStatsProvider>();
    builder.Services.AddSingleton<HostSwapService>();

    var app = builder.Build();

    // ─── Middleware Pipeline ────────────────────────────────────────

    app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
    {
        context.Response.StatusCode = 500;
        context.Response.ContentType = "application/json";
        var requestId = context.TraceIdentifier;
        var failure = context.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>()?.Error;
        if (failure is not null)
            app.Services.GetService<ErrorJournal>()?.Record(requestId, context.Request.Path, failure);
        Log.Fatal(failure, "Unhandled exception on {Path} [{RequestId}]", context.Request.Path, requestId);
        await context.Response.WriteAsJsonAsync(new
        {
            isError = true,
            requestId,
            message = $"An unexpected error occurred. Check logs for request ID {requestId}."
        });
    }));

    if (cloudMode)
    {
        // Caddy terminates TLS and forwards to the app over plain HTTP on the compose network. Without this the
        // OAuth handler builds http:// callback URLs for both the challenge and the token exchange, which Google
        // rejects. The app is not exposed publicly (only localhost and the compose network), so trusting the
        // proxy's forwarded headers is safe; without the Clear() calls only loopback proxies are trusted.
        var forwarded = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost
        };
        forwarded.KnownProxies.Clear();
        forwarded.KnownIPNetworks.Clear();
        app.UseForwardedHeaders(forwarded);

        app.UseRateLimiter();
        app.UseMiddleware<DatabaseTransactionMiddleware>();
    }

    app.UseCors("ShipRightPolicy");
    app.UsePageIndexRewrite(app.Environment.WebRootFileProvider);
    app.UseDefaultFiles();
    app.UseStaticFiles(StaticAssetCaching.Options());

    if (cloudMode)
    {
        // Sign-in: the cookie identifies the person, their company claim scopes every query, and the
        // fallback policy (role rules) guards every endpoint that is not explicitly marked public.
        app.UseAuthentication();
        app.UseMiddleware<AuthDiagnosticsMiddleware>();
        app.UseMiddleware<CompanyContextMiddleware>();
        app.UseMiddleware<ActiveCompanyMiddleware>();
        app.UseAuthorization();
    }

    // ─── Routes ────────────────────────────────────────────────────

    if (cloudMode)
    {
        app.MapIdentityAuthRoutes();
        app.MapTeamRoutes();
        app.MapCompanyRoutes();
        app.MapAiRoutes();
    }

    app.MapHealthRoutes(profile, cloudMode ? AppMode.Cloud : AppMode.Desktop);
    app.MapSystemRoutes();
    app.MapElevationRoutes();
    app.MapHostSwapRoutes();
    app.MapTailnetRoutes();
    app.MapWslDiskRoutes();
    app.MapDockerCleanupRoutes();
    app.MapSystemCheckRoutes();
    app.MapDiskJobRoutes();
    app.MapBuildForceAbortRoutes();
    app.MapWslDiskShrinkRoutes();
    app.MapFsRoutes();
    app.MapFsRemoteMkdirRoute();
    app.MapProjectRoutes(cloudMode);
    app.MapPlatformRoutes();
    app.MapGitRoutes();
    app.MapNotificationRoutes();
    app.MapProjectPathRefreshRoutes();
    app.MapSetupRoutes();
    app.MapAdoptionRoutes();
    app.MapProjectBuildSourceRoutes();
    app.MapProjectLocalCleanupRoutes();
    app.MapProjectSpaceRoutes();
    // Build-on-server deploys run in both modes: the local user in desktop, a signed-in Operator in cloud. The
    // rules and the company scope are applied before the deploy service is reached, and every query it makes is
    // filtered by the caller's company.
    app.MapJitDeployRoutes();
    app.MapJitHintRoutes();
    // The credential list and the repository access check only read through the project's own stored server, so a
    // signed-in cloud user needs them too: the first deploy cannot be set up without them. They stay scoped to the
    // caller's company like the rest of the Jit routes.
    app.MapJitDeployKeyRoutes();
    app.MapJitCredentialRoutes();
    app.MapBootstrapDeploymentRoutes();
    if (!cloudMode)
    {
        app.MapJitEnvDuplicateRoutes();
        app.MapJitEnvDivergenceRoutes();
        // These read a path on the machine running ShipRight; in cloud that machine is not the build host.
        app.MapJitComposeFileRoutes();
        app.MapJitDockerfileRoutes();
    }
    app.MapProjectBundleRoutes();
    app.MapProjectSummaryRoutes();
    app.MapBuildRoutes();
    app.MapDatabaseRoutes();
    app.MapBackupToolRoutes();
    app.MapBackupCoverageRoutes();
    app.MapSshTerminalRoutes();
    app.MapContainerLogRoutes();
    app.MapRepoMaintenanceRoutes();
    app.MapComposeRepoRoutes();
    app.MapServerRoutes();
    app.MapServerBootstrapRoutes();
    app.MapServerLogRoutes();
    app.MapServerSwapRoutes();
    app.MapServerFilesRoutes();
    app.MapConnectionTestRoutes();
    app.MapHostKeyRoutes();
    if (cloudMode)
    {
        app.MapSchedulerCoreRoutes();
        app.MapCloudSchedulerHistoryRoutes();
    }
    else
    {
        app.MapSchedulerRoutes();
    }
    app.MapSshKeyRoutes();
    app.MapServerSshKeyRoutes();
    if (cloudMode)
    {
        app.MapWatchBranchCoreRoutes();
        app.MapCloudWatchBranchHistoryRoutes();
    }
    else
    {
        app.MapWatchBranchRoutes();
    }
    app.MapResourceRoutes();
    app.MapKeyFileRoutes();
    app.MapPipelineRoutes();

    // Public: the web app's own page; its data only ever comes through the guarded /api routes.
    app.MapFallbackToFile("index.html", StaticAssetCaching.FallbackOptions()).AllowAnonymous();

    // ─── Startup ───────────────────────────────────────────────────

    if (cloudMode)
    {
        _ = app.Services.GetRequiredService<IPasswordResetEmailSender>();
        // Idempotent: upgrades existing accounts and company data to the Identity tables, or does nothing.
        await app.Services.GetRequiredService<MigrationRunner>().RunAsync();
    }

    // Start-up work and the schedulers started below belong to no one company: they run as system work.
    // Desktop mode has no company context and no scope is needed.
    using (app.Services.GetService<ICompanyContext>()?.BeginSystemScope())
    {
        await app.Services.GetRequiredService<IBuildStore>().MarkInterruptedAsync();
        await StaleBuilds.SweepAtStartupAsync(app.Services.GetRequiredService<IBuildStore>());

        var projectCount = app.Services.GetRequiredService<IProjectStore>().Count;
        var buildCount   = app.Services.GetRequiredService<IBuildStore>().Count;
        Log.Information("ShipRight starting on port {Port}", profile.Port);
        Log.Information("Data directory: {DataDir}", dataDir);
        Log.Information("{ProjectCount} projects, {BuildCount} builds loaded", projectCount, buildCount);

        await app.StartAsync();
    }

    if (args.Contains("--browser"))
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(1500);
            try
            {
                Process.Start(new ProcessStartInfo($"http://127.0.0.1:{profile.Port}") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Failed to open browser");
            }
        });
    }

    await app.WaitForShutdownAsync();
}
catch (Exception ex)
{
    Log.Fatal(ex, "ShipRight failed to start");
}
finally
{
    Log.CloseAndFlush();
}

// ─── Service Registration Methods ───────────────────────────────────

static void RegisterDesktopServices(IServiceCollection services, string dataDir)
{
    services.AddSingleton<SqliteProjectStore>(_ => new SqliteProjectStore(dataDir));
    services.AddSingleton<IProjectStore>(sp =>
        new ServiceSettingsPreservingProjectStore(
            new BuildSourcePreservingProjectStore(
                new DockerCredentialPreservingProjectStore(sp.GetRequiredService<SqliteProjectStore>()))));
    services.AddSingleton<IBuildStore>(_ => new SqliteBuildStore(dataDir));
    services.AddSingleton<BuildEventBus>();
    services.AddSingleton<PushLedger>();
    services.AddSingleton<IProcessRunner>(sp => new PushRecordingProcessRunner(new ProcessRunner(), sp.GetRequiredService<PushLedger>()));
    // A service may name its own Dockerfile, build stage and arguments. Wrapped around the registrations above, which stay as they were.
    services.DecorateSingleton<IProjectStore>((sp, inner) => new BuildRecipePreservingProjectStore(inner));
    services.DecorateSingleton<IProcessRunner>((sp, inner) => new BuildRecipeProcessRunner(inner, sp.GetRequiredService<IProjectStore>()));
    services.AddSingleton<KnownHostsStore>();
    services.AddSingleton<ISshRunner>(sp => new ComposeProvisioningSshRunner(
        new SshRunner(sp.GetRequiredService<KnownHostsStore>()), sp.GetRequiredService<IProjectStore>()));

    // Command resolution layer (native / WSL / SSH)
    services.AddSingleton<IExecutionTargetProvider, ExecutionTargetProvider>();
    services.AddSingleton<IWslToolLocator>(sp => new WslToolLocator(sp.GetRequiredService<IProcessRunner>()));
    services.AddSingleton(sp => CommandResolverRegistry.CreateDefault(sp.GetRequiredService<IWslToolLocator>()));
    services.AddSingleton<ICommandExecutor>(sp => new CommandExecutor(
        sp.GetRequiredService<IExecutionTargetProvider>(),
        sp.GetRequiredService<CommandResolverRegistry>(),
        sp.GetRequiredService<IProcessRunner>(),
        sp.GetRequiredService<ISshRunner>()));
    services.AddSingleton<AwsCliInstaller>();

    // Builds in place unless a project opts into clean-snapshot builds (see SnapshotBuildOrchestrator).
    services.AddSingleton<BuildOrchestrator, FailureCleaningBuildOrchestrator>();
    services.AddSingleton<ComposeRepoService>();
    // Build-on-server deploys (opt-in per project; stored apart from the project so nothing about it changes).
    services.AddSingleton<IJitConfigStore>(_ => new JsonJitConfigStore(dataDir));
    services.AddSingleton<IJitClock, SystemJitClock>();
    services.AddSingleton<JitLocalBranchGuard>();
    services.AddSingleton<JitDeployAttemptStore>(_ => new JitDeployAttemptStore(dataDir));
    services.AddSingleton<JitDeployService>();
    services.AddSingleton<JitDryRunService>();
    services.AddSingleton<NetworkSnapshot>();
    // Bootstrap deployments: a reviewed plan writes a server, project and build-on-server settings from scratch.
    services.AddSingleton<IBootstrapKeyProvisioner, SshKeyBootstrapProvisioner>();
    services.AddSingleton<BootstrapApplier>();
    // Platform spine: flags, methods, rules and shadow proposals. Dark until a flag says otherwise.
    services.AddPlatformSpine();
    // GitHub repository inspection: read-only metadata for the onboarding step.
    services.AddGitProviders();
    // Notifications: in-app + Telegram through the standalone eleza CLI. Email notifications are skipped.
    services.AddSingleton<TelegramCliNotifier>();
    // The read-only "explain this failure" helper. Off unless SHIPRIGHT__AI__EXPLAIN turns it on.
    services.AddBuildExplainer();
    services.AddSingleton<MariaDbProvider>();
    services.AddSingleton<SqlServerProvider>();
    services.AddSingleton<IDbProviderResolver>(sp => new DbProviderResolver(
        sp.GetRequiredService<MariaDbProvider>(),
        sp.GetRequiredService<SqlServerProvider>()));
    services.AddSingleton<DatabaseOrchestrator>();
    services.AddSingleton<DatabaseBackupService>();
    services.AddSingleton<IServerStore>(_ => new SqliteServerStore(dataDir));
    services.AddTailscaleNetworking(dataDir);
    services.AddBackupArchive(dataDir);
    services.AddSingleton<SshKeyStore>(_ => new SshKeyStore(dataDir));
    services.AddSingleton<IRemoteHostProvider, LinuxSshProvider>();
    services.AddSingleton<IMonitoringProvider, LinuxSshMonitoringProvider>();
    // Connection diagnostics: logs timing, full error chains and a DNS / port-22 / Tailscale snapshot. Behaviour unchanged.
    services.DecorateSingleton<ISshRunner>((sp, inner) => new ShipRight.Modules.ConnectionTest.DiagnosticSshRunner(inner));
    services.DecorateSingleton<IMonitoringProvider>((sp, inner) => new ShipRight.Modules.ConnectionTest.DiagnosticMonitoringProvider(inner));
    services.AddSchedulerModule();
    // The scheduler module registers its history stores from ~/.shipright; override them so every
    // desktop data file lives under the resolved profile directory (R11: a smoke run must not touch
    // the real user data directory, whether it passes or fails).
    services.AddSingleton<SqliteBackupHistoryStore>(_ => new SqliteBackupHistoryStore(dataDir));
    services.AddSingleton<SqliteBackupOverflowStore>(sp =>
        new SqliteBackupOverflowStore(dataDir, sp.GetRequiredService<TempoScheduler<BackupJob>>()));
    services.AddWatchBranchModule();
    services.AddSingleton<SqliteWatchBranchHistoryStore>(_ => new SqliteWatchBranchHistoryStore(dataDir));
    services.AddSingleton<IDockerRegistryResourceStore>(_ => new SqliteDockerRegistryResourceStore(dataDir));
    services.AddSingleton<IScriptResourceStore>(_ => new SqliteScriptResourceStore(dataDir));
    services.AddSingleton<ICredentialResourceStore>(_ => new SqliteCredentialResourceStore(dataDir));
    services.AddSingleton<IKeyFileResourceStore>(_ => new SqliteKeyFileResourceStore(dataDir));
    services.AddSingleton<IPipelineResourceStore>(_ => new SqlitePipelineResourceStore(dataDir));
    services.AddSingleton<IAwsProfileResourceStore>(_ => new SqliteAwsProfileResourceStore(dataDir));
    services.AddSingleton<IAwsCredentialsReader>(sp => new AwsCredentialsReader(
        sp.GetService<IProcessRunner>()));
    services.AddSingleton<AwsProfileValidator>();
    services.AddSingleton<ResourceResolutionService>();
    services.AddProjectBundle();
    services.AddSingleton<ScriptExecutor>();
    services.AddSingleton<RegistryRotationCoordinator>();
    services.AddSingleton<BuildMachineImagePruner>(sp => new PushAwareImagePruner(
        sp.GetRequiredService<IProcessRunner>(), sp.GetService<IBuildStore>(), sp.GetRequiredService<PushLedger>()));
    services.AddSingleton<WslDiskService>();
    services.AddSingleton<WslVhdxLocator>();
    services.AddSingleton<WslDiskShrinker>();
    services.AddSingleton<DockerCleanupService>();
    services.AddSingleton<SystemCheckService>();
    services.AddSingleton<ProjectSpaceService>();
    services.AddSingleton(DiskJobRegistration.Create);
}

// Lets WebApplicationFactory start the real app in tests.
public partial class Program;
