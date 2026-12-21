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
    FunctionalTestDatabase.IsAuthorizedDisposableDatabase("ConduitResetProduction").ShouldBeFalse();
    FunctionalTestDatabase.IsAuthorizedDisposableDatabase("ConduitResetTest' ]; DROP DATABASE Conduit; --").ShouldBeFalse();
    FunctionalTestDatabase.IsAuthorizedDisposableDatabase("ConduitResetTest]").ShouldBeFalse();
  }

  [Fact]
  public async Task ResetAsync_RejectsQuotedScratchNameWithoutDroppingSibling()
  {
    // A name with the authorized prefix but an unescaped quote must be refused
    // before SQL executes. The sibling is a real disposable resource and must
    // survive the refused reset.
    var siblingName = $"ConduitResetTest{Guid.NewGuid():N}";
    var candidateName = $"ConduitResetTest'{Guid.NewGuid():N}";
    await CreateDatabaseAsync(siblingName);
    try
    {
      var connectionString = BuildConnectionString(candidateName);
      var declaredEndpoint = new SqlConnectionStringBuilder(connectionString).DataSource;
      await Should.ThrowAsync<InvalidOperationException>(
        () => FunctionalTestDatabase.ResetAsync(connectionString, declaredEndpoint));

      (await DatabaseExistsAsync(siblingName)).ShouldBeTrue();
    }
    finally
    {
      await FunctionalTestDatabase.ResetAsync(BuildConnectionString(siblingName));
    }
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
  public async Task ResetAsync_RejectsAnAuthorizedNameOnAnUnrelatedLoopbackServer()
  {
    // Negative control (round-6 §4 — the prompt's counterexample): the tests'
    // server on localhost:14330 versus an UNRELATED server on
    // localhost:1433 holding a database named Conduit. Both are loopback, so
    // the round-5 locality boundary accepted both; the DECLARED endpoint is
    // the instance identity — the declaration names the tests' own instance
    // (a port different from the candidate's), so the candidate server is not
    // the tests' resource and the reset is refused even though name AND host
    // are authorized. Regression: against the locality-only predicate this
    // reset proceeded and the DROP would have reached the unrelated server's
    // database.
    var databaseName = $"ConduitResetTest{Guid.NewGuid():N}";
    var connectionString = BuildConnectionString(databaseName);
    await CreateDatabaseAsync(databaseName);

    var unrelatedLoopbackDeclaration = $"localhost,{UnrelatedLoopbackPort()}";

    await Should.ThrowAsync<InvalidOperationException>(
      () => FunctionalTestDatabase.ResetAsync(connectionString, unrelatedLoopbackDeclaration));

    (await DatabaseExistsAsync(databaseName)).ShouldBeTrue();
  }

  [Fact]
  public async Task ResetAsync_WhenOwnershipDeclarationIsMissing_IsRejected()
  {
    // Negative control (round-6 §4 — fail-closed): no ownership declaration
    // means no destructive reset, even when the connection string is the
    // fixture's own. A direct test run without the provisioning side's
    // declaration gets this refusal instead of a silent locality-based
    // authorization.
    var connectionString = BuildConnectionString($"ConduitResetMissing{Guid.NewGuid():N}");

    await Should.ThrowAsync<InvalidOperationException>(
      () => FunctionalTestDatabase.ResetAsync(connectionString, authorizedEndpoint: null));
  }

  [Fact]
  public async Task ResetAsync_WhenDeclarationIsNonLoopback_IsRejected()
  {
    // Negative control (round-6 §4): the declaration itself is the instance
    // identity the provisioning side states — a non-loopback declaration is a
    // misconfiguration and authorizes nothing, even when the candidate would
    // match it.
    var databaseName = $"ConduitResetTest{Guid.NewGuid():N}";
    var connectionString = BuildConnectionString(databaseName);
    await CreateDatabaseAsync(databaseName);

    await Should.ThrowAsync<InvalidOperationException>(
      () => FunctionalTestDatabase.ResetAsync(connectionString, "sqlserver-prod.internal,1433"));

    (await DatabaseExistsAsync(databaseName)).ShouldBeTrue();
  }

  [Fact]
  public async Task ResetAsync_WithMatchingDeclaration_DropsTheOwnedDatabase()
  {
    // Positive control (round-6 §4): the intended test-owned resource IS
    // accepted — the declaration equals the candidate's endpoint (the
    // provisioning side's own declaration for this worktree), the authorized
    // scratch database is dropped. Legitimate reset operations continue
    // working through the declaration boundary.
    var databaseName = $"ConduitResetTest{Guid.NewGuid():N}";
    var connectionString = BuildConnectionString(databaseName);
    await CreateDatabaseAsync(databaseName);

    var declaredEndpoint = new SqlConnectionStringBuilder(connectionString).DataSource;

    await FunctionalTestDatabase.ResetAsync(connectionString, declaredEndpoint);

    (await DatabaseExistsAsync(databaseName)).ShouldBeFalse();
  }

  [Fact]
  public void IsAuthorizedDisposableEndpoint_IdentifiesTheDeclaredInstance()
  {
    // The endpoint identity normalizes host (trim, unbracket, case-fold) and
    // port (explicit, else SQL Server's default 1433).
    FunctionalTestDatabase
      .IsAuthorizedDisposableEndpoint("Server=localhost,1433;Database=Conduit;", "localhost,1433")
      .ShouldBeTrue();
    FunctionalTestDatabase
      .IsAuthorizedDisposableEndpoint("Server=LOCALHOST,1433;Database=Conduit;", "localhost,1433")
      .ShouldBeTrue();
    FunctionalTestDatabase
      .IsAuthorizedDisposableEndpoint("Server=[::1],1433;Database=Conduit;", "::1,1433")
      .ShouldBeTrue();

    // A portless data source names SQL Server's default instance (1433).
    FunctionalTestDatabase
      .IsAuthorizedDisposableEndpoint("Server=localhost;Database=Conduit;", "localhost,1433")
      .ShouldBeTrue();

    // A different port is a different instance — the prompt's counterexample
    // (the tests' server on 14330 vs an unrelated server on 1433).
    FunctionalTestDatabase
      .IsAuthorizedDisposableEndpoint("Server=localhost,1433;Database=Conduit;", "localhost,14330")
      .ShouldBeFalse();

    // A named instance carries no TCP port identity; a malformed port or a
    // missing declaration never matches.
    FunctionalTestDatabase
      .IsAuthorizedDisposableEndpoint("Server=localhost\\SQLEXPRESS;Database=Conduit;", "localhost,1433")
      .ShouldBeFalse();
    FunctionalTestDatabase
      .IsAuthorizedDisposableEndpoint("Server=localhost,abc;Database=Conduit;", "localhost,1433")
      .ShouldBeFalse();
    FunctionalTestDatabase
      .IsAuthorizedDisposableEndpoint("Server=localhost,1433;Database=Conduit;", authorizedEndpoint: null)
      .ShouldBeFalse();

    // The declaration must itself be loopback (a mis-declared remote endpoint
    // cannot authorize a remote drop by matching itself).
    FunctionalTestDatabase
      .IsAuthorizedDisposableEndpoint("Server=sqlserver-prod.internal,1433;Database=Conduit;", "sqlserver-prod.internal,1433")
      .ShouldBeFalse();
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

  /// <summary>A loopback port DIFFERENT from the candidate connection
  /// string's — the unrelated server of round-6 §4's counterexample, derived
  /// from the actual candidate port so the test holds on every worktree
  /// offset.</summary>
  private static int UnrelatedLoopbackPort()
  {
    var candidatePort = new SqlConnectionStringBuilder(FunctionalTestDatabase.ResolveConnectionString()).DataSource;
    var comma = candidatePort.IndexOf(',');
    var port = comma >= 0 ? int.Parse(candidatePort[(comma + 1)..]) : 1433;
    return port == 1433 ? 14330 : 1433;
  }
}
