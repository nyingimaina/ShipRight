using Microsoft.Extensions.DependencyInjection;

namespace ShipRight.Modules.Platform;

/// <summary>
/// Registers the spine in either mode. Everything is additive and dark: no route changes, no existing service is
/// replaced, and no flag is on. In cloud the stores persist; in desktop they stay in memory.
/// </summary>
public static class PlatformRegistration
{
    public static IServiceCollection AddPlatformSpine(this IServiceCollection services, bool persistent = false)
    {
        if (persistent)
        {
            services.AddSingleton<IFeatureFlagStore, MariaDbFeatureFlagStore>();
            services.AddSingleton<IShadowProposalStore, MariaDbShadowProposalStore>();
        }
        else
        {
            services.AddSingleton<IFeatureFlagStore, InMemoryFeatureFlagStore>();
            services.AddSingleton<IShadowProposalStore, InMemoryShadowProposalStore>();
        }

        services.AddSingleton<IRuleEngine, RuleEngine>();
        services.AddSingleton<IDeploymentMethod, JitDeploymentMethod>();
        services.AddSingleton<IDeploymentMethod, LegacyDeploymentMethod>();
        services.AddSingleton<IDeploymentMethodRegistry, DeploymentMethodRegistry>();
        services.AddSingleton<IDeploymentAdvisor, DeterministicAdvisor>();
        services.AddSingleton<ShadowAdvisor>();
        return services;
    }
}

public static class PlatformRoutes
{
    public static void MapPlatformRoutes(this WebApplication app)
    {
        // A read-only window on the spine: which methods exist, which flags are set, and what the shadow advisor
        // recorded. It exposes no secrets and changes nothing.
        app.MapGet("/api/platform/status", async (IDeploymentMethodRegistry methods, IFeatureFlagStore flags) =>
            Results.Ok(new
            {
                methods = methods.All,
                flags = await flags.GetAllAsync(),
            }));

        app.MapGet("/api/platform/proposals", async (IShadowProposalStore proposals) =>
            Results.Ok(await proposals.GetAllAsync()));
    }
}
