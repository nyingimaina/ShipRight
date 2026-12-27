using ShipRight.Modules.Ai;
using ShipRight.Modules.Auth.Services;
using ShipRight.Modules.BootstrapDeployment;
using ShipRight.Modules.Builds;
using ShipRight.Modules.ComposeRepo;
using ShipRight.Modules.ConnectionTest;
using ShipRight.Modules.Database;
using ShipRight.Modules.Git;
using ShipRight.Modules.Identity;
using ShipRight.Modules.JitDeploy;
using ShipRight.Modules.Notifications;
using ShipRight.Modules.Platform;
using ShipRight.Modules.Projects;
using ShipRight.Modules.RemoteHost;
using ShipRight.Modules.RepoMaintenance;
using ShipRight.Modules.Resources;
using ShipRight.Modules.Scheduler;
using ShipRight.Modules.Servers;
using ShipRight.Modules.Services;
using ShipRight.Modules.Setup;
using ShipRight.Modules.Ssh;
using ShipRight.Modules.System;
using ShipRight.Modules.Tailscale;
using ShipRight.Modules.Transfer;
using ShipRight.Modules.Updates;
using ShipRight.Modules.WatchBranch;
using ShipRight.RuntimeConfig;

namespace ShipRight.Server;

/// <summary>
/// Every API route, mapped in one place and in one order. It takes the mode explicitly, so the route table a test
/// builds is the same table the server serves - including which routes a hosted install must not have at all.
/// </summary>
public static class ApplicationRoutes
{
    public static void Map(WebApplication app, bool cloudMode, AppProfile profile)
    {
        if (cloudMode)
        {
            app.MapIdentityAuthRoutes();
            app.MapTeamRoutes();
            app.MapCompanyRoutes();
            app.MapAiRoutes();
        }

        app.MapHealthRoutes(profile, cloudMode ? AppMode.Cloud : AppMode.Desktop);
        app.MapSystemRoutes(includeShutdown: !cloudMode);
        app.MapTailnetRoutes();
        app.MapBuildForceAbortRoutes();
        app.MapProjectRoutes(cloudMode);
        app.MapProjectGroupRoutes();
        app.MapPlatformRoutes();
        app.MapGitRoutes();
        app.MapNotificationRoutes();
        app.MapProjectBuildSourceRoutes();
        app.MapProjectSpaceRoutes(cloudMode);

        if (!cloudMode)
        {
            // These routes act on the machine running ShipRight: they read and write its file system, run commands
            // on it, or stop it. In cloud that machine belongs to every company at once, so no caller is safe for
            // them. They are not mounted at all, and HostScopedRouteTests proves they stay absent.
            HostScopedRoutes.Map(app);
            app.MapUpdateRoutes();
        }

        // Build-on-server deploys run in both modes: the local user in desktop, a signed-in Operator in cloud. The
        // rules and the company scope are applied before the deploy service is reached, and every query it makes is
        // filtered by the caller's company.
        app.MapJitDeployRoutes();
        app.MapJitHintRoutes();
        // The credential list and the repository access check only read through the project's own stored server, so
        // a signed-in cloud user needs them too: the first deploy cannot be set up without them. They stay scoped to
        // the caller's company like the rest of the Jit routes.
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
        app.MapDatabaseRoutes(cloudMode);
        app.MapDbScriptRoutes();
        app.MapBackupToolRoutes();
        app.MapBackupCoverageRoutes();
        app.MapSshTerminalRoutes();
        app.MapSshShellRoutes();
        app.MapContainerLogRoutes();
        app.MapRepoMaintenanceRoutes();
        app.MapComposeRepoRoutes();
        app.MapServerRoutes(cloudMode);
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
    }
}
