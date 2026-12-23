using Finbuckle.MultiTenant.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Server.Infrastructure.Data;
using Server.SharedKernel.DomainEvents;

namespace Server.UnitTests.Infrastructure;

public class RetryConfigurationTests
{
  [Fact]
  public void ResilientSqlServerConfigurationRetriesTransientFailure()
  {
    var builder = new DbContextOptionsBuilder<RetryGuardDbContext>();
    builder.UseResilientSqlServer("Server=localhost;Database=RetryGuard;Trusted_Connection=True;TrustServerCertificate=True");
    using var context = new RetryGuardDbContext(builder.Options);

    var strategy = GetRetryingStrategy(context);
    var attempts = 0;
    var result = strategy.Execute(() =>
    {
      attempts++;
      if (attempts == 1)
      {
        throw new TimeoutException("transient test failure");
      }

      return 42;
    });

    result.ShouldBe(42);
    attempts.ShouldBe(2);

    var deterministicAttempts = 0;
    Should.Throw<InvalidOperationException>(() => strategy.Execute<int>(() =>
    {
      deterministicAttempts++;
      throw new InvalidOperationException("deterministic test failure");
    }));
    deterministicAttempts.ShouldBe(1);
  }

  [Fact]
  public void ProductionRegistrationUsesResilientExecutionStrategy()
  {
    var services = new ServiceCollection();
    services.AddLogging();
    services.AddSingleton(Substitute.For<IMultiTenantContextAccessor>());
    services.AddSingleton(Substitute.For<IDomainEventDispatcher>());
    services.AddApplicationDbContext("Server=localhost;Database=RetryGuard;Trusted_Connection=True;TrustServerCertificate=True");
    using var provider = services.BuildServiceProvider();
    using var scope = provider.CreateScope();
    var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();

    GetRetryingStrategy(context);

    var commandStrategy = new CommandAttemptExecutionStrategy(context);
    commandStrategy.RetriesOnFailure.ShouldBeFalse();
    commandStrategy.MaxRetryCount.ShouldBe(0);

    var root = FindRepoRoot();
    var app = File.ReadAllText(Path.Combine(root, "App", "Server", "src", "Server.Infrastructure", "Data", "AppDbContextExtensions.cs"));
    var infrastructure = File.ReadAllText(Path.Combine(root, "App", "Server", "src", "Server.Infrastructure", "InfrastructureServiceExtensions.cs"));
    app.ShouldContain("UseResilientSqlServer");
    infrastructure.ShouldContain("UseResilientSqlServer");
    (app + infrastructure).ShouldContain("EnableRetryOnFailure");
  }

  [Fact]
  public void PlainSqlServerConfigurationIsTheRetryDisabledControl()
  {
    var builder = new DbContextOptionsBuilder<RetryGuardDbContext>();
    builder.UseSqlServer("Server=localhost;Database=RetryGuard;Trusted_Connection=True;TrustServerCertificate=True");
    using var context = new RetryGuardDbContext(builder.Options);

    context.Database.CreateExecutionStrategy().ShouldNotBeOfType<SqlServerRetryingExecutionStrategy>();
  }

  private static SqlServerRetryingExecutionStrategy GetRetryingStrategy(DbContext context)
  {
    var strategy = context.Database.CreateExecutionStrategy();
    strategy.ShouldBeOfType<SqlServerRetryingExecutionStrategy>();
    var retryingStrategy = (SqlServerRetryingExecutionStrategy)strategy;
    retryingStrategy.MaxRetryCount.ShouldBe(1);
    return retryingStrategy;
  }

  private static string FindRepoRoot()
  {
    var directory = new DirectoryInfo(AppContext.BaseDirectory);
    while (directory is not null)
    {
      if (File.Exists(Path.Combine(directory.FullName, "formal", "verification", "obligations.json")))
      {
        return directory.FullName;
      }

      directory = directory.Parent;
    }

    throw new InvalidOperationException("could not locate the repository root");
  }

  private sealed class RetryGuardDbContext(DbContextOptions<RetryGuardDbContext> options) : DbContext(options);
}
