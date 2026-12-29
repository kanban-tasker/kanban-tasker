using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Client;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddKanbanApiClient(this IServiceCollection services, Action<ApiClientOptions> configure)
    {
        services.Configure(configure);
        services.TryAddTokenProvider();
        services.AddTransient<ApiTimeoutHandler>();
        services.AddTransient<AuthHeaderHandler>();
        services.AddHttpClient<KanbanApiClient>((serviceProvider, client) =>
        {
            var options = serviceProvider.GetRequiredService<IOptions<ApiClientOptions>>().Value;
            client.BaseAddress = new Uri(options.BaseUrl.TrimEnd('/') + "/");
            client.Timeout = Timeout.InfiniteTimeSpan;
        })
            .AddHttpMessageHandler<AuthHeaderHandler>()
            .AddHttpMessageHandler<ApiTimeoutHandler>();
        return services;
    }

    private static IServiceCollection TryAddTokenProvider(this IServiceCollection services)
    {
        if (!services.Any(service => service.ServiceType == typeof(IApiAccessTokenProvider)))
        {
            services.AddSingleton<IApiAccessTokenProvider, NoOpApiAccessTokenProvider>();
        }

        return services;
    }
}
