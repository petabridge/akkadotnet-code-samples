using Akka.Actor;
using Akka.Hosting;
using Akka.Hosting.TestKit;
using Akka.Persistence.Hosting;
using Akka.Reminders;
using Akka.Reminders.Sharding;
using Akka.TestKit;
using SqlSharding.Host.Actors;
using SqlSharding.Shared;
using SqlSharding.Shared.Commands;
using SqlSharding.Shared.Events;
using SqlSharding.Shared.Queries;
using Xunit;

namespace SqlSharding.Tests;

/// <summary>
/// Exercises the backorder reminder in <see cref="ProductTotalsActor"/> with Akka.Reminders' local mode:
/// in-memory reminder storage, and a resolver that delivers reminders straight to the entity instead of
/// through a real shard region. No cluster or SQL Server is needed.
/// </summary>
public class ProductBackorderReminderTests : TestKit
{
    private const string EntityId = "product-bar";
    private static readonly TimeSpan BackorderCheckDelay = TimeSpan.FromSeconds(2);

    private readonly TestShardRegionResolver _resolver = new();
    private TestProbe? _sender;
    private IActorRef? _product;

    protected override void ConfigureAkka(AkkaConfigurationBuilder builder, IServiceProvider provider)
    {
        builder
            .WithInMemoryJournal()
            .WithInMemorySnapshotStore()
            .WithLocalReminders(reminders => reminders
                .WithInMemoryStorage()
                .WithResolver(_ => _resolver)
                .WithSettings(new ReminderSettings
                {
                    // Don't deliver reminders early, so the restock test can cancel before the due time.
                    MaxSlippage = TimeSpan.FromMilliseconds(100)
                }))
            .WithActors((system, _, _) =>
            {
                _sender = CreateTestProbe();
                _product = system.ActorOf(
                    Props.Create(() => new ProductTotalsActor(EntityId, BackorderCheckDelay)), "product");

                // Stands in for the "products" shard region.
                _resolver.RegisterShardRegion(ProductTotalsActor.ShardRegionName, _product);
            });
    }

    [Fact]
    public async Task Product_still_sold_out_when_the_reminder_fires_is_escalated()
    {
        await CreateProductAsync(initialQuantity: 2);
        await PurchaseAsync(quantity: 2); // sells out and schedules the backorder check

        // Selling out raised one NoSupply warning. When the reminder fires, the product is still
        // sold out, so it stores a second warning: the escalation.
        await AwaitAssertAsync(async () =>
        {
            var state = await FetchStateAsync();
            Assert.Equal(2, state.Warnings.Count);
            Assert.All(state.Warnings, w => Assert.Equal(ProductWarningReason.NoSupply, w.Reason));
        }, TimeSpan.FromSeconds(10));

        // The entity acked the reminder, so it's no longer active.
        await AwaitAssertAsync(async () =>
        {
            var reminders = await Sys.ReminderClient()
                .CreateClient(ProductTotalsActor.ShardRegionName, EntityId)
                .ListRemindersAsync();
            Assert.Empty(reminders.Reminders);
        }, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Restocking_a_sold_out_product_cancels_the_reminder()
    {
        var client = Sys.ReminderClient().CreateClient(ProductTotalsActor.ShardRegionName, EntityId);

        await CreateProductAsync(initialQuantity: 1);
        await PurchaseAsync(quantity: 1);

        await AwaitAssertAsync(async () =>
            Assert.Single((await client.ListRemindersAsync()).Reminders), TimeSpan.FromSeconds(5));

        _product.Tell(new SupplyProduct(EntityId, 5), _sender!.Ref);
        Assert.True(_sender.ExpectMsg<ProductCommandResponse>(TimeSpan.FromSeconds(5)).Success);

        await AwaitAssertAsync(async () =>
            Assert.Empty((await client.ListRemindersAsync()).Reminders), TimeSpan.FromSeconds(5));

        // Wait past the original due time: there must be no escalation, only the warning from selling out.
        await Task.Delay(BackorderCheckDelay + TimeSpan.FromSeconds(1));
        var state = await FetchStateAsync();
        Assert.Single(state.Warnings);
        Assert.Equal(5, state.Totals.RemainingInventory);
    }

    private async Task CreateProductAsync(int initialQuantity)
    {
        _product.Tell(new CreateProduct(EntityId, "Bar", 5.00m, initialQuantity, ["tag-b"]), _sender!.Ref);
        var response = await _sender.ExpectMsgAsync<ProductCommandResponse>(TimeSpan.FromSeconds(5));
        Assert.True(response.Success);
    }

    private async Task PurchaseAsync(int quantity)
    {
        var order = new ProductOrder(Guid.NewGuid().ToString(), EntityId, quantity, DateTime.UtcNow);
        _product.Tell(new PurchaseProduct(order), _sender!.Ref);
        var response = await _sender.ExpectMsgAsync<ProductCommandResponse>(TimeSpan.FromSeconds(5));
        Assert.True(response.Success);
    }

    private async Task<ProductState> FetchStateAsync()
    {
        var result = await _product.Ask<FetchResult>(new FetchProduct(EntityId), TimeSpan.FromSeconds(5));
        return result.State;
    }
}
