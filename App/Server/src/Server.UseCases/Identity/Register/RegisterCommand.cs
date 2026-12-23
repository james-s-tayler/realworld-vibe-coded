using Destructurama.Attributed;
using MediatR;
using Server.SharedKernel.MediatR;

namespace Server.UseCases.Identity.Register;

public class RegisterCommand : ICommand<Unit>, IPreTenantCommand
{
  public required string Email { get; init; }

  [NotLogged]
  public required string Password { get; init; }
}
