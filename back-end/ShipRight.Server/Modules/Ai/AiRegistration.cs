using Microsoft.Extensions.DependencyInjection;

namespace ShipRight.Modules.Ai;

public static class AiRegistration
{
    // Always registered; the endpoint refuses to call it unless SHIPRIGHT__AI__EXPLAIN turns it on.
    public static IServiceCollection AddBuildExplainer(this IServiceCollection services)
    {
        services.AddSingleton(ExplainSettings.FromEnvironment());
        services.AddSingleton<IBuildExplainer>(_ => new SafeBuildExplainer(() => new HakiriLibraryExplainer()));
        return services;
    }
}
