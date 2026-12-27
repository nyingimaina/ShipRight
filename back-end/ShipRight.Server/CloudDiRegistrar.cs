using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Jattac.Libs.Tempo;
using Jattac.Libs.Tempo.Scheduling;
using Serilog;
using ShipRight.Database;
using ShipRight.Modules.Auth.Services;
using ShipRight.Modules.Ai;
using ShipRight.Modules.BootstrapDeployment;
using ShipRight.Modules.Builds;
using ShipRight.Modules.ComposeRepo;
using ShipRight.Modules.Database;
using ShipRight.Modules.Identity;
using ShipRight.Modules.JitDeploy;
using ShipRight.Modules.Git;
using ShipRight.Modules.Notifications;
using ShipRight.Modules.Platform;
using ShipRight.Modules.Database.Providers;
using ShipRight.Modules.Projects;
using ShipRight.Modules.RemoteHost;
using ShipRight.Modules.Resources;
using ShipRight.Modules.System;
using ShipRight.Modules.System.WslDisk;
using ShipRight.Modules.Resources.Stores;
using ShipRight.Modules.Scheduler;
using ShipRight.Modules.Servers;
using ShipRight.Modules.Tailscale;
using ShipRight.Modules.Transfer;
using ShipRight.Modules.Services;
using ShipRight.Modules.Ssh;
using ShipRight.Modules.WatchBranch;
using ShipRight.Shared.CommandExecution;
using ShipRight.Shared.Events;
using ShipRight.Shared.ProcessRunner;
using ShipRight.Shared.SshRunner;
using ShipRight.Shared.Store;
using ShipRight.Shared.Tenancy;

namespace ShipRight.Server;

public static class CloudDiRegistrar
{
    public static void Register(IServiceCollection services, ConfigurationManager config, string dataDir)
    {
        CloudDatabaseRegistrar.Register(
            services,
            config,
            Environment.GetEnvironmentVariable("SHIPRIGHT__DB_CONNECTION"));

        services.AddShipRightIdentity(GoogleSettings.FromEnvironment());
        services.AddSingleton<IPasswordResetEmailSender, SmtpPasswordResetEmailSender>();

        services.AddRateLimiter(options =>
        {
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 100,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                    }));
            options.AddFixedWindowLimiter("Api", opt =>
            {
                opt.PermitLimit = 100;
                opt.Window = TimeSpan.FromMinutes(1);
                opt.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
                opt.QueueLimit = 0;
            });
            options.RejectionStatusCode = 429;

            // Asking for password resets is limited so nobody can flood an inbox with reset emails.
            options.AddPolicy(AuthEndpoints.PasswordResetLimiter, context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromHours(1), QueueLimit = 0 }));
            options.AddPolicy(AuthEndpoints.AuthAttemptsLimiter, context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        });

        // MariaDB-backed stores, each limited to the signed-in person's company
        services.AddSingleton<CompanyMoveService>();
        services.AddSingleton<CompanyScopedProjectStore>();
        services.AddSingleton<IProjectStore>(sp =>
            new GroupPreservingProjectStore(sp.GetRequiredService<CompanyScopedProjectStore>()));
        services.AddSingleton<IProjectGroupStore, CompanyScopedProjectGroupStore>();
        services.AddSingleton<IServerStore, CompanyScopedServerStore>();
        services.AddSingleton<IBuildStore, CompanyScopedBuildStore>();
        services.AddSingleton<IDockerRegistryResourceStore, CompanyScopedDockerRegistryResourceStore>();
        services.AddSingleton<IScriptResourceStore, CompanyScopedScriptResourceStore>();
        services.AddSingleton<ICredentialResourceStore, CompanyScopedCredentialResourceStore>();
        services.AddSingleton<IKeyFileResourceStore, CompanyScopedKeyFileResourceStore>();
        services.AddSingleton<IPipelineResourceStore, CompanyScopedPipelineResourceStore>();
        services.AddSingleton<IAwsProfileResourceStore, CompanyScopedAwsProfileResourceStore>();
        services.AddSingleton<MariaDbBackupHistoryStore>();
        services.AddSingleton<MariaDbWatchBranchHistoryStore>();

        // Shared infrastructure
        services.AddSingleton<BuildEventBus>();
        services.AddSingleton<IProcessRunner, ProcessRunner>();
        services.AddSingleton<KnownHostsStore>();
        services.AddSingleton<ISshRunner, SshRunner>();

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

        services.AddSingleton<BuildOrchestrator>();
        services.AddSingleton<ComposeRepoService>();
        services.AddSingleton<MariaDbProvider>();
        services.AddSingleton<SqlServerProvider>();
        services.AddSingleton<IDbProviderResolver>(sp => new GuardedDbProviderResolver(new DbProviderResolver(
            sp.GetRequiredService<MariaDbProvider>(),
            sp.GetRequiredService<SqlServerProvider>())));
        services.AddSingleton<DatabaseOrchestrator>();
        services.AddSingleton<DatabaseBackupService>();
        services.AddSingleton(_ => new DbScriptStore());
        services.AddTailscaleNetworking(DataDirectory.Resolve());
        services.AddBackupArchive(DataDirectory.Resolve());

        // Hosted: each company encrypts with its own key. Replaces the single keyring registered just above.
        services.AddSingleton<BackupKeyring>(sp => new CompanyBackupKeyring(DataDirectory.Resolve(),
            sp.GetRequiredService<ICompanyContext>(),
            projectId => sp.GetRequiredService<CompanyScope>()
                .InsertCompanyAsync(Guid.TryParse(projectId, out var id) ? id : null)));
        services.AddSingleton<IRemoteHostProvider, LinuxSshProvider>();
        services.AddSingleton<IMonitoringProvider, LinuxSshMonitoringProvider>();
        services.AddSingleton<IHostStatsProvider, HostStatsService>();
        services.AddSingleton<IHostSwapTargetProvider, HostSwapTargetProvider>();
        services.AddSingleton<IHostSwapStatsProvider, HostSwapStatsProvider>();
        services.AddSingleton<HostSwapService>();
        services.AddSingleton<SshKeyStore>(_ => new SshKeyStore(DataDirectory.Resolve()));
        // JIT deploy routes are mapped in both modes (a signed-in Operator deploys in cloud), so their services
        // must resolve here too: the deploy service, dry run, attempt log, branch guard and the clock it waits on.
        services.AddSingleton<IJitConfigStore>(_ => new JsonJitConfigStore(DataDirectory.Resolve()));
        services.AddSingleton<IJitClock, SystemJitClock>();
        services.AddSingleton<JitDeployLock>(_ => JitDeployLock.Shared);
        services.AddSingleton<JitLocalBranchGuard>();
        services.AddSingleton<JitDeployAttemptStore>(_ => new JitDeployAttemptStore(DataDirectory.Resolve()));
        services.AddSingleton<JitDeployService>();
        services.AddSingleton<JitDryRunService>();
        services.AddSingleton<ShipRight.Modules.Proxy.CaddyProxyInstaller>();
        services.AddSingleton<ShipRight.Modules.Proxy.CaddyProxyService>();
        services.AddSingleton<NetworkSnapshot>();
        services.AddSingleton<IBootstrapKeyProvisioner, SshKeyBootstrapProvisioner>();
        services.AddSingleton<BootstrapApplier>();
        // The spine is shared by both modes; in cloud its flags and proposals persist.
        services.AddPlatformSpine(persistent: true);
        services.AddGitProviders();
        services.AddSingleton<TelegramCliNotifier>();
        services.AddBuildExplainer(useStoredKeys: true);
        services.AddAiKeys(dataDir);
        services.AddSingleton<IAwsCredentialsReader>(sp => new AwsCredentialsReader(
            sp.GetService<IProcessRunner>()));
        services.AddSingleton<AwsProfileValidator>();
        services.AddSingleton<ResourceResolutionService>();
        services.AddProjectBundle();
        services.AddSingleton<RegistryRotationCoordinator>();
        services.AddSingleton<BuildMachineImagePruner>();
        services.AddSingleton<WslDiskService>();
        services.AddSingleton<ShipRight.Modules.System.WslDisk.WslVhdxLocator>();
        services.AddSingleton<WslDiskShrinker>();
        services.AddSingleton<ShipRight.Modules.System.DockerCleanup.DockerCleanupService>();
        services.AddSingleton<ShipRight.Modules.System.SystemCheck.SystemCheckService>();
        services.AddSingleton<ProjectSpaceService>();
        services.AddSingleton(ShipRight.Modules.System.DockerCleanup.DiskJobRegistration.Create);

        // ── Scheduler (cloud: MariaDB-backed history) ──────────────────────────
        CloudSchedulerRegistrar.Register(services);

        // ── Watch Branch (cloud: MariaDB-backed history) ──────────────────────
        services.AddSingleton<TempoQueue<TempoScheduledWork<WatchBranchJob>>>(sp =>
        {
            // Background work belongs to no signed-in person: it runs as system work across companies.
            using var systemScope = sp.GetRequiredService<ICompanyContext>().BeginSystemScope();
            var processor = new WatchBranchJobProcessor(
                sp.GetRequiredService<IProjectStore>(),
                sp.GetRequiredService<BuildOrchestrator>(),
                sp.GetRequiredService<IProcessRunner>());
            var queue = new TempoQueue<TempoScheduledWork<WatchBranchJob>>(processor,
                new TempoQueueSettings
                {
                    MessagesPerSecond = 1, BurstCapacity = 3, ChannelCapacity = 200,
                    MaxPendingItemsPerTenant = 3, ResumeThresholdFactor = 0.5,
                    PriorityLaneCount = 1, DepthReportInterval = TimeSpan.FromSeconds(60),
                    ObservabilityReportInterval = TimeSpan.FromSeconds(60),
                }, sp.GetService<ILoggerFactory>());
            var history = sp.GetRequiredService<MariaDbWatchBranchHistoryStore>();

            queue.OnProcessed += async (correlationId, work) =>
            {
                await history.Append(new WatchBranchHistoryRecord
                {
                    ProjectId = work.Job.ProjectId, ProjectName = work.Job.ProjectName,
                    BranchName = work.Job.BranchName, Status = "triggered",
                    TriggeredAt = DateTime.UtcNow, ScheduleId = work.ScheduleId,
                    CorrelationId = correlationId,
                });
            };

            queue.OnFailed += async (correlationId, work, error) =>
            {
                await history.Append(new WatchBranchHistoryRecord
                {
                    ProjectId = work.Job.ProjectId, ProjectName = work.Job.ProjectName,
                    BranchName = work.Job.BranchName, Status = "failed",
                    TriggeredAt = DateTime.UtcNow, ErrorMessage = error,
                    ScheduleId = work.ScheduleId, CorrelationId = correlationId,
                });
            };

            queue.OnDepthReport += snapshot =>
            {
                Log.Information("WatchBranch queue depth: pending={Pending}", snapshot.PendingCount);
                return Task.CompletedTask;
            };

            return queue;
        });

        services.AddSingleton<TempoScheduler<WatchBranchJob>>(sp =>
            new TempoScheduler<WatchBranchJob>(
                sp.GetRequiredService<TempoQueue<TempoScheduledWork<WatchBranchJob>>>(),
                new TempoSchedulerSettings { TickInterval = TimeSpan.FromSeconds(10), MaxCatchUpSlots = 10 }));

        // Schedules are registered in a hosted service (not the DI factory) so start-up never blocks
        // on async work (USR-003); this is added before WatchBranchHostedService, which starts the scheduler.
        services.AddHostedService<WatchBranchScheduleRegistrar>();
        services.AddHostedService<WatchBranchHostedService>();
    }
}

// Registers each project's watch branch as a schedule at start-up, across every company.
internal sealed class WatchBranchScheduleRegistrar(
    TempoScheduler<WatchBranchJob> scheduler,
    IProjectStore projects,
    ICompanyContext companyContext) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        using var systemScope = companyContext.BeginSystemScope();
        var all = await projects.GetAllAsync();
        var count = 0;
        foreach (var p in all)
        {
            if (string.IsNullOrWhiteSpace(p.WatchBranch) || p.GitRepos.Count == 0) continue;
            var interval = TimeSpan.FromSeconds(Math.Max(60, p.WatchPollSeconds));
            try
            {
                scheduler.Register(new WatchBranchJob
                {
                    TenantId = WatchBranchJob.TenantIdFromProject(p.Id), ProjectId = p.Id,
                    ProjectName = p.Name, RepoPath = p.GitRepos[0].RepoPath,
                    BranchName = p.WatchBranch, WatchSteps = p.WatchSteps,
                }, new TempoSchedule.Every(interval), MissedRunPolicy.Skip, OverlapPolicy.Skip);
                count++;
            }
            catch (Exception ex) { Log.Error(ex, "WatchBranch: failed to register schedule for {Project}", p.Name); }
        }
        Log.Information("WatchBranch: {Count} watch schedules registered at startup", count);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
