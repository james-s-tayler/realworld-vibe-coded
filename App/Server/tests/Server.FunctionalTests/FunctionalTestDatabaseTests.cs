using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Server.Infrastructure.Data;

namespace Server.FunctionalTests;

/// <summary>
/// Regression tests for the functional-test database reset (see <see cref="FunctionalTestDatabase"/>).
/// Without the reset, a dev database carrying another branch's migration lineage makes
/// the app's startup migration fail with "There is already an object named ...".
/// </summary>
public class FunctionalTestDatabaseTests : AppTestBase
{
  public FunctionalTestDatabaseTests(ApiFixture apiFixture, ITestOutputHelper output) : base(apiFixture, output)
  {
  }

  [Fact]
  public async Task ResetAsync_DropsDatabaseCarryingForeignMigrationState()
  {
    var databaseName = $"ConduitResetTest{Guid.NewGuid():N}";
    var connectionString = BuildConnectionString(databaseName);

    // Arrange: a database left behind by a different migration lineage — a stray
    // table plus a history row this branch's migration set does not know.
    await CreateDatabaseAsync(databaseName);
    await using (var connection = new SqlConnection(connectionString))
    {
      await connection.OpenAsync(TestContext.Current.CancellationToken);
      var command = connection.CreateCommand();
      command.CommandText = """
        CREATE TABLE StrayTable (Id int NOT NULL PRIMARY KEY);
        CREATE TABLE __EFMigrationsHistory (
          MigrationId nvarchar(150) NOT NULL PRIMARY KEY,
          ProductVersion nvarchar(32) NOT NULL);
        INSERT INTO __EFMigrationsHistory (MigrationId, ProductVersion)
          VALUES ('29990101000000_ForeignLineage', '10.0.1');
        """;
      await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    // Act
    await FunctionalTestDatabase.ResetAsync(connectionString);

    // Assert: the database (and its foreign state) is gone.
    (await DatabaseExistsAsync(databaseName)).ShouldBeFalse();
  }

  [Fact]
  public async Task ResetAsync_WhenDatabaseDoesNotExist_IsNoOp()
  {
    var databaseName = $"ConduitResetMissing{Guid.NewGuid():N}";

    await FunctionalTestDatabase.ResetAsync(BuildConnectionString(databaseName));

    (await DatabaseExistsAsync(databaseName)).ShouldBeFalse();
  }

  [Fact]
  public void IsAuthorizedDisposableDatabase_AcceptsOnlyTheTestsOwnDatabases()
  {
    // The fixture's own database and the scratch databases the tests create are
    // authorized (the fixture's name is case-insensitive, as SQL Server is).
    FunctionalTestDatabase.IsAuthorizedDisposableDatabase("Conduit").ShouldBeTrue();
    FunctionalTestDatabase.IsAuthorizedDisposableDatabase("conduit").ShouldBeTrue();
    FunctionalTestDatabase.IsAuthorizedDisposableDatabase("ConduitResetTest123").ShouldBeTrue();
    FunctionalTestDatabase.IsAuthorizedDisposableDatabase("ConduitResetMissing456").ShouldBeTrue();

    // Anything else — a shared or production database under a related name — is not.
    FunctionalTestDatabase.IsAuthorizedDisposableDatabase("ConduitProduction").ShouldBeFalse();
    FunctionalTestDatabase.IsAuthorizedDisposableDatabase("ConduitReporting").ShouldBeFalse();
    FunctionalTestDatabase.IsAuthorizedDisposableDatabase("SomeSharedDb").ShouldBeFalse();
  }

  [Fact]
  public async Task ResetAsync_RejectsADatabaseTheTestsDoNotOwn()
  {
    // Negative control: an unsafe configuration — a connection string pointing at a
    // database outside the authorized disposable set — must be rejected, and the
    // database must survive the refused reset.
    var databaseName = $"ConduitProduction{Guid.NewGuid():N}";
    var connectionString = BuildConnectionString(databaseName);
    await CreateDatabaseAsync(databaseName);

    await Should.ThrowAsync<InvalidOperationException>(
      () => FunctionalTestDatabase.ResetAsync(connectionString));

    (await DatabaseExistsAsync(databaseName)).ShouldBeTrue();
  }

  [Fact]
  public void IsAuthorizedDisposableServer_AcceptsOnlyLoopbackHosts()
  {
    // The tests' server is the dev dependency container, published on the
    // loopback interface (the Nuke TestServer target's connection string:
    // Server=localhost,{offset}).
    FunctionalTestDatabase.IsAuthorizedDisposableServer("Server=localhost,1433;Database=Conduit;").ShouldBeTrue();
    FunctionalTestDatabase.IsAuthorizedDisposableServer("Server=127.0.0.1,1433;Database=Conduit;").ShouldBeTrue();
    FunctionalTestDatabase.IsAuthorizedDisposableServer("Server=[::1],1433;Database=Conduit;").ShouldBeTrue();
    FunctionalTestDatabase.IsAuthorizedDisposableServer("Server=localhost;Database=Conduit;").ShouldBeTrue();

    // A remote server names a machine the tests do not own — and the local
    // default instance is whatever the developer happens to run (round-5 §5:
    // the name predicate is not the ownership declaration; the server's
    // identity is).
    FunctionalTestDatabase.IsAuthorizedDisposableServer("Server=sqlserver-prod.internal,1433;Database=Conduit;").ShouldBeFalse();
    FunctionalTestDatabase.IsAuthorizedDisposableServer("Server=.\\SQLEXPRESS;Database=Conduit;").ShouldBeFalse();
    FunctionalTestDatabase.IsAuthorizedDisposableServer("Server=(local);Database=Conduit;").ShouldBeFalse();
  }

  [Fact]
  public async Task ResetAsync_RejectsAnAuthorizedNameOnAnUnauthorizedServer()
  {
    // Negative control (round-5 §5): the authorized NAME on an unauthorized
    // SERVER is insufficient — the destructive DROP must never reach a server
    // the tests do not own, even when the database name is authorized.
    // Regression: against the name-only predicate this reset proceeded and
    // the DROP would have reached the remote server's database.
    var databaseName = $"ConduitResetTest{Guid.NewGuid():N}";
    var connectionString = new SqlConnectionStringBuilder(BuildConnectionString(databaseName))
    {
      DataSource = "sqlserver-prod.internal,1433",
    }.ConnectionString;

    await Should.ThrowAsync<InvalidOperationException>(
      () => FunctionalTestDatabase.ResetAsync(connectionString));
  }

  [Fact]
  public void FixtureInitialisation_AppliesEveryMigrationAndLeavesNoForeignHistory()
  {
    using var scope = Fixture.Services.CreateScope();
    var appContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    var tenantStoreContext = scope.ServiceProvider.GetRequiredService<TenantStoreDbContext>();

    // Both contexts share one database and one __EFMigrationsHistory table, so the
    // applied set is the union of both contexts' migrations.
    var applied = appContext.Database.GetAppliedMigrations();
    var expected = appContext.Database.GetMigrations()
      .Concat(tenantStoreContext.Database.GetMigrations())
      .ToList();

    // Every migration is applied, and no foreign lineage rows (or partial batches)
    // remain — the reset plus startup migration produced an exactly-clean database.
    applied.Count().ShouldBe(expected.Count);
    expected.All(applied.Contains).ShouldBeTrue();
  }

  private static string BuildConnectionString(string databaseName) =>
    new SqlConnectionStringBuilder(FunctionalTestDatabase.ResolveConnectionString())
    {
      InitialCatalog = databaseName,
    }.ConnectionString;

  private static async Task CreateDatabaseAsync(string databaseName)
  {
    var masterConnectionString = new SqlConnectionStringBuilder(BuildConnectionString(databaseName))
    {
      InitialCatalog = "master",
    }.ConnectionString;

    await using var connection = new SqlConnection(masterConnectionString);
    await connection.OpenAsync();

    var command = connection.CreateCommand();
    command.CommandText = $"CREATE DATABASE [{databaseName}];";
    await command.ExecuteNonQueryAsync();
  }

  private static async Task<bool> DatabaseExistsAsync(string databaseName)
  {
    var masterConnectionString = new SqlConnectionStringBuilder(BuildConnectionString(databaseName))
    {
      InitialCatalog = "master",
    }.ConnectionString;

    await using var connection = new SqlConnection(masterConnectionString);
    await connection.OpenAsync();

    var command = connection.CreateCommand();
    command.CommandText = "SELECT COUNT(*) FROM sys.databases WHERE name = @name;";
    command.Parameters.AddWithValue("@name", databaseName);

    var count = (int)(await command.ExecuteScalarAsync())!;
    return count > 0;
  }
}
