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

  /// <summary>
  /// The environment variable under which the PROVISIONING side declares the
  /// functional tests' OWN SQL Server instance: the exact endpoint
  /// (host,port) of the dev-dependencies container published for this
  /// worktree. Nuke's TestServer target sets it from the same worktree port
  /// offset that builds the connection string — the declaration and the
  /// candidate derive from one source, but the reset verifies the CANDIDATE
  /// against the DECLARATION rather than authorizing the candidate alone.
  /// Round-6 §4: an authorized database name plus loopback locality is not
  /// instance identity — the counterexample is the tests' server on
  /// localhost:14330 versus an unrelated server on localhost:1433 holding a
  /// database named Conduit. Keep in sync with Nuke's
  /// Constants.FunctionalTestsSqlEndpointVariable.
  /// </summary>
  internal const string AuthorizedSqlEndpointVariable = "FUNCTIONAL_TESTS_SQL_ENDPOINT";

  /// <summary>The functional tests' own database — the dev/test database on the
  /// local SQL Server that <see cref="ApiFixture"/> resets before every run.</summary>
  private const string FixtureDatabaseName = "Conduit";

  /// <summary>The prefix of the scratch databases the regression tests create and
  /// drop (<c>ConduitResetTest*</c>, <c>ConduitResetMissing*</c>).</summary>
  private const string ScratchDatabasePrefix = "ConduitReset";

  // A restrictive grammar makes malformed identifiers unrepresentable before
  // they reach SQL. The suffix is deliberately limited to the test resource
  // families used by this fixture; quotes, brackets and other SQL syntax
  // characters cannot escape their intended identifier context.
  private static readonly System.Text.RegularExpressions.Regex ScratchDatabaseName =
    new(
      @"^ConduitReset(?:Test|Missing)[A-Za-z0-9_]{1,64}$",
      System.Text.RegularExpressions.RegexOptions.IgnoreCase |
      System.Text.RegularExpressions.RegexOptions.CultureInvariant);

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
  /// the ownership declaration is the PAIR (name, server). Round-6 §4
  /// completes the pair's server side: the server is identified by the
  /// provisioning side's DECLARED endpoint (<see cref="IsAuthorizedDisposableEndpoint"/>),
  /// not by loopback locality alone.
  /// </remarks>
  internal static bool IsAuthorizedDisposableDatabase(string databaseName) =>
    databaseName.Equals(FixtureDatabaseName, StringComparison.OrdinalIgnoreCase) ||
    ScratchDatabaseName.IsMatch(databaseName);

  /// <summary>
  /// Resolves the provisioning side's ownership declaration: the declared
  /// endpoint of the tests' own SQL instance. Null when no declaration
  /// exists — the reset fail-closes on it (a direct <c>dotnet test</c> or IDE
  /// run without the Nuke target gets a loud refusal instead of a silent
  /// locality-based authorization; round-6 §4).
  /// </summary>
  internal static string? ResolveAuthorizedSqlEndpoint()
  {
    var value = Environment.GetEnvironmentVariable(AuthorizedSqlEndpointVariable);
    return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
  }

  /// <summary>
  /// Whether the connection string's server IS the declared test instance:
  /// both data sources normalize to the same (host, port) identity, and the
  /// declaration itself names a loopback host (the provisioned container — a
  /// non-loopback declaration is a misconfiguration and authorizes nothing).
  /// Round-6 §4: the declared endpoint is the instance identity the
  /// provisioning side states; the reset verifies the resource that will
  /// actually receive the destructive operation against it, fail-closed on a
  /// missing, stale or mismatched declaration.
  /// </summary>
  /// <remarks>
  /// The earlier locality layer (<see cref="IsAuthorizedDisposableServer"/>)
  /// is kept as a second boundary: the candidate must ALSO be loopback, so a
  /// mis-declared remote endpoint cannot authorize a remote drop by matching
  /// itself. A <c>tcp:</c> prefix in the data source still does not match
  /// (the host parses as <c>tcp:localhost</c>) — secondary parsing surface,
  /// deliberately not broadened (round-6 §4: establish ownership before
  /// widening syntax).
  /// </remarks>
  internal static bool IsAuthorizedDisposableEndpoint(string connectionString, string? authorizedEndpoint)
  {
    if (authorizedEndpoint is null)
    {
      return false;
    }

    var candidate = ParseEndpointIdentity(new SqlConnectionStringBuilder(connectionString).DataSource);
    var declared = ParseEndpointIdentity(authorizedEndpoint);
    if (candidate is null || declared is null)
    {
      return false;
    }

    if (!AuthorizedDisposableHosts.Contains(declared.Value.Host, StringComparer.OrdinalIgnoreCase))
    {
      return false;
    }

    return candidate.Value.Host.Equals(declared.Value.Host, StringComparison.OrdinalIgnoreCase)
        && candidate.Value.Port == declared.Value.Port;
  }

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
  /// drop is mechanically restricted to the tests' OWN resources (round-5 §5,
  /// round-6 §4): the connection string's server must BE the provisioning side's
  /// DECLARED test instance (<see cref="ResolveAuthorizedSqlEndpoint"/> — the
  /// endpoint of the dev-dependencies container published for this worktree;
  /// fail-closed when the declaration is missing, stale or mismatched) AND the
  /// database must be an authorized disposable test database
  /// (<see cref="IsAuthorizedDisposableDatabase"/>). Anything else — a remote
  /// server, an unrelated loopback server, a shared database, a production
  /// database — is rejected before anything is connected, so the destructive
  /// DROP can never silently reach a resource the tests do not own.
  /// </summary>
  /// <exception cref="InvalidOperationException">No ownership declaration, the
  /// server is not the declared test instance (or not loopback), or the named
  /// database is not an authorized disposable test database.</exception>
  internal static Task ResetAsync(string connectionString) =>
    ResetAsync(connectionString, ResolveAuthorizedSqlEndpoint());

  /// <summary>
  /// The declaration-explicit overload: <paramref name="authorizedEndpoint"/>
  /// is the ownership declaration exactly as given — null means "no
  /// declaration" and fail-closes (the negative-control surface: a test drives
  /// the missing-ownership world without mutating the process environment).
  /// </summary>
  internal static async Task ResetAsync(string connectionString, string? authorizedEndpoint)
  {
    var builder = new SqlConnectionStringBuilder(connectionString);
    var databaseName = builder.InitialCatalog;
    if (string.IsNullOrWhiteSpace(databaseName))
    {
      return;
    }

    // Round-6 §4 — the ownership declaration, fail-closed. Locality plus an
    // authorized name is not instance identity: the counterexample is the
    // tests' server on localhost:14330 versus an unrelated server on
    // localhost:1433 holding a database named Conduit — both loopback, only
    // one of them the tests'.
    if (authorizedEndpoint is null)
    {
      throw new InvalidOperationException(
        $"Refusing to drop '{databaseName}' on '{builder.DataSource}': no ownership declaration — " +
        $"the provisioning side must declare the tests' own SQL instance via " +
        $"{AuthorizedSqlEndpointVariable} (the endpoint of the dev-dependencies container " +
        "published for this worktree). A direct test run without the declaration gets this " +
        "refusal instead of a silent locality-based authorization.");
    }

    if (!IsAuthorizedDisposableServer(connectionString))
    {
      throw new InvalidOperationException(
        $"Refusing to drop '{databaseName}' on '{builder.DataSource}': the functional tests' " +
        "destructive reset reaches only their OWN server (loopback — the dev dependency " +
        "container). A remote server names a resource the tests do not own, even when the " +
        "database name is authorized — correct the connection string before resetting.");
    }

    if (!IsAuthorizedDisposableEndpoint(connectionString, authorizedEndpoint))
    {
      throw new InvalidOperationException(
        $"Refusing to drop '{databaseName}' on '{builder.DataSource}': the tests' declared SQL " +
        $"instance is '{authorizedEndpoint}' — the connection string names a different server " +
        "or port (a stale or mismatched ownership declaration), or the declaration itself is " +
        "not loopback. An authorized database name on an unauthorized loopback server is not " +
        "the tests' resource (round-6 §4) — correct the declaration or the connection string " +
        "before resetting.");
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
    command.CommandText = """
      IF DB_ID(@databaseName) IS NOT NULL
      BEGIN
        DECLARE @sql nvarchar(max) =
          N'ALTER DATABASE ' + QUOTENAME(@databaseName) +
          N' SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE ' +
          QUOTENAME(@databaseName) + N';';
        EXEC(@sql);
      END
      """;
    command.Parameters.AddWithValue("@databaseName", databaseName);

    await command.ExecuteNonQueryAsync();
  }

  /// <summary>
  /// Normalizes a SQL Server data source to its (host, port) identity: the
  /// host trimmed, unbracketed and compared case-insensitively; the explicit
  /// TCP port when present, otherwise SQL Server's default port 1433 (what a
  /// portless data source names). A NAMED INSTANCE (<c>host\instance</c>)
  /// carries no TCP port identity and normalizes to null — the provisioned
  /// resource is a default-instance container, so a named-instance data source
  /// never matches the declared endpoint. An unparseable port normalizes to
  /// null as well (fail-closed).
  /// </summary>
  private static (string Host, int Port)? ParseEndpointIdentity(string dataSource)
  {
    var trimmed = dataSource.Trim();
    if (trimmed.Length == 0)
    {
      return null;
    }

    // A named instance is a different identity surface: never the container.
    if (trimmed.Contains('\\'))
    {
      return null;
    }

    var separator = trimmed.IndexOf(',');
    var host = (separator >= 0 ? trimmed[..separator] : trimmed).Trim().Trim('[', ']');
    if (host.Length == 0)
    {
      return null;
    }

    if (separator < 0)
    {
      // No explicit port: SQL Server's default instance listens on 1433.
      return (host, 1433);
    }

    if (!int.TryParse(trimmed[(separator + 1)..].Trim(), out var port) || port is < 0 or > 65535)
    {
      return null;
    }

    return (host, port);
  }
}
