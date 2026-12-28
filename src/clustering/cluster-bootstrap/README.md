# Akka.NET Cluster Bootstrap

Samples in this folder show how Akka.NET nodes can find each other and form a cluster without a hard-coded list of seed nodes, using [Akka.Management](https://getakka.net/articles/discovery/akka-management.html) Cluster Bootstrap and Akka.Discovery.

## Samples

- [Aspire](Aspire/) - runs a three-node cluster on one machine with [.NET Aspire](https://learn.microsoft.com/en-us/dotnet/aspire/). Aspire starts an Azurite storage emulator and the three nodes; each node registers itself through Akka.Discovery.Azure (Azure Table Storage), and Cluster Bootstrap uses those entries to discover its peers and form the cluster. Everything is configured with Akka.Hosting.

The same Cluster Bootstrap setup works in production with other discovery methods, such as Kubernetes API discovery or config-based discovery. Only the `WithAzureDiscovery` call changes.
