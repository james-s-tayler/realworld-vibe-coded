namespace Server.Infrastructure.Data;

public static class AppDbContextExtensions
{
  public static void AddApplicationDbContext(this IServiceCollection services, string connectionString) =>
    services.AddDbContext<AppDbContext>(options =>
         options.UseResilientSqlServer(connectionString));

  public static DbContextOptionsBuilder UseResilientSqlServer(
      this DbContextOptionsBuilder options, string connectionString) =>

    // One retry after the initial attempt gives the bounded two-attempt
    // contract modeled in Transaction.cfg (MaxAttempts = 2).
    options.UseSqlServer(connectionString, sqlServer => sqlServer.EnableRetryOnFailure(maxRetryCount: 1));
}
