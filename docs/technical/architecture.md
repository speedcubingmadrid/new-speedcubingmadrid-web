# Architecture

AMS web is a **modular monolith**: one deployable API (`Ams.Api`) composed of independent modules that share one PostgreSQL database, each in its own schema.

Related: [data model](data-model.md) · [configuration](configuration.md) · [auditing and logging](auditing-and-logging.md)

## Module map

```mermaid
flowchart TD
    Api["Ams.Api (host: Program.cs, health, OpenAPI, Hangfire)"]
    subgraph Modules
        Identity
        Membership
        Content
        Messaging
        Competitions
        Audit
    end
    SK["Ams.SharedKernel (Result, events, outbox, auditing abstractions, encryption)"]
    subgraph Integrations
        Wca["Ams.Wca"]
        Stripe["Ams.Stripe"]
        Google["Ams.Google"]
        Pdf["Ams.Pdf"]
    end
    Api --> Modules
    Api --> Integrations
    Modules --> SK
    Integrations --> SK
    Membership -- "Contracts only" --> Identity
    Competitions --> Wca
    Membership --> Stripe
    Messaging --> Google
```

`Ams.SharedKernel` references no other project of the solution. Integrations expose an interface, an implementation and a test double.

## Module rules (D-004)

1. A module is **one project**. Only the `<Module>Module` static class and the `Contracts` namespace (`I<Module>Api`, DTOs, integration events) are `public`; everything else is `internal`.
2. One `DbContext` per module; default schema = module name; migrations history table in the same schema. **No foreign keys across schemas**, only ids.
3. Cross-module calls go through `I<Module>Api` or through domain events (outbox). Never reference another module's `DbContext`, entities, or `Domain`/`Application`/`Infrastructure`/`Endpoints` namespaces.
4. `Domain` namespaces must not depend on EF Core, ASP.NET Core, Npgsql or Hangfire.
5. `Program.cs` only composes: `services.Add<Module>Module(config)` and `endpoints.Map<Module>Endpoints()`.

The rules are enforced by `tests/Ams.ArchitectureTests` (NetArchTest). EF-generated migration classes (`*.Infrastructure.Migrations`) are exempt from the "internal" rule.

### Module layout

```
src/Modules/Ams.<Module>/
  <Module>Module.cs          public static: Add<Module>Module / Map<Module>Endpoints
  Contracts/I<Module>Api.cs  public, empty until another module needs it
  Domain/                    aggregates, value objects, domain events (pure)
  Application/               use cases / handlers
  Infrastructure/            <Module>DbContext, EF configurations, Migrations/
  Endpoints/                 minimal API groups (MapGroup("/api/<area>"))
```

## Module status

| Module | Schema | Outbox | State |
| --- | --- | --- | --- |
| Identity | `identity` | yes | Domain rules, `IdentityDbContext` + `InitialCreate` (M2.1), ASP.NET Identity Core and password policy (M2.3); cookie scheme and endpoints arrive in M2.4/M2.5 |
| Membership | `membership` | yes | `members` and `consents` (profile data, guardian data, consents; M2.7), see [membership](membership.md). Uses `Ams.Identity.Contracts` for ages and NIF checks |
| Content | `content` | yes | skeleton + `InitialCreate` |
| Messaging | `messaging` | yes | skeleton + `InitialCreate`, `IEmailTransport` (with optional `ReplyTo`), `POST /api/contact` (M1.9), see [contact](contact.md) |
| Competitions | `competitions` | yes | skeleton + `InitialCreate` |
| Audit | `audit` | no | `audit_log` + `IAuditLog` implementation |

## Domain events and the outbox (D-005)

```mermaid
sequenceDiagram
    participant A as Aggregate
    participant DB as Module DbContext
    participant O as outbox_messages
    participant D as OutboxDispatcher
    participant H as IDomainEventHandler
    A->>A: Raise(event)
    A->>DB: SaveChanges
    DB->>O: interceptor inserts rows (same transaction)
    loop every Outbox:PollInterval
        D->>O: SELECT ... FOR UPDATE SKIP LOCKED
        D->>H: publish (registration order)
        D->>O: processed_at, or attempts++ / dead_lettered
    end
```

- Aggregates derive from `AggregateRoot<TId>` and call `Raise(...)`. `DomainEventsToOutboxInterceptor` (registered by `AddModuleDbContext`) copies the events into the module's `outbox_messages` table in the same `SaveChanges`.
- `OutboxDispatcher` (a `BackgroundService`) polls **every** registered `IOutboxStore` (one per module) and publishes through `IDomainEventPublisher`, which calls all `IDomainEventHandler<TEvent>` registered for the exact event type, sequentially, in DI registration order.
- Delivery is **at least once**: handlers must be idempotent. A failing message is retried (`attempts`, `error`) until `Outbox:MaxAttempts`, then marked `dead_lettered` and no longer picked up (inspect with SQL; there is no UI yet).
- Several API instances are safe thanks to `SKIP LOCKED`.
- Event types are stored as `Namespace.Type, AssemblyName`; renaming an event type needs a data migration of pending rows.

## Startup order

Hosted services start sequentially in registration order, so `AddSharedKernel` registers them first:

1. `MigrationRunner`: takes a PostgreSQL advisory lock, applies every module's migrations, releases the lock. A failure aborts startup (fail fast).
2. `OutboxDispatcher`.
3. `MemoryWatchdog` (Linux only).
4. Hangfire servers (if enabled).

After `Build()`, `ModeGuard` refuses to start on a Stripe key/mode mismatch (see [configuration](configuration.md)).

## HTTP pipeline

`ForwardedHeaders` → `CorrelationIdMiddleware` → Serilog request logging → 5xx alert middleware → exception handler (`GlobalExceptionHandler`) → status-code pages → Hangfire dashboard (denied to everyone) → endpoints.

Errors are always `application/problem+json` with a `correlationId` (also the `X-Correlation-Id` response header); internals are never returned. `/health` is liveness (no dependencies); `/health/ready` also checks the database. `/api/system/info` returns version, mode and commit SHA only. OpenAPI is served at `/openapi/v1.json` in Development or when `OpenApi:Enabled=true`.

## Background jobs

Hangfire with PostgreSQL storage (schema `hangfire`, created by Hangfire itself). Two servers: queue `default` (5 workers) and queue `heavy` (**1** worker, for PDFs/imports). Recurring jobs use time zone `Europe/Madrid` (`HangfireSetup.MadridTimeZone`). The dashboard at `/admin/hangfire` answers 401 to everybody until M2.9 introduces the `board` role.

## How to add a module

1. Create `src/Modules/Ams.<Name>` (project references: `Ams.SharedKernel`; add `FrameworkReference Microsoft.AspNetCore.App`; `InternalsVisibleTo` the area test project and `Ams.Api.IntegrationTests`).
2. Add `<Name>Module`, `Contracts/I<Name>Api`, `Endpoints/<Name>Endpoints`, `Infrastructure/<Name>DbContext` (call `HasDefaultSchema` and `AddOutbox()`), and register the context with `services.AddModuleDbContext<<Name>DbContext>("<schema>")`.
3. Reference the project from `Ams.Api`, add it to `Program.cs` (`Add<Name>Module` / `Map<Name>Endpoints`), to `Ams.slnx`, and to `tests/Ams.ArchitectureTests/Modules.cs`.
4. Create the first migration (see [data model](data-model.md)) and add its schema to `MigrationsTests`.
5. Update this page and the data model.
