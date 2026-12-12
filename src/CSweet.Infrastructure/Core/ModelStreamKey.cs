using CSweet.Domain.Setup;

namespace CSweet.Infrastructure.Core;

public sealed record ModelStreamKey(Guid RunId, Guid? OrganizationId, Guid? EmployeeId, Guid? InstallationId,
    Guid? AttemptId, Guid? WorkItemId)
{
    public static ModelStreamKey From(AgentRunLog run) => new(run.Id, run.OrganizationId, run.EmployeeId,
        run.AgentInstallationId, run.AgentWorkAttemptId, run.WorkItemId);
    public const string Purpose = "CSweet.ModelInspection.v1";
}
public sealed record ModelStreamGrant(ModelStreamKey Key, Guid SessionId);
