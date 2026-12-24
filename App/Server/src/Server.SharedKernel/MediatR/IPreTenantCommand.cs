namespace Server.SharedKernel.MediatR;

/// <summary>
/// Marks a command that creates its own tenant and therefore has no ambient
/// tenant when the pipeline admits it. Other commands require tenant-bound identity.
/// </summary>
public interface IPreTenantCommand
{
}
