using System.Text;
using Akka.Hosting;
using Akka.Hosting.TestKit;
using Akka.Serialization;
using ClusterClientSample.Shared;
using ClusterClientSample.Shared.Serialization;
using Xunit;

namespace ClusterClientSample.Tests;

public class SampleMessageSerializerTests : TestKit
{
    protected override void ConfigureAkka(AkkaConfigurationBuilder builder, IServiceProvider provider)
    {
        builder.WithSampleMessageSerializer();
    }

    public static TheoryData<object> NetworkMessages =>
    [
        new BatchedWork(7),
        new Work(42),
        WorkComplete.Instance,
        new Result(42, 420),
        SendReport.Instance,
        new Report(new Dictionary<string, int> { ["akka.tcp://cluster-system@localhost:5000/user/w1"] = 3 })
    ];

    [Theory]
    [MemberData(nameof(NetworkMessages))]
    public void Network_messages_are_bound_to_the_sample_serializer(object message)
    {
        var serializer = Sys.Serialization.FindSerializerFor(message);

        Assert.IsType<SampleMessageSerializer>(serializer);
    }

    [Theory]
    [MemberData(nameof(NetworkMessages))]
    public void Network_messages_round_trip(object message)
    {
        var serializer = (SerializerWithStringManifest)Sys.Serialization.FindSerializerFor(message);

        var bytes = serializer.ToBinary(message);
        var copy = serializer.FromBinary(bytes, serializer.Manifest(message));

        switch (message)
        {
            case Report report:
                Assert.Equal(report.Counts, Assert.IsType<Report>(copy).Counts);
                break;
            case WorkComplete or SendReport:
                Assert.Same(message, copy);
                break;
            default:
                Assert.Equal(message, copy);
                break;
        }
    }

    [Fact]
    public void Fields_added_by_a_newer_node_are_ignored_by_an_older_one()
    {
        // A newer build added a "priority" field to Work. Nodes still running this build
        // must keep reading the message during a rolling deployment.
        var serializer = (SerializerWithStringManifest)Sys.Serialization.FindSerializerFor(new Work(0));
        var payloadFromNewerNode = Encoding.UTF8.GetBytes("""{"id":42,"priority":"high"}""");

        var work = serializer.FromBinary(payloadFromNewerNode, serializer.Manifest(new Work(0)));

        Assert.Equal(new Work(42), work);
    }
}
