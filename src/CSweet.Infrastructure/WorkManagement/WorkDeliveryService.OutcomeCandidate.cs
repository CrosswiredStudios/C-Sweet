using CSweet.Domain.WorkManagement;

namespace CSweet.Infrastructure.WorkManagement;

public interface IOutcomeCandidateCheck
{
    Task CheckAsync(WorkDeliveryPlan plan, WorkDeliveryExecution execution, CancellationToken ct);
}

public sealed partial class WorkDeliveryService : IOutcomeCandidateCheck
{
    Task IOutcomeCandidateCheck.CheckAsync(WorkDeliveryPlan plan, WorkDeliveryExecution execution, CancellationToken ct) =>
        RequireCandidateCurrentAsync(plan, execution, ct, recoverPromotion: false);
}
