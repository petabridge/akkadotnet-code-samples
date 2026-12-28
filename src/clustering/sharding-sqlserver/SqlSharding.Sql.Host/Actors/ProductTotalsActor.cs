using Akka.Actor;
using Akka.Cluster.Sharding;
using Akka.Event;
using Akka.Persistence;
using Akka.Reminders;
using SqlSharding.Shared;
using SqlSharding.Shared.Commands;
using SqlSharding.Shared.Events;
using SqlSharding.Shared.Queries;
using SqlSharding.Shared.Reminders;

namespace SqlSharding.Host.Actors;

/// <summary>
/// Manages the state for a given product.
/// </summary>
public sealed class ProductTotalsActor : ReceivePersistentActor
{
    public static Props GetProps(string persistenceId)
    {
        return Props.Create(() => new ProductTotalsActor(persistenceId, null));
    }

    /// <summary>
    /// Used to help differentiate what type of entity this is inside Akka.Persistence's database
    /// </summary>
    public const string TotalsEntityNameConstant = "totals";

    /// <summary>
    /// The shard region these entities run in. Akka.Reminders delivers reminders through it.
    /// </summary>
    public const string ShardRegionName = "products";

    /// <summary>
    /// How long a product can stay sold out before we escalate. It is short so you can watch it happen
    /// when you run the sample; a real system would wait hours or days.
    /// </summary>
    public static readonly TimeSpan DefaultBackorderCheckDelay = TimeSpan.FromMinutes(1);

    private static readonly ReminderKey BackorderCheckKey = new("backorder-check");

    private readonly ILoggingAdapter _log = Context.GetLogger();
    private readonly string _entityId;
    private readonly TimeSpan _backorderCheckDelay;
    private IReminderClient? _reminders;

    public override string PersistenceId { get; }
    // <ProductStateUsage>
    public ProductState State { get; set; }

    public ProductTotalsActor(string persistenceId, TimeSpan? backorderCheckDelay = null)
    {
        _entityId = persistenceId;
        _backorderCheckDelay = backorderCheckDelay ?? DefaultBackorderCheckDelay;
        PersistenceId = $"{TotalsEntityNameConstant}-" + persistenceId;
        State = new ProductState();

        Recover<SnapshotOffer>(offer =>
        {
            if (offer.Snapshot is ProductState state)
            {
                State = state;
            }
        });

        // rest of message processing
        // </ProductStateUsage>

        Recover<IProductEvent>(productEvent =>
        {
            State = State.ProcessEvent(productEvent);
        });

        Command<IProductCommand>(cmd =>
        {
            var response = State.ProcessCommand(cmd);
            var sentResponse = false;
            var wasInStock = State.Totals.RemainingInventory > 0;

            var sender = Sender;

            if (response.ResponseEvents.Any())
            {
                PersistAll(response.ResponseEvents, productEvent =>
                {
                    _log.Info("Processed: {0}", productEvent);

                    if (productEvent is ProductInventoryWarningEvent warning)
                    {
                        _log.Warning(warning.ToString());
                    }
                    State = State.ProcessEvent(productEvent);
                    UpdateBackorderCheck(cmd, productEvent, wasInStock);

                    if (!sentResponse) // otherwise we'll generate a response-per-event
                    {
                        sentResponse = true;
                        sender.Tell(response);
                    }

                    if(LastSequenceNr % 10 == 0)
                        SaveSnapshot(State);
                });
            }
            else
            {
                Sender.Tell(response);
            }
        });

        // <BackorderReminder>
        // Delivered by Akka.Reminders when the backorder check is due, even if this entity (or the
        // whole cluster) restarted after the reminder was scheduled.
        Command<ReminderEnvelope<CheckBackorder>>(envelope =>
        {
            // Escalating a product that is still sold out has to happen even when the reminder arrives
            // late (after a restart or an outage), so we deliberately don't skip it when
            // envelope.Deadline has expired. Skipping on an expired deadline is only right for
            // perishable work, such as a notification nobody needs an hour later.
            var dueTime = envelope.DueTimeUtc.UtcDateTime;

            // Delivery is at-least-once, so the same occurrence can arrive twice. The due time
            // identifies the occurrence: if we already stored an escalation for it, just ack again.
            var alreadyEscalated = State.Warnings.Any(w => w.Timestamp == dueTime);

            // The product may also have been restocked while the reminder was in flight.
            var restocked = State.Totals.RemainingInventory > 0;

            if (alreadyEscalated || restocked)
            {
                AckBackorderCheck(envelope);
                return;
            }

            var escalation = new ProductInventoryWarningEvent(State.ProductId, ProductWarningReason.NoSupply,
                dueTime,
                $"Product [Id={State.Data.ProductId}, Name={State.Data.ProductName}] is still on backorder. [{State.Totals.RemainingInventory}] available inventory. Escalating to purchasing.");

            Persist(escalation, productEvent =>
            {
                _log.Warning(productEvent.ToString());
                State = State.ProcessEvent(productEvent);

                // Ack only after the escalation is stored. If we crash before this point, the
                // reminder is redelivered after its ack timeout and we try again.
                AckBackorderCheck(envelope);

                if (LastSequenceNr % 10 == 0)
                    SaveSnapshot(State);
            });
        });

        Command<ReminderProtocol.ReminderScheduled>(scheduled =>
        {
            if (scheduled.ResponseCode == ReminderScheduleResponseCode.Success)
            {
                _log.Info("Backorder check for [{0}] scheduled for {1}", _entityId, scheduled.When);
                return;
            }

            // An error or timeout means acceptance is unknown: the reminder may or may not have been
            // stored. Scheduling the same key again replaces the earlier one, so a retry is safe.
            _log.Warning("Could not confirm the backorder check for [{0}]: {1}", _entityId, scheduled.Message);
        });

        Command<ReminderProtocol.RemindersCancelled>(cancelled =>
        {
            _log.Info("Backorder check for [{0}] cancelled: {1}", _entityId, cancelled.ResponseCode);
        });

        Command<ReminderProtocol.ReminderAckResponse>(ack =>
        {
            // NotFound means the occurrence was already completed or replaced, so the ack is a harmless no-op.
            if (ack.ResponseCode is not (ReminderAckResponseCode.Success or ReminderAckResponseCode.NotFound))
            {
                // The scheduler redelivers the reminder after its ack timeout; the handler above is idempotent.
                _log.Warning("Ack for backorder check [{0}] failed: {1}", _entityId, ack.Message);
            }
        });
        // </BackorderReminder>

        Command<SaveSnapshotSuccess>(success =>
        {

        });

        Command<FetchProduct>(fetch =>
        {
            Sender.Tell(new FetchResult(State));

            if (State.IsEmpty)
            {
                // we don't exist, so don't let `remember-entities` keep us alive
                Context.Parent.Tell(new Passivate(PoisonPill.Instance));
            }
        });
    }

    // Created on first use, because the client needs WithReminders() (or WithLocalReminders() in tests)
    // to have been configured on the ActorSystem.
    private IReminderClient Reminders =>
        _reminders ??= Context.System.ReminderClient().CreateClient(ShardRegionName, _entityId);

    private void UpdateBackorderCheck(IProductCommand cmd, IProductEvent productEvent, bool wasInStock)
    {
        switch (productEvent)
        {
            // This purchase just sold the product out: check back later to see whether it was restocked.
            case ProductInventoryWarningEvent { Reason: ProductWarningReason.NoSupply } when wasInStock:
                Reminders.ScheduleSingleReminderAsync(
                        BackorderCheckKey,
                        DateTimeOffset.UtcNow + _backorderCheckDelay,
                        new CheckBackorder(_entityId))
                    .PipeTo(Self);
                break;

            // A supply delivery put a sold-out product back in stock: the check is no longer needed.
            case ProductInventoryChanged { Reason: InventoryChangeReason.SupplyIncrease }
                when cmd is SupplyProduct && !wasInStock && State.Totals.RemainingInventory > 0:
                Reminders.CancelReminderAsync(BackorderCheckKey).PipeTo(Self);
                break;
        }
    }

    private void AckBackorderCheck(ReminderEnvelope envelope)
    {
        Reminders.AckAsync(envelope).PipeTo(Self);
    }
}
