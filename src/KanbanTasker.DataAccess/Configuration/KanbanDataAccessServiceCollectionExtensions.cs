using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace KanbanTasker.DataAccess.Configuration;

public static class KanbanDataAccessServiceCollectionExtensions
{
    public static IServiceCollection AddKanbanDbContextFactory(
        this IServiceCollection services,
        Action<KanbanDataAccessOptions> configure)
    {
        var options = new KanbanDataAccessOptions();
        configure(options);

        if (string.IsNullOrWhiteSpace(options.ConnectionString))
        {
            throw new InvalidOperationException("A Kanban Tasker database connection string is required.");
        }

        options.ConnectionString = options.Budget.Apply(options.Provider, options.ConnectionString);
        services.AddSingleton(options);
        if (options.Provider == KanbanDatabaseProvider.Postgres)
        {
            services.AddSingleton(_ => CreatePostgresDataSource(options.ConnectionString));
        }

        services.AddDbContextFactory<KanbanDbContext>((provider, builder) =>
        {
            builder.AddInterceptors(provider.GetServices<Microsoft.EntityFrameworkCore.Diagnostics.DbConnectionInterceptor>());
            builder.AddInterceptors(new Diagnostics.DatabaseConnectionTimingInterceptor());

            switch (options.Provider)
            {
                case KanbanDatabaseProvider.SqlServer:
                    builder.UseSqlServer(options.ConnectionString, sql =>
                    {
                        if (options.Budget.CommandTimeoutSeconds is { } timeout) sql.CommandTimeout(timeout);
                        if (!string.IsNullOrWhiteSpace(options.MigrationsAssembly))
                        {
                            sql.MigrationsAssembly(options.MigrationsAssembly);
                        }
                    });
                    break;
                case KanbanDatabaseProvider.Postgres:
                    builder.UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>(), npgsql =>
                    {
                        if (options.Budget.CommandTimeoutSeconds is { } timeout) npgsql.CommandTimeout(timeout);
                        if (!string.IsNullOrWhiteSpace(options.MigrationsAssembly))
                        {
                            npgsql.MigrationsAssembly(options.MigrationsAssembly);
                        }
                    });
                    break;
                default:
                    builder.UseSqlite(options.ConnectionString, sqlite =>
                    {
                        if (options.Budget.CommandTimeoutSeconds is { } timeout) sqlite.CommandTimeout(timeout);
                        if (!string.IsNullOrWhiteSpace(options.MigrationsAssembly))
                        {
                            sqlite.MigrationsAssembly(options.MigrationsAssembly);
                        }
                    });
                    break;
            }
        });

        return services;
    }

    private static NpgsqlDataSource CreatePostgresDataSource(string connectionString)
    {
        var builder = new NpgsqlDataSourceBuilder(connectionString) { Name = "KanbanPostgres" };
        builder.ConfigureTracing(tracing => tracing
            .ConfigureCommandSpanNameProvider(_ => "postgresql.command")
            .ConfigureCommandFilter(_ => HasSafeParentActivity())
            .ConfigureBatchFilter(_ => HasSafeParentActivity())
            .ConfigureCopyOperationFilter(_ => HasSafeParentActivity())
            .EnableFirstResponseEvent(false)
            .EnablePhysicalOpenTracing(false));
        return builder.Build();
    }

    private static bool HasSafeParentActivity()
    {
        var parent = System.Diagnostics.Activity.Current;
        return parent is not null &&
               !parent.Source.Name.StartsWith("Npgsql", StringComparison.OrdinalIgnoreCase);
    }
}
