using CSweet.Agent.SDK;
using CSweet.WorkManagement.Contracts;

namespace CSweet.GameRoleWorkflow.Tests;

// Script the personal board clock so ordinary scheduled wakes run immediately in the test.
// Strict scenarios fail on any retry. Saved live journeys can follow bounded agent-scheduled wakes.
internal sealed class FreshTeamPlanningQueue(Guid owner, Guid? existingBoard = null, string ownerName = "Gabriel")
{
    private readonly Guid board = existingBoard ?? Guid.NewGuid();
    private readonly Dictionary<Guid, PersonalTodoItem> cards = [];
    private readonly Dictionary<Guid, Guid> claims = [];
    public Func<DeferPersonalTodoItemRequest, PersonalTodoItem, Task<PersonalTodoItem>>? OnDefer { get; set; }
    public bool AllowBlock { get; set; }
    public bool FollowAutomaticRetries { get; set; }
    private readonly Dictionary<Guid, int> retries = [];
    public Func<PersonalTodoItem, bool>? Claimable { get; set; }
    public string? BlockReason => cards.Values.FirstOrDefault(c => c.Status == PersonalTodoStatuses.Blocked)?.BlockReason;
    public void Track(PersonalTodoItem item) => cards[item.Id] = item;
    public PersonalTodoItem Get(Guid id) => cards[id];
    public PersonalTodoAvailableEvent? NextUnblockedWake(Func<PersonalTodoItem, bool> matches)
    {
        bool Eligible(PersonalTodoItem card) => matches(card) &&
            (card.Status == PersonalTodoStatuses.Ready ||
             card.Status == PersonalTodoStatuses.Running && card.Wait is { Dependency: null });
        return cards.Values.Any(Eligible) ? NextWake(Eligible) : null;
    }

    public PersonalTodoItem Add(AddPersonalTodoItemRequest request)
    {
        var prior = cards.Values.SingleOrDefault(c => c.CorrelationId == request.CorrelationId);
        if (prior is not null) return prior;
        var now = DateTimeOffset.UtcNow;
        var card = new PersonalTodoItem(Guid.NewGuid(), board, owner, owner, ownerName, request.Title,
            request.Description ?? "", PersonalTodoStatuses.Ready, request.Priority, cards.Count, 1, null, null, null, [], null, null, now, now)
            { CorrelationId = request.CorrelationId, WorkContext = request.WorkContext };
        return cards[card.Id] = card;
    }

    public PersonalTodoAvailableEvent NextWake(Func<PersonalTodoItem, bool>? inScope = null)
    {
        var scheduled = cards.Values.Where(c => inScope?.Invoke(c) != false);
        var ready = scheduled.FirstOrDefault(c => c.Status == PersonalTodoStatuses.Ready);
        if (ready is null)
        {
            // A dependency's review time cannot wake it or suppress another card's timer.
            var due = scheduled.Where(c => c.Status == PersonalTodoStatuses.Running && c.Wait is { Dependency: null })
                .MinBy(c => c.Wait!.NextReviewAt)
                ?? throw new InvalidOperationException("No ready or timed planning work. Waiting on " +
                    string.Join(", ", scheduled.Select(c => c.Wait?.Dependency).Where(d => d != null)));
            ready = cards[due.Id] = due with { Status = PersonalTodoStatuses.Ready, Wait = null, Revision = due.Revision + 1 };
        }
        return new(owner, board, ready.Id);
    }

    public void ConnectScheduling(AgentTestRuntime runtime)
    {
        runtime.RegisterCapability<ReorderPersonalTodoItemRequest, PersonalTodoItem>(PersonalTodoCapabilities.Reorder, (request, _) =>
        {
            var item = cards[request.ItemId];
            Assert.Equal(request.ExpectedRevision, item.Revision);
            var rank = request.BeforeItemId is Guid before ? cards[before].Rank - 1 : cards.Values.Max(c => c.Rank) + 1;
            return Task.FromResult(cards[item.Id] = item with { Rank = rank, Revision = item.Revision + 1 });
        });
        runtime.RegisterCapability<RequeuePersonalTodoItemRequest, PersonalTodoItem>(PersonalTodoCapabilities.Requeue, (request, _) =>
        {
            var item = cards[request.ItemId];
            Assert.Equal(request.ExpectedRevision, item.Revision);
            Assert.False(claims.ContainsKey(item.Id));
            // PersonalTodoService.RequeueAsync preserves the reporting manager's repeated-failure stop.
            if (item.Status == PersonalTodoStatuses.Blocked &&
                item.BlockReason?.StartsWith("Repeated issue:", StringComparison.Ordinal) == true)
                return Task.FromResult(item);
            if (item.Status != PersonalTodoStatuses.Blocked || !request.ReconcileOnly) Assert.NotNull(item.Wait);
            return Task.FromResult(cards[item.Id] = item with { Status = PersonalTodoStatuses.Ready, Wait = null, BlockReason = null,
                Revision = item.Revision + 1 });
        });
    }

    public string Describe() => string.Join("\n", cards.Values.Select(c => $"{c.Title}: {c.Wait?.Reason ?? c.Status}"));
    public void Connect(AgentTestRuntime runtime, Guid employee)
    {
        runtime.RegisterCapability<object, PersonalTodoDirectory>(PersonalTodoCapabilities.Read, (_, _) =>
            Task.FromResult(new PersonalTodoDirectory([new(board, owner, ownerName, null, null, 1, cards.Values.ToArray())], employee)));
        if (employee != owner) return;
        runtime.RegisterCapability<AddPersonalTodoItemRequest, PersonalTodoItem>(PersonalTodoCapabilities.Add, (r, _) => Task.FromResult(Add(r)));
        runtime.RegisterCapability<ClaimPersonalTodoItemRequest, PersonalTodoClaim>(PersonalTodoCapabilities.Claim, (r, _) =>
        {
            var card = cards.Values.FirstOrDefault(c => c.Status == PersonalTodoStatuses.Ready &&
                Claimable?.Invoke(c) != false && (!r.ItemId.HasValue || c.Id == r.ItemId));
            if (card is null) return Task.FromResult(new PersonalTodoClaim(null));
            claims.Add(card.Id, r.EventId);
            return Task.FromResult(new PersonalTodoClaim(cards[card.Id] = card with { Status = PersonalTodoStatuses.Running, Revision = card.Revision + 1 }));
        });
        runtime.RegisterCapability<UpdatePersonalTodoItemRequest, PersonalTodoItem>(PersonalTodoCapabilities.Update, (r, _) => {
            var card = cards[r.ItemId];
            Assert.Equal(card.Revision, r.ExpectedRevision);
            return Task.FromResult(cards[r.ItemId] = card with { WorkContext = r.WorkContext, Revision = card.Revision + 1 });
        });
        runtime.RegisterCapability<CompletePersonalTodoItemRequest, PersonalTodoItem>(PersonalTodoCapabilities.Complete, (r, _) =>
            Task.FromResult(cards[r.ItemId] = Finish(r.ItemId, r.EventId, r.ExpectedRevision) with { Status = PersonalTodoStatuses.Completed, ResultSummary = r.Summary }));
        runtime.RegisterCapability<DeferPersonalTodoItemRequest, PersonalTodoItem>(PersonalTodoCapabilities.Defer, async (r, _) =>
        {
            if (r.Reason.StartsWith("Retrying automatically", StringComparison.Ordinal))
            {
                Assert.True(FollowAutomaticRetries && retries.GetValueOrDefault(r.ItemId) < 5, r.Reason);
                retries[r.ItemId] = retries.GetValueOrDefault(r.ItemId) + 1;
                Console.WriteLine($"Scheduled wake for {r.ItemId} at {r.NextReviewAt:O} {r.Reason}");
            }
            var deferred = Finish(r.ItemId, r.EventId, r.ExpectedRevision) with {
                Status = PersonalTodoStatuses.Running, Wait = new(r.NextReviewAt, r.Reason, r.WaitingOnOrganizationUserId) { Dependency = r.Dependency } };
            return cards[r.ItemId] = OnDefer is null ? deferred : await OnDefer(r, deferred);
        });
        runtime.RegisterCapability<BlockPersonalTodoItemRequest, PersonalTodoItem>(PersonalTodoCapabilities.Block, (r, _) =>
        {
            if (!AllowBlock) throw new InvalidOperationException("Unexpected blocked planning card: " + r.Reason);
            return Task.FromResult(cards[r.ItemId] = Finish(r.ItemId, r.EventId, r.ExpectedRevision)
                with { Status = PersonalTodoStatuses.Blocked, BlockReason = r.Reason });
        });
    }

    private PersonalTodoItem Finish(Guid id, Guid delivery, long revision)
    {
        Assert.Equal(delivery, claims[id]); claims.Remove(id);
        var card = cards[id];
        Assert.Equal(revision, card.Revision);
        return card with { Revision = revision + 1 };
    }
}
