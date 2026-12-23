using Microsoft.Extensions.Localization;
using Server.SharedKernel.Resources;

namespace Server.Web.DevOnly.Endpoints.Framework;

/// <summary>
/// Validates the framework verification marker: present, and bounded so a
/// malformed scenario run fails loudly instead of producing an oversized
/// username.
/// </summary>
public class FrameworkMarkerRequestValidator : Validator<FrameworkMarkerRequest>
{
  public FrameworkMarkerRequestValidator(IStringLocalizer<SharedResource> localizer)
  {
    RuleFor(x => x.Marker)
      .NotEmpty()
      .WithMessage(x => localizer[SharedResource.Keys.FrameworkMarkerRequired])
      .MaximumLength(50)
      .WithMessage(x => localizer[SharedResource.Keys.FrameworkMarkerTooLong]);
  }
}
