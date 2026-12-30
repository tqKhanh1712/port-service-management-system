namespace PortFlow.Identity.Api;

/// <summary>Hook for modules that must persist security evidence when authorization returns 403.</summary>
public interface IAuthorizationDenialRecorder
{
    Task RecordDeniedAsync(Guid? actorId, string actorName, string method, string path, string? correlationId,
        IReadOnlyList<string> failedPermissions, CancellationToken ct);
}
