namespace SqlSharding.Shared.Reminders;

/// <summary>
/// Payload of the durable reminder a product schedules when it sells out. When the reminder fires,
/// the product checks whether it has been restocked and escalates if it hasn't.
/// </summary>
/// <remarks>
/// Akka.Reminders stores this payload in SQL Server until it is due, using Akka.NET serialization,
/// so it is bound to the app's Protobuf serializer like every other <see cref="ISqlShardingProtocolMember"/>.
/// </remarks>
public sealed record CheckBackorder(string ProductId) : IWithProductId;
