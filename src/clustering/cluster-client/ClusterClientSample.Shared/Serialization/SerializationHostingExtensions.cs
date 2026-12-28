using Akka.Hosting;

namespace ClusterClientSample.Shared.Serialization;

public static class SerializationHostingExtensions
{
    /// <summary>
    /// Registers <see cref="SampleMessageSerializer"/> and binds it to every message type that crosses
    /// the network. Every node in the sample (FrontEnd, Gateway and Node) has to call this, otherwise
    /// they can't read each other's messages.
    /// </summary>
    public static AkkaConfigurationBuilder WithSampleMessageSerializer(this AkkaConfigurationBuilder builder) =>
        builder.WithCustomSerializer(
            serializerIdentifier: "cluster-client-sample",
            boundTypes:
            [
                typeof(BatchedWork),
                typeof(Work),
                typeof(WorkComplete),
                typeof(Result),
                typeof(SendReport),
                typeof(Report)
            ],
            serializerFactory: system => new SampleMessageSerializer(system));
}
