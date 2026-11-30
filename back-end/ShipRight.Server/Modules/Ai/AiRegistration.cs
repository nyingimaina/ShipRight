using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ShipRight.Shared.Tenancy;

namespace ShipRight.Modules.Ai;

public static class AiRegistration
{
    // Always registered; the endpoint refuses to call it unless SHIPRIGHT__AI__EXPLAIN turns it on. In cloud,
    // useStoredKeys wires the caller's stored key ahead of tool detection.
    public static IServiceCollection AddBuildExplainer(this IServiceCollection services, bool useStoredKeys = false)
    {
        services.AddSingleton(ExplainSettings.FromEnvironment());
        services.TryAddSingleton<IAiSettings, EnvironmentAiSettings>();

        if (!useStoredKeys)
        {
            services.AddSingleton<IBuildExplainer>(_ => new SafeBuildExplainer(() => new HakiriLibraryExplainer()));
            return services;
        }

        services.AddSingleton<IBuildExplainer>(sp =>
        {
            var resolver = sp.GetRequiredService<AiKeyResolver>();
            var company = sp.GetRequiredService<ICompanyContext>();
            var accessor = sp.GetRequiredService<IHttpContextAccessor>();

            return new SafeBuildExplainer(() => new HakiriLibraryExplainer(
                Hakiri.Toolkit.HakiriBootstrap.SetupAsync,
                ct =>
                {
                    var companyId = company.CompanyId;
                    if (companyId is null) return Task.FromResult<ResolvedAiKey?>(null);
                    var userId = accessor.HttpContext?.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
                    return resolver.ResolveAsync(new AiKeyContext(companyId.Value.ToString(), userId), ct);
                },
                null));
        });

        return services;
    }
}
