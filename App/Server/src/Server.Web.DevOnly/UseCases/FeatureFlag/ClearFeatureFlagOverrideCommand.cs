using Server.Web.DevOnly.Endpoints.FeatureFlag;

namespace Server.Web.DevOnly.UseCases.FeatureFlag;

#pragma warning disable SRV015 // DevOnly test endpoint
public record ClearFeatureFlagOverrideCommand(string FeatureName) : Server.SharedKernel.MediatR.ICommand<CheckFeatureFlagResponse>, Server.SharedKernel.MediatR.IPreTenantCommand;
#pragma warning restore SRV015
