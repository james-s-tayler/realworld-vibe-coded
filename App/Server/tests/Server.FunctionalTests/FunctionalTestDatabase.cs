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
  /// <remarks>
  /// The name predicate is NECESSARY but not SUFFICIENT (round-5 §5): an
  /// authorized name on an unauthorized server is not disposable either —
  /// the ownership declaration is the PAIR (name, server), enforced by
  /// <see cref="IsAuthorizedDisposableServer"/> at the reset boundary.
  /// </remarks>
  internal static bool IsAuthorizedDisposableDatabase(string databaseName) =>
    databaseName.Equals(FixtureDatabaseName, StringComparison.OrdinalIgnoreCase) ||
    databaseName.StartsWith(ScratchDatabasePrefix, StringComparison.OrdinalIgnoreCase);

  /// <summary>
  /// The hosts that identify the functional tests' OWN SQL Server: the
  /// loopback interface — the dev dependency container's published port
  /// (Task/LocalDev/docker-compose.dev-deps.yml's sqlserver service, exposed
  /// per worktree offset; the Nuke TestServer target sets
  /// <c>Server=localhost,{offset}</c>). A remote host names a server the
  /// tests do not own: the destructive DROP must never reach it, even when
  /// the database NAME is authorized — the name predicate is not the
  /// ownership declaration; the server's identity is (round-5 §5). The local
  /// default instance (<c>.</c>, <c>(local)</c>) is NOT included: the tests'
  /// server is the container, and a machine default instance is whatever the
  /// developer happens to run.
  /// </summary>
  private static readonly string[] AuthorizedDisposableHosts = ["localhost", "127.0.0.1", "::1"];

  /// <summary>
  /// Whether the connection string's SERVER is an authorized disposable test
  /// server (a loopback host — the dev dependency container). The
  /// destructive reset's ownership declaration is the pair: an authorized
  /// database name on an authorized server (round-5 §5 — the name predicate
  /// alone would silently reach a shared or production server under an
  /// authorized name).
  /// </summary>
  internal static bool IsAuthorizedDisposableServer(string connectionString)
  {
    var builder = new SqlConnectionStringBuilder(connectionString);
    var dataSource = builder.DataSource;
    if (string.IsNullOrWhiteSpace(dataSource))
    {
      return false;
    }

    // The host portion: before the first ',' (port) or '\' (named instance);
    // bracketed IPv6 hosts ("[::1]") are unbracketed for comparison.
    var separator = dataSource.IndexOfAny([',', '\\']);
    var host = (separator >= 0 ? dataSource[..separator] : dataSource).Trim().Trim('[', ']');

    return AuthorizedDisposableHosts.Contains(host, StringComparer.OrdinalIgnoreCase);
  }

  /// <summary>
  /// Drops the database named in the connection string (if it exists), kicking any
  /// stray connections. The app's startup migration recreates it from scratch. The
  /// drop is mechanically restricted to the tests' OWN resources (round-5 §5):
  /// the SERVER must be an authorized disposable test server
  /// (<see cref="IsAuthorizedDisposableServer"/> — loopback, the dev dependency
  /// container) AND the database an authorized disposable test database
  /// (<see cref="IsAuthorizedDisposableDatabase"/>). A connection string pointing
  /// at a remote server or any other database is rejected before anything is
  /// connected, so the destructive DROP can never silently reach a resource the
  /// tests do not own.
  /// </summary>
  /// <exception cref="InvalidOperationException">The server is not an authorized
  /// disposable test server, or the named database is not an authorized
  /// disposable test database.</exception>
  internal static async Task ResetAsync(string connectionString)
  {
    var builder = new SqlConnectionStringBuilder(connectionString);
    var databaseName = builder.InitialCatalog;
    if (string.IsNullOrWhiteSpace(databaseName))
    {
      return;
    }

    if (!IsAuthorizedDisposableServer(connectionString))
    {
      throw new InvalidOperationException(
        $"Refusing to drop '{databaseName}' on '{builder.DataSource}': the functional tests' " +
        "destructive reset reaches only their OWN server (loopback — the dev dependency " +
        "container). A remote server names a resource the tests do not own, even when the " +
        "database name is authorized — correct the connection string before resetting.");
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
