# Results

"Not run" means nobody has tried it, not that it works.

| Resource | Date | `src/` at | Local run | Deploy | Redeploy | Destroy | Bugs |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Storage (blobs, queues, tables) | 2026-12-23 | 150177f | Pass | Pass | Pass: only the container app updated, nothing replaced or deleted | Pass (25 minutes, nothing left) | [#493](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/493), [#505](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/505); both fixed, #505 after this run and not yet redeployed |
| Service Bus (queue, topic, filtered subscription) | 2026-12-23 | a2eff4b | Pass | Not run | Not run | Not run | [#496](https://github.com/two4suited/Sheridan.Aspire.Pulumi/issues/496), fixed |
| Cosmos DB (database, container) | 2026-12-23 | a2eff4b | Pass | Not run | Not run | Not run | |
| PostgreSQL | 2026-12-23 | a2eff4b | Pass | Not run | Not run | Not run | |
| Redis (Cache and Managed Redis) | 2026-12-23 | a2eff4b | Pass | Not run | Not run | Not run | |
| App Configuration | 2026-12-23 | a2eff4b | Pass | Not run | Not run | Not run | |
| Key Vault, Azure SQL, Event Hubs, SignalR, Web PubSub, AI Search, Kusto, Azure OpenAI, Connector namespace, Foundry | 2026-12-23 | 5e684d2 | No emulator: the AppHost starts and each reference fails with the documented message | Not run | Not run | Not run | |
| Functions triggers (Blob, Queue, Service Bus queue and topic, Cosmos DB, queue output) | 2026-12-23 | 5e684d2 | Pass | Not run | Not run | Not run | |
| Web app (frontend and API using Storage, Cosmos DB, PostgreSQL, Redis, Service Bus, App Configuration) | 2026-12-23 | 5e684d2 | Pass | Not run | Not run | Not run | |
