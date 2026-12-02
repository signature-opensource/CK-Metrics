# CK.AppIdentity.Monitoring.Metrics

Integrates [CK.Monitoring.Metrics](../CK.Monitoring.Metrics/README.md) with
[CK.AppIdentity](https://github.com/signature-opensource/CK-AppIdentity/blob/stable/CK.AppIdentity/README.md) for automatic FasterLog management and consumer registration.

## Overview

This package provides:
- **MetricsFeatureDriver**: An `ApplicationIdentityFeatureDriver` that owns the shared FasterLog instance (the optional
  "Metrics" feature of the root party, its model `MetricsFeatureConfiguration`; a feature of the local parties only,
  `LocalOnly = true`: a remote never has it)
- **IMetricsConsumerOption**: A consumer is an option of the "Metrics" feature (`"Metrics": { "Csv": { ... } }`)
- **IMetricsConsumer / MetricsConsumerBase**: Interfaces and base class for implementing metrics consumers
- **Automatic path resolution**: FasterLog storage uses the application's `LocalFileStore`

## Architecture

```
MetricsFeatureDriver (owns FasterLog)
    │
    ├── Creates FasterLog at LocalFileStore path
    ├── Injects FasterLog into MetricsLogHandler via action
    ├── Manages consumer registration
    ├── Handles truncation and orphan cleanup
    │
    └── Consumers: the enabled options of the feature (IMetricsConsumerOption)
        ├── created, registered (RegisterConsumer) and started once the FasterLog is ready
        └── Each uses named FasterLog iterators
```

## Configuration

The "Metrics" feature is optional: the root party declares it (`"Metrics": true` or its section). Its section is its
model (`MetricsFeatureConfiguration`) and its consumers (its options: "Csv", "InfluxDb"...); any other key is an error.

```json
{
  "AppIdentity": {
    "FullName": "MyDomain/$MyApp/#Dev",
    "Local": {
      "Metrics": {
        "Path": "FasterLog/Metrics",
        "MemoryPageCount": 2,
        "TruncationIntervalMs": 60000,
        "HandlerWaitTimeoutMs": 30000
      }
    }
  }
}
```

### Configuration Options

| Property | Type | Default | Description |
|----------|------|---------|-------------|
| `Path` | string | `FasterLog/Metrics` | Relative path within LocalFileStore for FasterLog storage |
| `MemoryPageCount` | int | 2 | Number of memory pages for FasterLog |
| `TruncationIntervalMs` | int | 60000 | Interval between log truncation checks (0 to disable) |
| `HandlerWaitTimeoutMs` | int | 30000 | Timeout waiting for MetricsLogHandler to be configured |

## Implementing a Consumer

Create a consumer by extending `MetricsConsumerBase`:

```csharp
public class MyMetricsConsumer : MetricsConsumerBase
{
    public MyMetricsConsumer(FasterLog log, string name)
        : base(log, name,
               retryDelayMs: 2000,
               batchThresholdBytes: 2 << 21,
               maxBatchAgeMs: 60000,              // Send after 1 minute even if batch not full
               gracefulShutdownTimeoutMs: 5000)  // Wait up to 5s for final flush on shutdown
    {
    }

    protected override Task<TimeSpan> ProcessEntriesAsync(
        IEnumerable<ReadOnlyMemory<byte>> entries)
    {
        foreach (var entry in entries)
        {
            // Entry format: DateTime (8 bytes) + ASCII text
            var buffer = entry.ToArray();
            var dateTime = DateTime.FromBinary(BitConverter.ToInt64(buffer, 0));
            var text = Encoding.ASCII.GetString(buffer, 8, buffer.Length - 8);

            // Process the metric...
        }

        return Task.FromResult(TimeSpan.Zero); // No throttling
    }
}
```

Make it an option of the "Metrics" feature, with its configuration model: the driver creates the consumer once the
FasterLog is ready, registers it, starts it, and disposes it on teardown.

```csharp
// "Metrics": { "Mine": { "Name": "my-consumer" } }
[PartyFeatureOption( "Mine" )]
public sealed class MyConsumerOption : IMetricsConsumerOption
{
    readonly MyConsumerConfiguration _configuration;

    public MyConsumerOption( MyConsumerConfiguration configuration ) => _configuration = configuration;

    public IMetricsConsumer CreateConsumer( IActivityMonitor monitor, FasterLog log, ApplicationIdentityService party )
        => new MyMetricsConsumer( log, _configuration.Name );
}

public sealed class MyConsumerConfiguration : IConfigurationModel
{
    public string Name { get; init; } = "my-consumer";
}
```

## Consumer Features

- **Named iterators**: Each consumer has a unique name (max 20 chars) used for FasterLog's persisted iterator
- **Recovery**: On restart, consumers resume from their last committed position
- **Retry-on-failure**: Exceptions in `ProcessEntriesAsync` trigger automatic retry after delay
- **Batching**: Entries are batched up to a configurable size threshold
- **Time-based batching**: Entries are sent after `maxBatchAgeMs` even if the batch threshold isn't reached
- **Graceful shutdown**: Pending entries are flushed before the consumer shuts down (configurable timeout)
- **Auto-truncation**: The driver periodically truncates the log up to the slowest consumer's position

### Constructor Parameters

| Parameter | Default | Description |
|-----------|---------|-------------|
| `retryDelayMs` | 2000 | Delay in ms before retrying after a processing failure |
| `batchThresholdBytes` | 4 MiB (`2 << 21`) | Size threshold for batching entries |
| `maxBatchAgeMs` | 60000 | Max time (ms) entries can accumulate before sending. Set to `0` for immediate sending. |
| `gracefulShutdownTimeoutMs` | 5000 | Max time (ms) to wait for final flush on shutdown. Set to `0` to skip graceful flush. |

## Orphan Cleanup

When a consumer is removed from configuration:
1. On next startup, its iterator address is recovered from FasterLog
2. During shutdown, orphaned iterators (recovered but never registered) are cleaned up
3. This prevents unbounded log growth from abandoned consumers

## Related Packages

- [CK.Metrics](../CK.Metrics/README.md) - Core metrics collection
- [CK.Monitoring.Metrics](../CK.Monitoring.Metrics/README.md) - GrandOutput handler

For an example consumer built on `MetricsConsumerBase`, see
[CK.AppIdentity.Monitoring.Metrics.Csv](../CK.AppIdentity.Monitoring.Metrics.Csv/README.md).
