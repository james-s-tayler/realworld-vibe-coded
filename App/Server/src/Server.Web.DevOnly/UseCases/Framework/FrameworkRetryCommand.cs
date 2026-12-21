namespace Server.Web.DevOnly.UseCases.Framework;

/// <summary>
/// DevOnly scenario: each attempt flushes a mutation before a controlled
/// failure, allowing the execution strategy and transaction protocol to be
/// observed independently.
/// </summary>
/// <param name="Marker">Unique token for this scenario run.</param>
/// <param name="Scenario">Controlled failure class: transient-once,
/// transient-always, deterministic-once, sql-deadlock-once, sql-unrelated-once,
/// cancel-after-transient, wrapped-transient-once, or wrapped-deterministic-once.</param>
public record FrameworkRetryCommand(string Marker, string Scenario) : Server.SharedKernel.MediatR.ICommand<string>;
