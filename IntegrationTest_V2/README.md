# IntegrationTest_V2

Integration suite for `QsMessaging`. It runs message, event, scheduled delivery, request-response, horizontal scale-out, consumer-error, and cleanup scenarios with:

- one runner;
- two sender service instances;
- two receiver service instances;
- QsMessaging events for service heartbeats and sender commands;
- QsMessaging messages for sender results;
- QsMessaging request-response calls for the workload itself;
- scheduled message and event checks;
- cleanup checks against transport administration APIs.

The runner console shows `WAIT`, `PROGRESS`, `PASS`, `FAIL`, and `SKIP` states. Scenario failures are written to `logs/integration-test-v2-*.log`. When `run.ps1` is used, stdout and stderr from background agents are also written to `logs`.

## Run from PowerShell: RabbitMQ

RabbitMQ must be available on `localhost:5672` with the default `guest` / `guest` credentials.

```powershell
.\IntegrationTest_V2\run.ps1
```

## Run from PowerShell: Azure Service Bus

Azure Service Bus emulator must be available on `localhost:5673` and management on `localhost:5300`, matching the old `IntegrationTestAzureServiceBus` defaults.

```powershell
.\IntegrationTest_V2\run.ps1 -Transport AzureServiceBus
```

Use `-NoBuild` after a successful build:

```powershell
.\IntegrationTest_V2\run.ps1 -NoBuild
```

## Run from Visual Studio

Open `IntegrationTest_V2\IntegrationTest_V2.sln`, install the SwitchStartupProject extension if needed, and select either `IntegrationTest_V2.RabbitMq` or `IntegrationTest_V2.AzureServiceBus`. This mirrors the multi-project startup style used by the original `IntegrationTest` and `IntegrationTestAzureServiceBus`.

RabbitMQ connection settings and runner timeouts can be adjusted in each project's `appsettings.json`.
