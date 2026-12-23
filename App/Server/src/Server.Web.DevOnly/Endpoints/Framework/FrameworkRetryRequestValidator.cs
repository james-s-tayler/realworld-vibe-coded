using Microsoft.Extensions.Localization;
using Server.SharedKernel.Resources;

namespace Server.Web.DevOnly.Endpoints.Framework;

/// <summary>
/// Validates the DevOnly retry marker and the closed set of controlled
/// failure scenarios, so an invalid scenario cannot silently become a pass.
/// </summary>
public class FrameworkRetryRequestValidator : Validator<FrameworkRetryRequest>
{
  public FrameworkRetryRequestValidator(IStringLocalizer<SharedResource> localizer)
  {
    RuleFor(x => x.Marker)
      .NotEmpty()
      .WithMessage(x => localizer[SharedResource.Keys.FrameworkMarkerRequired])
      .MaximumLength(50)
      .WithMessage(x => localizer[SharedResource.Keys.FrameworkMarkerTooLong]);

    RuleFor(x => x.Scenario)
      .Must(scenario => scenario is null or "transient-once" or "transient-always"
          or "deterministic-once" or "sql-deadlock-once" or "sql-unrelated-once"
          or "cancel-after-transient" or "wrapped-transient-once" or "wrapped-deterministic-once"
          or "concurrent-duplicate" or "commit-ack-lost-once" or "non-idempotent-ack-lost-once")
      .WithMessage("Unsupported DevOnly retry scenario.");
  }
}
