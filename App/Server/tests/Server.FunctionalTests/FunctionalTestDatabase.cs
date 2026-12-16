using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace Server.FunctionalTests;

/// <summary>
/// Database lifecycle helper for the functional-test fixture.
/// </summary>
/// <remarks>
/// The dev SQL Server database is shared and mutable: <c>__EFMigrationsHistory</c>
/// accumulates rows from every run and branch that touches it, and branches carry
/// divergent migration sets (different migration IDs for the same logical changes).
/// A startup <c>MigrateAsync</c> then re-creates objects that already exist and
/// fails with "There is already an object named ...". The fixture therefore drops
/// the configured database before the app starts, so the startup migration always
/// runs against a clean slate — the same precondition CI gets from a fresh SQL
/// Server container and the Postman targets get from the <c>DbResetForce</c> step.
/// </remarks>
internal static class FunctionalTestDatabase
{
  /// <summary>
  /// Resolves the connection string the functional-test app will use, mirroring the
  /// app's own resolution order: appsettings.json, appsettings.Testing.json, then
  /// environment variables (the Nuke TestServer target sets
  /// <c>ConnectionStrings__DefaultConnection</c>).
  /// </summary>
  internal static string ResolveConnectionString()
  {
    var configuration = new ConfigurationBuilder()
      .SetBasePath(AppContext.BaseDirectory)
      .AddJsonFile("appsettings.json", optional: true)
      .AddJsonFile("appsettings.Testing.json", optional: true)
      .AddEnvironmentVariables()
      .Build();

    return configuration.GetConnectionString("DefaultConnection")
      ?? throw new InvalidOperationException(
        "No 'ConnectionStrings:DefaultConnection' configured for the functional tests.");
  }

  /// <summary>The functional tests' own database — the dev/test database on the
  /// local SQL Server that <see cref="ApiFixture"/> resets before every run.</summary>
  private const string FixtureDatabaseName = "Conduit";

  /// <summary>The prefix of the scratch databases the regression tests create and
  /// drop (<c>ConduitResetTest*</c>, <c>ConduitResetMissing*</c>).</summary>
  private const string ScratchDatabasePrefix = "ConduitReset";

  /// <summary>
  /// Whether a database name is an explicitly authorized disposable test database.
  /// The functional tests own exactly two kinds of database: the fixture's own
  /// (<see cref="FixtureDatabaseName"/>) and the scratch databases they create
  /// (<see cref="ScratchDatabasePrefix"/>*). Everything else — a shared database
  /// under another name, a production database — is not disposable by the tests.
  /// </summary>
  internal static bool IsAuthorizedDisposableDatabase(string databaseName) =>
    databaseName.Equals(FixtureDatabaseName, StringComparison.OrdinalIgnoreCase) ||
    databaseName.StartsWith(ScratchDatabasePrefix, StringComparison.OrdinalIgnoreCase);

  /// <summary>
  /// Drops the database named in the connection string (if it exists), kicking any
  /// stray connections. The app's startup migration recreates it from scratch. The
  /// drop is mechanically restricted to authorized disposable test databases (see
  /// <see cref="IsAuthorizedDisposableDatabase"/>): a connection string pointing at
  /// any other database is rejected before anything is connected, so the destructive
  /// DROP can never silently reach a database the tests do not own.
  /// </summary>
  /// <exception cref="InvalidOperationException">The named database is not an
  /// authorized disposable test database.</exception>
  internal static async Task ResetAsync(string connectionString)
  {
    var builder = new SqlConnectionStringBuilder(connectionString);
    var databaseName = builder.InitialCatalog;
    if (string.IsNullOrWhiteSpace(databaseName))
    {
      return;
    }

    if (!IsAuthorizedDisposableDatabase(databaseName))
    {
      throw new InvalidOperationException(
        $"Refusing to drop '{databaseName}': the functional tests reset only authorized " +
        $"disposable test databases ('{FixtureDatabaseName}' or '{ScratchDatabasePrefix}*'). " +
        "The connection string points at a database the tests do not own — correct it " +
        "before resetting, or the destructive DROP would reach beyond the test fixture.");
    }

    builder.InitialCatalog = "master";

    await using var connection = new SqlConnection(builder.ConnectionString);
    await connection.OpenAsync();

    var command = connection.CreateCommand();
    command.CommandText = $"""
      IF DB_ID('{databaseName}') IS NOT NULL
      BEGIN
        ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
        DROP DATABASE [{databaseName}];
      END
      """;

    await command.ExecuteNonQueryAsync();
  }
}
