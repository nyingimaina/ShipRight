namespace ShipRight.Modules.Platform;

using ShipRight.Modules.DockerAdoption;
using ShipRight.Modules.Filesystem;
using ShipRight.Modules.Projects;
using ShipRight.Modules.Setup;
using ShipRight.Modules.System;
using ShipRight.Modules.System.DockerCleanup;
using ShipRight.Modules.System.SystemCheck;
using ShipRight.Modules.System.WslDisk;

/// <summary>
/// The routes that act on the machine running ShipRight: they read and write its file system, run commands on it,
/// or stop it. They are mounted only in desktop mode, where that machine is the person's own.
///
/// In cloud the same machine holds every company's projects, keys and backups at once, so there is no caller who
/// can safely be given them. Keeping the list in one place means a new host route joins the closed default rather
/// than the open one, and <c>HostScopedRouteTests</c> can prove the cloud route table never contains them.
/// </summary>
public static class HostScopedRoutes
{
    public static void Map(WebApplication app)
    {
        app.MapElevationRoutes();
        app.MapHostSwapRoutes();
        app.MapWslDiskRoutes();
        app.MapDockerCleanupRoutes();
        app.MapSystemCheckRoutes();
        app.MapDiskJobRoutes();
        app.MapWslDiskShrinkRoutes();
        app.MapFsRoutes();
        app.MapFsRemoteMkdirRoute();
        app.MapProjectPathRefreshRoutes();
        app.MapSetupRoutes();
        app.MapAdoptionRoutes();
        app.MapProjectLocalCleanupRoutes();
    }
}
