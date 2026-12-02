# CK.AppIdentity.Monitoring.Metrics.InfluxDb

Metrics consumer that posts measurements to InfluxDB v2.x using the line protocol format over HTTP(S).

## Configuration

The consumer is the "InfluxDb" option of the "Metrics" feature (`InfluxDbMetricsConsumerOption`), its model is
`InfluxDbConfiguration`. `Token` and `Password` are secrets (`ConfigurationSecretValue` properties): their configuration is a handle
(`{ "$SECRET": "<Name>" }`).

```json
{
  "CK-AppIdentity": {
    "FullName": "MyDomain/$MyApp/#Dev",
    "Local": {
      "Metrics": {
        "Path": "FasterLog/Metrics",
        "InfluxDb": {
          "Name": "influxdb",
          "ServerUrl": "https://influxdb.example.com:8086",
          "Org": "my-org",
          "Bucket": "metrics",
          "Token": { "$SECRET": "InfluxDbToken" },
          "UseGzip": true,
          "FlushIntervalMs": 1000,
          "RetryDelayMs": 2000,
          "BatchThresholdBytes": 4194304,
          "MaxBatchAgeMs": 60000,
          "GracefulShutdownTimeoutMs": 5000
        }
      }
    }
  }
}
```

## Configuration Options

| Option | Default | Description |
|--------|---------|-------------|
| `Name` | `influxdb-export` | Consumer name (max 20 chars, must be unique) |
| `ServerUrl` | *required* | InfluxDB server URL (e.g., `https://localhost:8086`) |
| `Org` | *required* | InfluxDB organization name |
| `Bucket` | *required* | InfluxDB bucket name |
| `Token` | - | API token for authentication (a secret) |
| `Username` | - | Username for basic auth (alternative to Token) |
| `Password` | - | Password for basic auth (a secret) |
| `UseGzip` | `true` | Compress HTTP requests with gzip |
| `FlushIntervalMs` | `1000` | Cooldown between batches after successful send |
| `RetryDelayMs` | `2000` | Delay before retrying after failure |
| `BatchThresholdBytes` | `4194304` | Size threshold for batching (4 MiB) |
| `MaxBatchAgeMs` | `60000` | Max time (ms) entries can accumulate before sending. Set to `0` for immediate sending. |
| `GracefulShutdownTimeoutMs` | `5000` | Max time (ms) to wait for final flush on shutdown. Set to `0` to skip. |
| `Tags` | - | Optional static tags added to every measurement. Values support environment variables (e.g., `%COMPUTERNAME%`). |

## Line Protocol Format

Metrics are written using the InfluxDB line protocol:

```
<instrument_name>,ck_domain=<domain>,ck_environment=<env>,ck_party=<party>,meter=<meter_name>,<tags> value=<value> <timestamp_ns>
```

Example:
```
http.requests,ck_domain=MyCompany,ck_environment=Production,ck_party=MyApp,meter=System.Net.Http,method=GET value=42 1705329000000000000
```

## Tags

The consumer automatically includes these tags:

- `ck_domain`: AppIdentity domain name
- `ck_environment`: AppIdentity environment name
- `ck_party`: AppIdentity party name
- `meter`: The meter name that owns the instrument

Plus all measurement-specific tags from the metrics entry.

### Static Tags

You can configure static tags that are included in every measurement. This is useful when multiple
machines share the same domain/party/environment and you need additional discriminators for querying.

Tag values support environment variable expansion using the `%VARIABLE%` syntax:

```json
"InfluxDb": {
  "ServerUrl": "https://influxdb.example.com:8086",
  "Org": "my-org",
  "Bucket": "metrics",
  "Token": { "$SECRET": "InfluxDbToken" },
  "Tags": {
    "host": "%COMPUTERNAME%",
    "user": "%USERNAME%",
    "region": "eu-west-1"
  }
}
```

These tags appear after the automatic `ck_*` tags in the line protocol:
```
http.requests,ck_domain=MyCompany,ck_environment=Production,ck_party=MyApp,meter=System.Net.Http,host=SERVER01,user=john,region=eu-west-1,method=GET value=42 1705329000000000000
```

## GrandOutput Handler

Remember to configure the `MetricsLogHandler` in your GrandOutput configuration: see
[CK.Monitoring.Metrics](../CK.Monitoring.Metrics/README.md#configuration).
