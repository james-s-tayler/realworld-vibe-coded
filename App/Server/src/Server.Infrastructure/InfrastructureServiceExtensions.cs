using Audit.Core;
using Audit.EntityFramework;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Hosting;
using Server.Infrastructure.Authentication;
using Server.Infrastructure.Data;
using Server.Infrastructure.Data.Interceptors;
using Server.Infrastructure.Data.Queries;
using Server.Infrastructure.Identity;
using Server.Infrastructure.Services;
using Server.SharedKernel.Identity;
using Server.SharedKernel.Interfaces;
using Server.SharedKernel.Persistence;
using Server.UseCases.Interfaces;


namespace Server.Infrastructure;

public static class InfrastructureServiceExtensions
{
  /// <summary>Registers the command-execution services shared by production and verification workloads.</summary>
  public static IServiceCollection AddCommandExecutionServices(this IServiceCollection services)
  {
    services.AddHttpContextAccessor();
    return services
      .AddScoped<IUnitOfWork, UnitOfWork>()
      .AddScoped<CommandExecutionAttemptContext>()
      .AddScoped<IAuditScopeFactory, CommandExecutionAuditScopeFactory>()
      .AddScoped<CommandRetryCoordinator>()
      .AddScoped<ICommandRetryCoordinator, CommandRetryCoordinatorAdapter>()
      .AddScoped<ICommandExecutionContextFactory, CommandExecutionContextFactory>()
      .AddScoped<IUserContext, UserContext>();
  }

  public static IServiceCollection AddInfrastructureServices(
    this IServiceCollection services,
    WebApplicationBuilder builder,
    ILogger logger)
  {
    string? connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
    Guard.Against.Null(connectionString);

    string? tenantStoreConnectionString = builder.Configuration.GetConnectionString("TenantStoreConnection") ?? connectionString;

    // Register the interceptor
    services.AddSingleton<ITimeProvider, UtcNowTimeProvider>();
    services.AddSingleton<AuditableEntityInterceptor>();

    // Register TenantStoreDbContext (separate database for tenant information)
    services.AddDbContext<TenantStoreDbContext>(options =>
    {
      options.UseResilientSqlServer(tenantStoreConnectionString);

      if (builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing"))
      {
        options.EnableSensitiveDataLogging();
        options.EnableDetailedErrors();
      }
    });

    services.AddDbContext<AppDbContext>((serviceProvider, options) =>
    {
      options.UseResilientSqlServer(connectionString);
      options.AddInterceptors(
        serviceProvider.GetRequiredService<AuditableEntityInterceptor>(),
        new AuditSaveChangesInterceptor());

      if (builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing"))
      {
        options.EnableSensitiveDataLogging();
        options.EnableDetailedErrors();
      }
    });

    // Register repositories for both contexts
    services.AddScoped(typeof(IRepository<>), typeof(EfRepository<>))
           .AddScoped(typeof(IReadRepository<>), typeof(EfRepository<>))
           .AddScoped(typeof(IRepository<Server.Core.TenantInfoAggregate.TenantInfo>), typeof(TenantStoreRepository<Server.Core.TenantInfoAggregate.TenantInfo>))
           .AddScoped(typeof(IReadRepository<Server.Core.TenantInfoAggregate.TenantInfo>), typeof(TenantStoreRepository<Server.Core.TenantInfoAggregate.TenantInfo>))
           .AddCommandExecutionServices()
           .AddScoped<IPasswordHasher, BcryptPasswordHasher>()
           .AddScoped<IUserEmailChecker, UserEmailChecker>()
           .AddScoped<IQueryApplicationUsers, ApplicationUsersQuery>();


    logger.LogInformation("{Project} services registered", "Infrastructure");

    return services;
  }
}
