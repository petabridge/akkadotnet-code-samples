using System;
using System.Runtime.Serialization;
using System.Text.Json;
using Akka.Actor;
using Akka.Serialization;

namespace ClusterClientSample.Shared.Serialization;

/// <summary>
/// Serializes every message in this sample that crosses the network: between the FrontEnd and the
/// Gateway (through <c>ClusterClient</c>) and between the Gateway and the worker Nodes.
/// </summary>
/// <remarks>
/// Each message is written as JSON with System.Text.Json, and a short string manifest tells the
/// receiving node which type to read the bytes back into.
///
/// The manifests and the JSON property names are the wire format. Nodes running old and new builds
/// have to read each other's messages during a rolling deployment, so evolve these messages the
/// extend-only way: add new properties (with a sensible default for when an older node leaves them
/// out), and never rename, remove or change the type of an existing property or manifest.
/// </remarks>
public sealed class SampleMessageSerializer : SerializerWithStringManifest
{
    // These are deliberately not CLR type names: classes can be renamed or moved to another
    // namespace without breaking nodes that are still running the previous build.
    private const string BatchedWorkManifest = "batched-work";
    private const string WorkManifest = "work";
    private const string WorkCompleteManifest = "work-complete";
    private const string ResultManifest = "result";
    private const string SendReportManifest = "send-report";
    private const string ReportManifest = "report";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public SampleMessageSerializer(ExtendedActorSystem system) : base(system)
    {
    }

    // Must be unique among the serializers in the ActorSystem. Akka.NET reserves 0-100 for itself.
    public override int Identifier => 1001;

    public override string Manifest(object o) => o switch
    {
        BatchedWork => BatchedWorkManifest,
        Work => WorkManifest,
        WorkComplete => WorkCompleteManifest,
        Result => ResultManifest,
        SendReport => SendReportManifest,
        Report => ReportManifest,
        _ => throw new ArgumentException($"Can't serialize object of type [{o.GetType()}] in [{GetType()}]")
    };

    public override byte[] ToBinary(object obj) => obj switch
    {
        // Singletons carry no data: the manifest alone tells the receiver what they are.
        WorkComplete or SendReport => [],
        BatchedWork or Work or Result or Report => JsonSerializer.SerializeToUtf8Bytes(obj, obj.GetType(), JsonOptions),
        _ => throw new ArgumentException($"Can't serialize object of type [{obj.GetType()}] in [{GetType()}]")
    };

    public override object FromBinary(byte[] bytes, string manifest) => manifest switch
    {
        BatchedWorkManifest => Deserialize<BatchedWork>(bytes),
        WorkManifest => Deserialize<Work>(bytes),
        WorkCompleteManifest => WorkComplete.Instance,
        ResultManifest => Deserialize<Result>(bytes),
        SendReportManifest => SendReport.Instance,
        ReportManifest => Deserialize<Report>(bytes),
        _ => throw new SerializationException($"Unknown manifest [{manifest}] in [{GetType()}]")
    };

    private static T Deserialize<T>(byte[] bytes) =>
        JsonSerializer.Deserialize<T>(bytes, JsonOptions)
        ?? throw new SerializationException($"Could not deserialize [{typeof(T)}]");
}
