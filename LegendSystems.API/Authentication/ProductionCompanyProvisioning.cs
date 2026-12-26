using Microsoft.AspNetCore.DataProtection;

namespace LegendSystems.API.Authentication;

internal static class ProductionCompanyProvisioning
{
    internal const string EnabledKey = "CompanyProvisioning:Enabled";

    internal static void Add(WebApplicationBuilder builder, bool worksAdminEnabled)
    {
        if (!builder.Environment.IsProduction() || !worksAdminEnabled || !Enabled(builder.Configuration))
            return;

        builder.Services.AddSingleton(provider => new CentralCompanyProvisioning(
            provider.GetRequiredService<CentralAuthStore>(), provider.GetRequiredService<CompanyRegistry>(),
            CentralAuthStore.ReadInstallationConnection(builder.Configuration),
            provider.GetRequiredService<ILogger<CentralCompanyProvisioning>>(), builder.Configuration,
            provider.GetRequiredService<IDataProtectionProvider>()));
        builder.Services.AddHostedService(provider => provider.GetRequiredService<CentralCompanyProvisioning>());
    }

    internal static bool Enabled(IConfiguration configuration) =>
        bool.TryParse(configuration[EnabledKey], out var enabled) && enabled;
}
