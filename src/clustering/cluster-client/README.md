# Akka.NET Cluster Client

The goal of this sample is to demonstrate how an external actor system can communicate with a cluster

## Technology

This solution is built with:

- Minimal APIs;
- C# `record` types;
- .NET 10 SDK with Akka.NET 1.5.x;
- Akka.NET v1.5 w/ Akka.Cluster;
- Akka.Cluster.Tools; and
- [Akka.Hosting](https://github.com/akkadotnet/Akka.Hosting) - which minimizes the amount of configuration for Akka.NET to practically zero.


## Domain

Like all the samples in this repository, we are using a simple domain since the focus of the sample is meant to be _how to use Akka.NET infrastructure succinctly and successfully_. That being said, it's still worth understanding what our domain does: work distribution and metric collection.

### Backend

The backend app consists of two Akka.Cluster role types:

1. `ClusterClientSample.Gateway` with role "gateway" - a [headless Akka.NET process](https://petabridge.com/blog/akkadotnet-ihostedservice/) that acts as the known cluster client receptionist node (fixed address) that accepts work and metric report requests and
2. `ClusterClientSample.Node` with role "worker" - a [headless Akka.NET process](https://petabridge.com/blog/akkadotnet-ihostedservice/) where all worker actors were to be distributed.

Actor types in the backend cluster nodes:
* `WorkerManagerActor` - This actor is responsible for
  * transforming the `BatchedWork` message into `Work` messages and forwarding them to the distributed `WorkerActor`s in the cluster, and 
  * creating the cluster router that will deploy and route all `Work` messages to the `WorkerActor`s inside the cluster.

  It is registered to `ClusterClientReceptionist` as a service with its actor path **"/user/worker-manager"** as the service key for other actor systems to access.
* `MetricCounterActor` - This actor is responsible for keeping track of works done by each of the `WorkerActor`s. It is registered to `ClusterClientReceptionist` as a subscriber to the **"report"** topic.
* `WorkerActor` - This actor is responsible for the asynchronous business logic execution of the `Work` messages. The `WorkerActor` type is shared using a shared `ClusterClientSample.Shared` library so that it can be used by both the `ClusterClientSample.Gateway` and `ClusterClientSample.Node` projects.

## Frontend

The frontend app `ClusterClientSample.FrontEnd` is a simple [headless Akka.NET process](https://petabridge.com/blog/akkadotnet-ihostedservice/) with Akka.Remote that periodically sends messages to the backend app via the `ClusterClient` tunneling.

We have only two actor types in the frontend app:
* `BatchedWorkRequester` - This actor periodically
  * sends a `BatchedWork` request message to the backend app **"/user/worker-manager" service** via `ClusterClient`, and
  * receives the `Result` messages sent back after a work has been completed and logs it.
* `WorkReportCollector` - This actor
  * publishes a `SendReport` request message to the backend app **"report" pub-sub topic** via `ClusterClient`, and
  * receives the `Report` message sent by the metric actor and logs it.

## Serialization

Every message in `ClusterClientSample.Shared/Messages.cs` crosses the network: from the FrontEnd to the Gateway through `ClusterClient`, from the Gateway to the worker actors deployed on the Nodes, and back again. Each of those messages is bound to a small custom serializer, [`SampleMessageSerializer`](ClusterClientSample.Shared/Serialization/SampleMessageSerializer.cs), which writes it as JSON with System.Text.Json and tags it with a short string manifest such as `"work"` or `"report"`.

All three apps register it the same way, through Akka.Hosting:

```csharp
builder.WithCustomSerializer(
    serializerIdentifier: "cluster-client-sample",
    boundTypes: [typeof(BatchedWork), typeof(Work), typeof(WorkComplete),
                 typeof(Result), typeof(SendReport), typeof(Report)],
    serializerFactory: system => new SampleMessageSerializer(system));
```

(The sample wraps that call in a `WithSampleMessageSerializer()` extension method so every app registers exactly the same bindings.)

### Why not Hyperion?

Earlier versions of this sample used Hyperion, which serializes whatever object it is given by writing out its .NET type information and fields. That is convenient until you deploy. During a rolling deployment, nodes running the old build and nodes running the new build are in the same cluster at the same time, and they have to read each other's messages. With Hyperion the wire format is your CLR types, so renaming a class, moving it to another namespace or changing a field can break communication between those nodes.

An explicit serializer makes the wire format something you own and can evolve on purpose. The rule is [extend-only design](https://aaronstannard.com/extend-only-design/):

- **Add** new fields, and give them a sensible default for messages sent by older nodes that don't know about them yet.
- **Never** rename, remove or change the type of an existing field, and never change or reuse a manifest.

Old nodes ignore fields they don't recognize, and new nodes fill in defaults for fields an old node didn't send, so both builds keep working side by side. `SampleMessageSerializerTests` checks this: an older node reading a `Work` message that a newer build extended with an extra field.

For higher-throughput systems, the same approach works with schema-based formats like Protocol Buffers or MessagePack. See the [Akka.NET serialization docs](https://getakka.net/articles/networking/serialization.html) for details.

## Running Sample

Load up Rider or Visual Studio and

1. Launch `ClusterClientSample.Gateway`, followed by
2. Launch `ClusterClientSample.Node`, and then
3. Launch `ClusterClientSample.FrontEnd`

You should see
1. Distributed work scheduling:
   * The frontend app sending batched work requests to the backend gateway node
   * The worker actors in the worker node completing each work requests asynchronously
   * The result for all completed work to be sent back to the frontend app and printed in the console.
2. Workload metric reporting:
   * The frontend app publishing metric requests to the pub-sub topic in the backend gateway node
   * The metric report sent back to the frontend app and printed in the console. 