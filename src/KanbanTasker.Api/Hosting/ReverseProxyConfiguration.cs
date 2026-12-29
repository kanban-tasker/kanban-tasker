using Microsoft.AspNetCore.HttpOverrides;
using System.Net;

namespace KanbanTasker.Api.Hosting;

public static class ReverseProxyConfiguration
{
    public static ReverseProxyOptions AddTrustedForwarding(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var configured = configuration
            .GetSection(ReverseProxyOptions.SectionName)
            .Get<ReverseProxyOptions>() ?? new ReverseProxyOptions();

        services.Configure<ReverseProxyOptions>(
            configuration.GetSection(ReverseProxyOptions.SectionName));

        if (!configured.Enabled)
        {
            return configured;
        }

        if (configured.ForwardLimit != 1)
        {
            throw new InvalidOperationException(
                "ReverseProxy:ForwardLimit must be exactly 1 for the Azure App Service topology.");
        }

        if (configured.KnownNetworks.Length == 0)
        {
            throw new InvalidOperationException(
                "ReverseProxy:KnownNetworks must contain the trusted App Service proxy networks when forwarding is enabled.");
        }

        var networks = configured.KnownNetworks.Select(ParseNetwork).ToArray();
        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.ForwardLimit = configured.ForwardLimit;
            options.RequireHeaderSymmetry = true;
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
            foreach (var network in networks)
            {
                options.KnownIPNetworks.Add(network);
            }
        });

        return configured;
    }

    private static System.Net.IPNetwork ParseNetwork(string value)
    {
        if (!System.Net.IPNetwork.TryParse(value, out var network))
        {
            throw new InvalidOperationException(
                $"ReverseProxy:KnownNetworks contains an invalid CIDR network: '{value}'.");
        }

        return network;
    }
}
