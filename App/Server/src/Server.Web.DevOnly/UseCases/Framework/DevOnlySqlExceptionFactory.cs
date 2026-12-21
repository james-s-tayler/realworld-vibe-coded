using System.Reflection;
using Microsoft.Data.SqlClient;

namespace Server.Web.DevOnly.UseCases.Framework;

/// <summary>
/// Builds a real SqlException with a selected provider error number without
/// requiring a live database failure. DevOnly scenarios use this to exercise
/// the same transient and non-transient classification paths as production.
/// </summary>
internal static class DevOnlySqlExceptionFactory
{
  public static SqlException Create(int number, string message)
  {
    var exceptionConstructor = typeof(SqlException)
        .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
        .Single(c =>
        {
          var ps = c.GetParameters();
          return ps.Length == 4
                 && ps[0].ParameterType == typeof(string)
                 && ps[1].ParameterType.Name == "SqlErrorCollection"
                 && ps[2].ParameterType == typeof(Exception)
                 && ps[3].ParameterType == typeof(Guid);
        });

    var errorConstructor = typeof(SqlError)
        .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
        .Single(c =>
        {
          var ps = c.GetParameters();
          return ps.Length == 9
                 && ps[0].ParameterType == typeof(int)
                 && ps[7].ParameterType == typeof(int)
                 && ps[8].ParameterType == typeof(Exception);
        });

    var error = errorConstructor.Invoke(new object?[]
    {
      number, (byte)0, (byte)0, "devonly-server", message, "devonly-procedure", 1, 0, null,
    });

    var collectionParameter = exceptionConstructor.GetParameters()[1];
    var collection = Activator.CreateInstance(collectionParameter.ParameterType, nonPublic: true)!;
    var add = collectionParameter.ParameterType
        .GetMethod("Add", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
    add.Invoke(collection, new object?[] { error });

    return (SqlException)exceptionConstructor.Invoke(new object?[] { message, collection, null, Guid.Empty });
  }
}
