# Potion FEATURE-MAP

Base measured: `origin/main` commit `1fea9b948106cce7864c2b7d759518a477e92b43` (2026-12-14). This map is descriptive only. Values were taken from current code, shipped configuration, tests, and one local Linux run; Windows-only behavior that could not be exercised here is marked as unverified rather than inferred.

## 1. Feature inventory

### HTTP service and API

| Feature | Entry point | Identifiers that exist in code | Notes |
|---|---|---|---|
| Static dashboard | `GET /` or `GET /index.html` | `UseDefaultFiles`, `UseStaticFiles`, `wwwroot/index.html` | Measured on Linux: `200`, `text/html`, 49,225 bytes. Static responses use `Cache-Control: no-cache`. |
| Liveness probe | `GET /health` | `MapHealthChecks` for `/health` | Measured: `200 Healthy`. Excludes checks tagged `ready`. |
| Readiness probe | `GET /health/ready` | `SystemReadinessCheck`, `system_ready`, `SaturatedPercent` | Measured on the Linux lane: HTTP `200` with body `Degraded` because worst resource usage was at least 95%. The check reports degraded at `>= 95%` CPU, memory, or disk. |
| Whole health snapshot | `GET /api/health` | `ISystemHealthMonitor` / `GetCurrentHealthAsync`, `SystemHealthSnapshot` | Measured: `200`, JSON top-level keys `metrics` and `alerts`; measured JSON uses camelCase forms of `Cpu`, `Memory`, `Disk`, `Network`, `WindowsEvents`, `Services`, `Security`, `SystemIntegrity`, `Inventory`, `SecurityContext`, `Performance`, `ResourceMonitoring`, `ResourcePressure`, `EventCorrelation`, `Compatibility`. |
| Metrics-only snapshot | `GET /api/health/metrics` | `snapshot.Metrics` | Measured: `200`. Used by the Performance view and performance drawer. |
| Security dashboard data | `GET /api/health/security` | `defenderStatus`, `firewallStatus`, `realTimeProtection`, `securityCount`, `securityAlerts` | Measured: `200`. On non-Windows the Defender/firewall values can be `Disabled`; this is platform-dependent. |
| Security score | `GET /api/health/security/summary` | `securityScore` | Score is `100 - 30` when Defender is off, `- 30` when firewall is off, and `- min(activeThreatCount * 10, 40)`, floored at 0. |
| Alertmanager webhook receiver | `POST /api/health/alerts/webhook` | `MaxWebhookPayloadBytes`, `MaxAlertsPerWebhookPayload`, `RequireRateLimiting("webhook")` | Anonymous write endpoint. Measured: `{}` -> `200 {"received":0}`; two valid alert objects -> `200 {"received":2}`. Malformed JSON -> 400; oversized body -> 413; excess alerts are truncated after logging. |
| Prometheus scrape endpoint | `GET /metrics` | `MapPrometheusScrapingEndpoint`, meter `Potion.Service` | Measured: `200`, `text/plain; version=0.0.4`. |
| SignalR realtime hub | `/collaboration`, negotiate with `POST /collaboration/negotiate` | `CollaborationHub`, `SubscribeToAlerts`, `UnsubscribeFromAlerts`, `SendMessage` | Hub is always mapped. Server-to-client events include `SystemHealthUpdate`, `Alert`, `ChatMessage`, `UserConnected`, `UserDisconnected`, `ActiveUserCount`, `Subscribed`, `Unsubscribed`. |
| Security headers and error contract | all HTTP responses | `Content-Security-Policy`, `X-Content-Type-Options`, `X-Frame-Options`, `Referrer-Policy`, `Permissions-Policy`, `UseExceptionHandler` | Strict CSP without `unsafe-inline`; HSTS is emitted only for HTTPS requests. Unhandled exceptions return `application/problem+json` with status 500. |
| OpenTelemetry export | process startup | `Observability:OtlpEndpoint`, `AddOtlpExporter`, `AddPrometheusExporter` | One endpoint setting is used for metrics and traces. Shipped default: `http://localhost:4317`. |
| Response compression | process startup | `AddResponseCompression`, `UseResponseCompression` | Enabled for HTTP; `EnableForHttps` remains off. |

### Browser dashboard (`wwwroot/index.html`, `wwwroot/dashboard.js`)

| Feature | UI route / operation | Identifiers that exist in code | Notes |
|---|---|---|---|
| Section navigation | Left navigation: Overview, Security, Performance, Alerts, Event Logs | `data-action="show-section"`, `overview-section`, `security-section`, `performance-section`, `alerts-section`, `logs-section`, `showSection` | Keyboard keys 1-4 switch Overview/Security/Performance/Alerts. The help text mentions 1-5, but the implemented `sectionKeys` map contains only 1-4. |
| Overview cards | Overview section; loads automatically | `health-score`, `overall-status`, `cpu-usage`, `memory-usage`, `disk-usage`, `total-services`, `running-services`, `stopped-services`, `failed-services`, `defender-status`, `firewall-status`, `last-scan`, `error-events`, `warning-events`, `critical-events` | Data comes from `GET /api/health`. Browser rendering was not executed in this Linux lane; endpoint backing was measured. |
| Auto refresh | Automatic after page load | `refreshInterval`, `startAutoRefresh`, `refreshAllData` | Default constructor value is 30 seconds. Can be changed in advanced settings. `Ctrl+R` also invokes `refreshAllData`. |
| Security tabs | Security section tabs | `switch-tab`, `components-tab`, `events-tab`, `policies-tab`, `security-components`, `security-events`, `security-policies` | Components/events use `/api/health/security` and `/api/health/security/summary`; policies render the latest metrics already fetched from `/api/health`. |
| Performance metric list | Performance section | `performance-metrics`, `updatePerformanceMetrics` | Data comes from `GET /api/health/metrics`. |
| Resource trend chart | Performance section; time-range select | `resource-trends-chart`, `chart-time-range`, `update-chart-range`, `renderResourceTrendsChart` | Canvas chart stores at most 24 client-side samples. Time ranges: `1h`, `24h`, `7d`, `30d`. Because samples are collected only while the page is open, older ranges do not backfill server history. |
| Detailed performance drawer | Performance section button | `open-perf-drawer`, `close-perf-drawer`, `performance-drawer`, `cpu-usage-detail`, `memory-total`, `disk-read-rate`, `network-sent` | Fetches `/api/health/metrics` when opened. Some fields have no platform equivalent and render `-` (`cpu-load-15m`, `disk-queue-length`, `network-utilization`). |
| Alert list and severity filter | Alerts section | `alerts-container`, `alerts-count-side`, `filter-alerts`, `alerts-search`, `search-alerts` | Data comes from `alerts` in `/api/health`. The badge displays `99+` above 99. Severity filtering is client-side. |
| Alert selection and acknowledgement | Alerts section checkboxes/buttons | `toggleSelectAll`, `clearAlertSelection`, `bulkAcknowledge`, `selected-count`, `bulk-actions` | Acknowledgement is browser-local (`acknowledgedAlertIds` in memory), not persisted to the server. |
| Alert CSV export | Alerts section export button | `exportAlerts` | Exports currently rendered alerts as CSV in the browser. Formula-injection-leading characters are prefixed with `'`. |
| Event Logs view | Event Logs section | `logs-table`, `logs-table-body`, `logs-pagination`, `log-type-select`, `set-time-filter`, `sortTable`, `changePage` | The table is derived from current health alerts (`source` fixed to `HealthMonitor`), not from Windows Event Log records or service log files. Sorting, time filtering, and pagination are client-side. `log-type-select` updates `currentLogType`, but that value is not used by `filterAndSortLogs`. |
| Advanced alert filters | Alerts/advanced filter panel | `toggle-advanced-search`, `apply-advanced-filters`, `clear-advanced-filters`, `advanced-search-panel` | Client-side filters for severity, time range, and component. Despite the control name, this panel filters alerts rather than performing a server search. |
| Advanced search overlay | `Ctrl+K` keyboard shortcut; no separate visible trigger was found in `index.html` | `advanced-search-overlay`, `advanced-search-input`, `search-results`, `performSearch`, `navigateToResult` | Searches client-side alert/log/metric-derived result entries. Browser execution unverified in this lane. |
| Advanced settings | No visible trigger was found in `index.html`; the modal can be opened only by invoking `openAdvancedSettingsModal` programmatically | `advanced-settings-modal`, `advanced-settings-form`, `theme-select-advanced`, `language-select`, `refresh-interval-advanced`, `retention-days`, `auto-refresh-advanced`, `sound-notifications`, `items-per-page`, `date-format`, `compact-mode`, `show-tooltips`, `save-adv-settings`, `reset-defaults` | Persisted in browser `localStorage` key `potion-dashboard-settings`; no server-side settings API. |
| Browser notifications and sounds | Settings plus first user gesture | `criticalAlerts`, `warningAlerts`, `prepareNotificationPermission`, `deliverAlert`, `playAlertSound` | Browser notification permission is requested only inside a user gesture. Defaults in code: critical `none`, warning `browser`. |
| Help and shortcuts modals | Header buttons | `show-help`, `help-modal`, `show-shortcuts`, `shortcuts-modal`, `show-tutorial` | Tutorial is a timed sequence of toast notifications, not an interactive walkthrough. The help text says `Ctrl+/` opens help, but no `Ctrl+/` listener was found in `dashboard.js` (unverified in browser; absent by grep). |
| File upload control | No visible entry: `file-upload-zone` starts with `u-hidden` and no code path removing that class was found | `file-upload-zone`, `file-input`, `trigger-file-select`, `handleFileUpload` | There is no server file-upload endpoint. Selecting/dropping a file only shows `File upload is not supported by this service`. |

### Background monitoring, remediation, and operator tooling

These are automatic hosted services or CLI entry points; they do not have dashboard controls.

| Feature | Entry point | Identifiers that exist in code | Notes |
|---|---|---|---|
| System health sampling | Automatic on service start | `SystemHealthMonitor`, `ISystemHealthMonitor`, `SystemMetricsSampler`, `HealthAlert` | Collects CPU, memory, disk, network, service, event, security, integrity, runtime, pressure, correlation, inventory, and compatibility metrics. Linux/macOS have probe fallbacks; Windows-specific APIs are unverified in this lane. |
| Memory monitoring/optimization | Automatic hosted service | `MemoryMonitor`, `MemoryMonitorOptions`, `GetMemoryStatisticsAsync`, `OptimizeMemoryAsync`, `CheckMemoryLeaksAsync` | Shipped config enables it. `MemoryMonitor` is registered regardless of `FeatureFlags:RepairExecutionEnabled`. |
| Statistical anomaly detection | Automatic hosted service | `AnomalyDetector`, `DetectedAnomaly`, `AnomalyDetected`, `RecordMetric` | Despite comments saying ML, current implementation is statistical/pattern/trend analysis and does not use ML.NET. Emits SignalR alert type `anomaly` through `CollaborationService`. |
| Event correlation | Automatic hosted service | `EventCorrelationService`, `EventCorrelationOptions`, `RecordEvent`, `CorrelationRule` | Shipped config enables it. Default rules: `High CPU + Memory Pressure`, `Network + Disk Pressure`, `Alert Storm`. |
| Compliance report generation | Automatic hosted service | `ComplianceReportService`, `ComplianceOptions`, `GenerateComplianceReportAsync` | Shipped config enables it. Writes JSON reports under `ServicePaths.Base` plus `ReportDirectory` (default `reports/compliance`). Some checks are assertions rather than automatically measurable proof; read each report's `Details`. |
| Request metrics | ASP.NET middleware | `RequestMetricsMiddleware`, `RequestMetricsTracker` | Maintains a one-minute in-memory window for RPS, mean latency, and error fraction used in health metrics. |
| Repair execution pipeline | Disabled unless `FeatureFlags:RepairExecutionEnabled=true` | `FeatureFlags:RepairExecutionEnabled`, `RemediationScheduler`, `RemediationTaskExecutor`, `AutoRecoveryManager`, `PerformanceOptimizer`, `EventDrivenRemediationService`, `PredictiveRemediationService` | Shipped default is `false`; these repair-execution hosted services are not registered at all unless enabled. Observation/reporting services remain registered. |
| Remediation command validation | Inside repair execution | `CommandValidator`, `EnsureCommandIsAllowed`, `EnsureArgumentsAreAllowed`, `CommandAllowlist`, `CommandArgumentAllowlist` | Commands are denied when the allowlist is empty. Explicit paths must match path-qualified/full-command entries; bare allowlist entries do not bless same-named binaries at arbitrary paths. |
| Automatic component recovery | Inside repair execution; automatic hosted service when enabled | `AutoRecoveryManager`, `AttemptRecoveryAsync`, `PerformHealthCheckAsync`, `RecoveryAction` | Checks `ServiceHost`, `Scheduler`, `FileSystem`, `Configuration`, `Network`, `Memory`, `Disk`, and `Security`; recovery actions can fail honestly when no restart/failover mechanism exists. Not registered under the shipped flag. |
| Performance optimization execution | Inside repair execution; automatic hosted service when enabled | `PerformanceOptimizer`, `ShouldOptimizeAsync`, `OptimizeAsync`, `PerformanceOptimizerOptions` | Evaluates CPU/memory/disk/process-count thresholds and performs cleanup/optimization actions through `IProcessRunner` plus command validation. Not registered under the shipped flag. |
| Scheduled policy tasks | Inside repair execution | `RemediationPolicy:Tasks`, `RunEveryMinutes`, `MaintenanceWindowTag`, `IsInsideMaintenanceWindow` | Shipped tasks: `sfc_integrity_scan`, `dism_health_restore`, `disk_cleanup`, `dotnet_optimization`. They require elevation and are windowed. Not run under the shipped feature flag. |
| Predictive/event-driven preventive commands | Inside repair execution | `PreventiveRemediationCommands`, `cpu-optimization`, `memory-cleanup`, `disk-cleanup` | Mappings: CPU -> `powercfg.exe /energy /duration 60`; memory -> `sfc.exe /verifyonly`; disk -> `cleanmgr.exe /verylowdisk`. Under the shipped argument allowlist, `sfc.exe` allows only `/scannow`, so the memory mapping is denied by exact argument validation if reached. |
| Configuration CLI | `dotnet run --project tools/Potion.ConfigTool.csproj -- <command>` or built `Potion.ConfigTool` | `validate`, `generate`, `show`, `backup`, `restore`, `--config`, `ServicePaths.ConfigurationFile` | Operates on the external override file `{Base}/config/appsettings.json`. `restore` validates the backup first and preserves the current live config before overwrite. CLI execution was not measured in this lane. |
| External operator config overlay | service startup | `ServicePaths.ConfigurationFile`, `AddJsonFile` with `reloadOnChange: true` | The external file layers over bundled appsettings and environment variables. `{Base}` is the first writable of `CommonApplicationData/Potion`, `LocalApplicationData/Potion`, then app directory. |
| Windows Service deployment | `scripts/deploy-windows.ps1` (PowerShell 7, administrator) | `UseWindowsService`, `sc.exe create`, `scripts/deploy-windows.ps1` | Builds/publishes the service, creates the Windows service, configures restart recovery, starts it, and probes `/api/health`. Not measured in this Linux lane. |
| Docker Compose deployment | `docker-compose.yml` | `potion-service`, `prometheus`, `alertmanager`, `appsettings.Container.json` | Compose exposes app on `127.0.0.1:5000:80`, Prometheus on 9090, and Alertmanager on 9093. Not measured. |
| Kubernetes deployment | `./scripts/deploy.sh` | `scripts/deploy.sh`, `k8s/deployment.yaml`, `potion-service` | Applies `k8s/` manifests, waits for rollout, port-forwards, and smoke-tests `/health`, `/health/ready`, `/api/health`, `/api/health/metrics`, `/api/health/security/summary`, `/metrics`. Not measured. |

## 2. Core flows to first success

### First successful health view

Measured in this lane on Linux, after the solution had been built:

| Step | Operation | Evidence / identifier | Count basis |
|---:|---|---|---|
| 1 | Start the service. Measured equivalent: `/home/hatch/.dotnet/dotnet src/Potion.Service/bin/Debug/net8.0/Potion.Service.dll`. The documented source command is `dotnet run --project src/Potion.Service/Potion.Service.csproj`. | Process listens at shipped `http://localhost:5000`. | 1 operator action. The exact `dotnet run` command was not separately measured. |
| 2 | Open or request `http://localhost:5000/`. | Measured `GET /` -> `200`, 49,225 bytes, `text/html`. | 1 operator action. Browser rendering was not verified. |
| 3 | Wait for initial dashboard load; no click is required. `init()` calls `refreshAllData()`. | Backing call `GET /api/health` measured -> `200` with `metrics` and `alerts`. | Automatic, so 0 additional operator actions. |

Therefore the measured service-level path is **2 operator actions after build** (start, open/request) plus one automatic load. The browser-visible rendered result is **unverified** in this lane because no browser test was run. A truly cold clone also needs restore/build time and tooling setup; those are environment setup, not product operations, and are not counted here.

Windows Service installation is documented as two further commands (`sc.exe create`, `sc.exe start`), but it was not measured because this lane is Linux. Windows-specific install success is **unverified**.

### Alertmanager webhook first success

Measured directly:

| Step | Operation | Measured result |
|---:|---|---|
| 1 | `POST /api/health/alerts/webhook` with `{}` | `200 {"received":0}` |
| 2 | `POST /api/health/alerts/webhook` with two objects in `alerts` | `200 {"received":2}` |

### Repair execution first success

Not measured. By design the first repair requires at least: (1) set `FeatureFlags:RepairExecutionEnabled=true` in operator configuration, (2) restart the service, (3) wait for a policy task schedule/window or trigger an event-driven/predictive condition. The number of waits/triggered conditions is environment-dependent, so no honest fixed operation count exists from current code. Windows elevation and command execution are unverified in this Linux lane.

## 3. Limits and constants

### HTTP, hub, and webhook

| Limit / constant | Effective shipped value | Identifier / source | Notes |
|---|---:|---|---|
| HTTP listen URL | `http://localhost:5000` | `Url` under `Kestrel:Endpoints:Http` in `appsettings.json` | HTTPS is opt-in through operator config. |
| Max concurrent connections | 100 | `MaxConcurrentConnections` |  |
| Max concurrent upgraded connections | 10 | `MaxConcurrentUpgradedConnections` | Applies to upgraded connections such as WebSockets. |
| Max request body size | 1,048,576 bytes | `MaxRequestBodySize` | Same numeric size as webhook cap. |
| Minimum request/response body data rate | 100 bytes/s with 10 s grace | `MinRequestBodyDataRate`, `MinResponseDataRate` |  |
| Webhook body cap | 1,048,576 bytes | `MaxWebhookPayloadBytes` | Declared `Content-Length` and chunked bodies are both bounded. |
| Webhook alerts processed per payload | 1,000 | `MaxAlertsPerWebhookPayload` | Additional alerts are ignored after warning log. |
| Webhook rate limit | 60 permits / 1 minute, queue 0 | `AddFixedWindowLimiter` policy `webhook` | Rejection status 429. |
| Collaboration users | 50 concurrent connections | `Collaboration:MaxConcurrentUsers` | Connections over the limit are aborted. |
| Hub chat message length | 2,000 chars | `MaxMessageLength` | Longer/empty messages are ignored. |
| Hub alert type length | 64 chars | `MaxAlertTypeLength` | Longer/empty names are ignored. |
| Health broadcast interval | 1 minute | `HealthBroadcastInterval` | Only broadcasts when active users exist. |
| Dashboard auto-refresh default | 30 seconds | `this.refreshInterval = 30000` | Browser setting can override it. |
| Dashboard client chart samples | 24 points | `recordChartSample` | Rolling in-browser window only. |
| Dashboard alert badge display cap | `99+` above 99 | `updateAlertsBadge` | Display-only cap. |
| Security events shown | first 5 alerts | `alerts.slice(0, 5)` in `updateSecurityEvents` | Display-only cap. |
| Initial logs page size | 10 | `this.pageSize = 10` | Settings defaults use 50 (`items-per-page` / `resetToDefaults`); once settings are saved, the saved value wins. This is an actual code discrepancy, not a guess. |

### Monitoring and background services

| Limit / constant | Effective shipped value | Identifier / source | Notes |
|---|---:|---|---|
| Health alert cooldown | 15 minutes | `AlertCooldown` | One alert episode per component/level, re-firing at most every 15 minutes while active. |
| Readiness saturation threshold | 95% | `SaturatedPercent` | Worst of CPU/memory/disk. |
| Resource pressure bands | medium 70%, high 85%, critical 95%; episode hysteresis floor 80% | `ToPressure`, `EmitPressureAlert` | CPU/memory/disk are classified with these bands; network pressure is currently always `PressureLevel.None` in `CreateMetrics`. |
| Spawned probe output cap | 1,048,576 chars | `SystemMetricsSampler.MaxProbeOutputCharacters` | Probe output is truncated. |
| Spawned probe result cache TTL | 30 seconds | `SpawnedProbeTtl` | Used for service/event counts. |
| Event scan window | 24 hours | `EventWindow` | Windows event scan and Linux journal probe. |
| Max events scanned | 5,000 | `MaxEventsToScan` |  |
| Memory monitor interval | 30 s | `MonitoringIntervalSeconds` | Validation range 10-300 s. |
| Memory usage threshold | 80% | `MemoryUsageThresholdPercent` | Validation range 50-95%. |
| Working-set threshold | 512 MiB (536,870,912 bytes) | `WorkingSetThresholdBytes` | Validation range 100 MiB-2 GiB. |
| Private-memory threshold | 256 MiB (268,435,456 bytes) | `PrivateMemoryThresholdBytes` | Validation range 100 MiB-2 GiB. |
| Memory history retention | 1,000 samples | `HistoryRetentionCount` | Validation range 100-10,000. |
| Memory leak-check interval | 15 minutes | `LeakCheckIntervalMinutes` | Validation range 5-60 minutes. |
| Memory optimization timeout/cooldown | 60 s / 300 s | `OptimizationTimeoutSeconds`, `OptimizationCooldownSeconds` | Validation ranges 30-300 s and 60-3600 s. |
| Performance optimizer check interval | 5 minutes | `CheckIntervalMinutes` | Only registered when repair execution is enabled. Validation range 1-60 minutes. |
| Performance optimizer thresholds | CPU 80%, memory bytes 4 GiB, memory percent 80%, disk 85%, process count 200 | `CpuThresholdPercent`, `MemoryThresholdBytes`, `MemoryThresholdPercent`, `DiskThresholdPercent`, `MaxProcessCount` | Only registered when repair execution is enabled. |
| Temp files per cleanup | 100 | `MaxTempFilesToCleanup` | Validation range 10-1,000. |
| Anomaly analysis interval | 3 minutes | `AnomalyDetector` startup loop | Requires at least 30 samples before detection; keeps at most 300 points per metric. |
| Event correlation window / buffer | 5 minutes / 1,000 events | `CorrelationWindowMinutes`, `MaxEventsToCorrelate` | Shipped config sets only `Enabled=true`; these are code defaults. |
| Event correlation cooldown | 15 minutes | `CorrelationCooldown` | Per rule. |
| Compliance report interval | 24 hours | `ReportIntervalHours` | Code/shipped default; validation rejects non-positive and values over 1,193 hours. |
| Compliance standards | `GDPR`, `HIPAA`, `PCI-DSS` | `Standards` | Shipped config enables compliance but does not override the list. |
| Request metrics window | 1 minute | `WindowLength` | In-memory. |

### Remediation execution (only when `FeatureFlags:RepairExecutionEnabled=true`)

| Limit / constant | Effective shipped value | Identifier / source | Notes |
|---|---:|---|---|
| Repair execution default | `false` | `FeatureFlags:RepairExecutionEnabled` | Actual shipped behavior: autonomous repair services are absent. |
| Command allowlist | `sfc.exe`, `dism.exe`, `cleanmgr.exe`, `chkdsk.exe`, `ngen.exe`, `powercfg.exe`, `netsh.exe` | `RemediationPolicy:CommandAllowlist` | Allowlisting does not mean every command has a scheduled task. |
| Exact argument allowlist | `sfc.exe /scannow`; `dism.exe /Online /Cleanup-Image /RestoreHealth`; `cleanmgr.exe /verylowdisk`; `ngen.exe update /force` | `CommandArgumentAllowlist` | Commands absent from this map still get character-level validation; listed commands require exact argument match. |
| Policy max concurrency | 4 | `RemediationPolicy:MaxConcurrency` in shipped config | Validation range 1-8; code default is 1. |
| Policy scheduler interval / jitter | 300 s / 60 s | `SchedulerIntervalSeconds`, `ScheduleJitterSeconds` | Validation ranges 15-86,400 s and 0-900 s. Runtime floor is 15 s. |
| Shipped policy task periods | SFC 10,080 min; DISM 10,080 min; disk cleanup 1,440 min; ngen 10,080 min | `RunEveryMinutes` | Validation range 5-10,080 minutes. |
| Shipped task timeouts | SFC 1,800 s; others 3,600 s | `TimeoutSeconds` | Validation range 60-14,400 s. |
| Retries for shipped tasks | 1 retry, backoff 900 or 1,800 s | `MaxRetries`, `RetryBackoffSeconds` | Validation ranges 0-10 retries and 1-3,600 s backoff. |
| Command length | 260 chars | `MaxCommandLength` |  |
| Argument length | 2,048 chars | `EnsureArgumentsAreAllowed` | Quotes/control characters are rejected. Option-field cap is separately 512 chars in `RemediationTaskOption.Arguments`. |
| Process output capture | 128,000 chars per stream | `MaxCapturedCharacters` | Captures truncate independently and report truncation flags. |
| Process memory ceiling | default 768 MiB; clamped to 128-4,096 MiB | `POTION_PROCESS_MAX_MEMORY_MB`, `DefaultMaxMemoryUsageBytes` | Windows enforcement uses a Job Object; elsewhere it is observed after execution and logged. |
| ProcessRunner concurrency | `max(1, ProcessorCount / 2)` | `MaxConcurrentProcesses` | On the measured 4-core Linux host this evaluates to 2. |
| Process timeout upper bound | 24 hours | `ProcessRunner.RunAsync` validation | Individual policy tasks use much smaller configured timeouts. |
| Resilience bulkhead | 4 concurrent, queue 10 | `CreateProcessExecutionPipeline` | Rejections increment `BulkheadRejections`. |
| Resilience timeout | 30 minutes | `AddTimeout` | Outer pipeline timeout. |
| Circuit breaker | failure ratio 0.5, minimum throughput 3, sampling 5 min, break 10 min | `AddCircuitBreaker` | Handles unsuccessful results, `TimeoutException`, `InvalidOperationException`. |
| Retry policy | 3 retries, exponential from 1 s with jitter | `AddRetry` | Retries transient exit codes `-1`, `5`, `1314`, plus `IOException` and `UnauthorizedAccessException`. |
| Auto-recovery check / attempts / backoff | 1 minute / 3 attempts / 30 minutes | `_healthCheckInterval`, `_maxRecoveryAttempts`, `_recoveryBackoff` | After the attempt burst is exhausted, recovery is blocked for the backoff period and then re-armed. |
| Event-driven action cooldown | 15 minutes | `ActionCooldown` | Default triggers: high CPU warning, high memory warning, high disk critical. |
| Predictive scheduling cooldown/check | 15 minutes / every 5 minutes | `ScheduleCooldown`, a five-minute `Task.Delay` | Predictive tasks are scheduled 1 minute in the future. |

## 4. How to verify this map

Run from the repository root. On this machine `dotnet` is not on `PATH`; use `/home/hatch/.dotnet/dotnet` or adapt to a machine where it is installed.

### Static identifier checks

Every route, id, class, command, and constant above was chosen from strings present in the tree. Re-check before editing the map, for example:

```sh
rg -n 'MapHealthChecks\("/health"|/api/health/alerts/webhook|CollaborationHub|advanced-settings-modal|PreventiveRemediationCommands|MaxWebhookPayloadBytes' src tools tests
rg -n 'data-action="show-section"|id="alerts-container"|id="performance-drawer"' src/Potion.Service/wwwroot
```

### Full test suite

```sh
/home/hatch/.dotnet/dotnet restore Potion.sln
/home/hatch/.dotnet/dotnet test Potion.sln --no-restore
```

The full-suite result for the exact commit/branch state is reported in the lane completion report rather than baked into this file, because the count changes as tests are added.

### HTTP smoke measurement used for this map

```sh
/home/hatch/.dotnet/dotnet src/Potion.Service/bin/Debug/net8.0/Potion.Service.dll &
curl -i http://localhost:5000/health
curl -i http://localhost:5000/
curl -i http://localhost:5000/api/health
curl -i http://localhost:5000/health/ready
curl -i http://localhost:5000/metrics
curl -i -X POST -H 'Content-Type: application/json' --data '{}' http://localhost:5000/api/health/alerts/webhook
```

Measured in this Linux lane on 2026-12-14: `/health` `200 Healthy`; `/` `200` HTML; `/api/health` `200` JSON; `/health/ready` `200 Degraded` under memory saturation; `/metrics` `200` Prometheus text; empty webhook `200 {"received":0}`. These measurements do not prove Windows service installation, Windows Defender/firewall detection, Windows Event Log collection, browser rendering, SignalR browser behavior, or actual repair command execution.

### Browser/UI recount

Open `http://localhost:5000/` in a browser and count operator actions from page load to populated Overview values. The expected minimum is 0 clicks after loading because `init()` calls `refreshAllData()` automatically. Verify each visible section by clicking the left navigation items whose `data-action` is `show-section`. If the count or behavior changes, update section 2 in the same change.

### Repair-execution verification (Windows only)

On a Windows host, copy or generate the external config with `FeatureFlags:RepairExecutionEnabled=true`, restart the service, and inspect logs plus `RemediationExecutionStats`/metrics. Do not count the first repair as verified unless an allowlisted process actually starts and exits with an allowed code. This lane did not perform that verification.
