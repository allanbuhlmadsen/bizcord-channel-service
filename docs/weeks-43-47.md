# Weeks 43–47 — design decisions and how to verify them

This document answers the second compulsory assignment. It covers the five task areas in the order the assignment lists them, and for each one it states the decisions that were made and the commands that show the result.

Two documents are not repeated here, because they already answer their task in full and live where their own assignment required:

- [Failure points](../apps/channel-microservice/failure-points.md) — week 44 Task 01 asked for the failure points to be noted in the microservice's own directory, so they are
- [Saga: a user is banned](saga-user-ban.md) — the ban workflow, its compensating actions, and why it is orchestrated

## What this document covers

One row per task area. "Task" is the assignment's own numbering, "Covered in" the section below that answers it.

| Task | Area | Covered in |
| --- | --- | --- |
| 1 | API Gateway | [API Gateway](#1-api-gateway) |
| 2 | Reliability | [Reliability](#2-reliability) |
| 3 | Security | [Security](#3-security) |
| 4 | Data Management | [Data Management](#4-data-management) |
| 5 | Maintainability & Decoupling | [Maintainability and decoupling](#5-maintainability-and-decoupling) |

## Before any of it runs

Everything below depends on the same four things being up, in this order. Each step needs the one before it.

### What you need installed

Docker Desktop with Compose, the .NET 10 SDK, and a local clone of the teaching repository [patrickstolc/api-gateway](https://github.com/patrickstolc/api-gateway). The gateway is not part of this repository and is not started from it. Its route files are copied into [`gateway/`](gateway/) so they can be read here, but the running gateway reads its own copies.

### 1. Start the broker and the secret store

From `apps/channel-microservice`:

    docker compose up -d rabbitmq vault

### 2. Unseal Vault and create a token

Vault is sealed again every time its container starts. Open `http://localhost:8200`, unseal it with two of the three keys, and sign in with the root token. Then create a scoped token for the service:

    docker compose exec vault vault token create -policy=channel-service-read -no-default-policy -ttl=4h

Put it in `.env` next to `docker-compose.yml`, and in the shell you will run tests from:

    VAULT_TOKEN=hvs.your-token-here

The first-time setup, which only has to be done once, is in [the service's README](../apps/channel-microservice/README.md#secrets).

### 3. Start the service

From `apps/channel-microservice`:

    docker compose up -d --build channel-service

It listens on `http://localhost:8000`. It will not start without an unsealed Vault and a valid token; that is deliberate, and section 3 below explains why.

### 4. Start the gateway

From the `api-gateway` clone:

    docker compose up -d --build

It listens on `http://localhost:8080`. Route files are copied into the image and merged when the gateway starts, so it must be rebuilt after a route is changed — restarting is not enough.

### A helper for reading status codes

Windows PowerShell 5.1 throws an exception on `401`, `403` and `409` instead of returning the response, which makes the checks below hard to read. This function prints the status code and the body for both outcomes, and every one-line check in this document uses it.

    function Invoke-Check { param($Method, $Uri, $Headers, $Body)
      try {
        $r = Invoke-WebRequest -Method $Method -Uri $Uri -Headers $Headers -Body $Body -ContentType "application/json" -UseBasicParsing
        "{0} {1}" -f $r.StatusCode, $r.Content
      } catch {
        "{0} {1}" -f $_.Exception.Response.StatusCode.value__, $_.Exception.Message
      }
    }

## 1. API Gateway

Weeks 43 Task 01 (routing) and Task 02 (authorization). The routes live in the `api-gateway` clone, in `src/Configuration/ocelot.channel-service.json`. A copy is in [`gateway/`](gateway/) so they can be read without that clone.

### Design decisions

**Routes are written in their own file, not in the generated one.** The gateway merges every `ocelot.*.json` in `src/Configuration` into `ocelot.json` when it starts, and that generated file is overwritten. Channel Service's routes are in `ocelot.channel-service.json`, which is the file the gateway's own README says to edit.

**Every route requires a token.** `AuthenticationOptions` names the `Bearer` scheme on all seven routes, including the read-only ones. Nothing about a channel is public: who exists, what they are called and who belongs to them are all answers that should require an authenticated caller.

**Identity is forwarded as a header, not as a path parameter.** The assignment offers both. The header approach was chosen because the service's own endpoints read `X-UserId`, and they behave identically whether the header arrives from the gateway or from a direct call during a test. Path transformation would have made the downstream address differ depending on who called it, and would have put the user's identity in a URL that ends up in logs.

**Clients are checked on scope, services on role.** A client's token carries `scope`, either `channel.read` or `channel.write`, and the matching routes name it in `AllowedScopes`. A service's token carries `role: internal-service`, and the membership route names it in `RouteClaimsRequirement` while leaving `AllowedScopes` empty.

The two mechanisms are not interchangeable. The membership endpoint exists for other services, and a client's token must be refused there even though it is perfectly valid. A scope check cannot express that, because the client's token does carry a scope. A role requirement can, because the client's token carries no role.

**Scope follows the action, not the resource.** Reading uses `channel.read`; creating, updating, deleting and joining use `channel.write`. Joining a channel changes stored state, so it belongs with the writes even though it reads like a lookup.

**Two routes carry `Priority: 2`.** `/channels/me` collides with `/channels/{id}`, and `/channels/{channelId}/members/me` collides with `/channels/{channelId}/members/{userId}`: in both pairs the literal word `me` also matches the placeholder. Priority decides which route wins, and the literal one has to.

**The downstream host is `host.docker.internal`.** The gateway runs in a container, where `localhost` means the gateway itself. The service publishes port 8000 on the host, so `host.docker.internal:8000` is how the gateway reaches it.

### The routes

One row per route. "Requires" is what the token must carry; "Forwards" is the header the gateway sets from a validated claim after removing whatever the client sent.

| Key | Upstream | Downstream | Requires | Forwards |
| --- | --- | --- | --- | --- |
| `channels-list` | `GET /channels` | `GET /channels` | scope `channel.read` | — |
| `channels-get` | `GET /channels/{id}` | `GET /channels/{id}` | scope `channel.read` | — |
| `channels-mine` | `GET /channels/me` | `GET /channels/user/me` | scope `channel.read` | `X-UserId` from `sub` |
| `channels-membership` | `GET /channels/{channelId}/members/{userId}` | same | role `internal-service` | `X-Role` from `role` |
| `channels-create` | `POST /channels` | `POST /channels` | scope `channel.write` | `X-UserId` from `sub` |
| `channels-join` | `POST /channels/{channelId}/members/me` | same | scope `channel.write` | `X-UserId` from `sub` |
| `channels-modify` | `PUT`, `DELETE /channels/{id}` | same | scope `channel.write` | — |

### Running and verifying

With the service and the gateway up, as described above. In PowerShell, using the `Invoke-Check` helper.

Create a channel to join, directly against the service, owned by somebody else:

    $owner = [guid]::NewGuid().ToString()
    $channel = Invoke-RestMethod -Method Post -Uri http://localhost:8000/channels -Headers @{ "X-UserId" = $owner } -ContentType "application/json" -Body '{ "name": "gateway-check", "description": "Checking the gateway routes" }'

Ask the gateway's token faucet for two tokens. The subject has to be a GUID, because the service refuses an `X-UserId` it cannot parse as one:

    $joiner = [guid]::NewGuid().ToString()
    $write = (Invoke-RestMethod -Method Post -Uri http://localhost:8080/faucet -ContentType "application/json" -Body (@{ claims = @{ sub = $joiner; scope = "channel.write" } } | ConvertTo-Json)).value
    $read = (Invoke-RestMethod -Method Post -Uri http://localhost:8080/faucet -ContentType "application/json" -Body (@{ claims = @{ sub = [guid]::NewGuid().ToString(); scope = "channel.read" } } | ConvertTo-Json)).value

Then the four cases the assignment asks for:

    Invoke-Check Post "http://localhost:8080/channels/$($channel.id)/members/me" @{} $null
    Invoke-Check Post "http://localhost:8080/channels/$($channel.id)/members/me" @{ Authorization = "Bearer not-a-real-token" } $null
    Invoke-Check Post "http://localhost:8080/channels/$($channel.id)/members/me" @{ Authorization = "Bearer $read" } $null
    Invoke-Check Post "http://localhost:8080/channels/$($channel.id)/members/me" @{ Authorization = "Bearer $write" } $null

One row per case, in the order above.

| Case | Expected | Who refuses it |
| --- | --- | --- |
| No token | `401` | The gateway's authentication. The request never reaches the service |
| An invalid token | `401` | The same. The signature does not hold |
| A valid token carrying `channel.read` | `403` | The gateway's `AllowedScopes`. The token is genuine but the scope is not enough |
| A valid token carrying `channel.write` | `201`, with `role: Member` | Nobody. It goes through |

Finally, that the identity in the database is the one from the token and not one the client supplied:

    Invoke-Check Get "http://localhost:8000/channels/$($channel.id)/members/$joiner" @{ "X-Role" = "internal-service" } $null

It answers `200` with `isMember: true` and `role: Member`. The joiner's id was never sent as data by the caller: it was a claim inside a signed token, which the gateway validated, read and placed in `X-UserId` itself.

## 2. Reliability

Week 44 Task 01 (identify failure points) and Task 02 (implement measures).

The nine failure points, and the measures built on top of them, are in [failure points](../apps/channel-microservice/failure-points.md). Task 01 asked for them to be noted in the microservice's own directory, so that is where they live. What follows is the decision behind the measures and how to see them work.

### Design decisions

**The service has one out-of-process dependency that matters: the broker.** The database runs in memory inside the service today, and no synchronous call is made to any other microservice — the Messaging Service calls this one, never the reverse. There is therefore no outbound HTTP call to protect, and RabbitMQ is where the risk sits.

**Three findings were addressed together**, because all three concern the same single publish inside `POST /channels`: that a broker outage fails the request after the channel is already stored, that nothing in the service chose a timeout, and that nothing is retried.

**Timeout and retry live in `EasyNetQMessageClient`.** How long a publish may take, and how often it is worth trying again, are properties of the transport. No caller should have to know them, so they belong in the adapter that wraps EasyNetQ, not in the service layer.

**The fallback lives in `ChannelAppService`.** Whether a channel may exist without anyone being told about it is a question about the business, not about RabbitMQ. The service layer is the first layer that can answer it.

**Timeout: one second per attempt.** Before the change, a publish to a stopped broker took eleven seconds — EasyNetQ's own limit, not a number this service had chosen. A publish to a healthy broker completes in well under a millisecond.

**Retry: two retries, 200 ms and 400 ms apart.** The outage that was measured lasted under a minute and healed by itself. A short exponential backoff covers exactly that case.

**Fallback: a `try`/`catch`, not Polly's fallback strategy.** Polly's fallback supplies a replacement value, and a publish returns none. What is needed here is to log the loss and let the caller have the channel that was in fact created.

**Not a circuit breaker.** Three attempts over roughly four seconds is a cost this service can carry. A breaker earns its place when outages are long and traffic is high, and neither has been observed.

**What is still wrong, and stated as such.** The event is still lost — the caller no longer sees a failure, and the loss is written to the log rather than passing silently, but no other service learns about the channel. The fix is an outbox: store the event in the same database operation as the channel, and publish it from a background process once the broker is reachable. That removes the write to two places rather than softening its consequences.

### Running and verifying

With the service up, as described above. The channel name must be different in each call, because a repeated name returns `409`.

Stop the broker:

    docker compose stop rabbitmq

Create a channel and time it:

    Measure-Command { Invoke-RestMethod -Method Post -Uri http://localhost:8000/channels -Headers @{ "X-UserId" = [guid]::NewGuid().ToString() } -ContentType "application/json" -Body '{ "name": "outage-check", "description": "Created while the broker is down" }' }

It takes about 4.4 seconds and succeeds. Before the measures it took 11 seconds and returned `500`.

See the retries and the fallback in the log:

    docker compose logs channel-service --tail 10

Three lines are the point:

    Publish failed, retrying in 00:00:00.2000000. Attempt 2 of 3.
    Publish failed, retrying in 00:00:00.4000000. Attempt 3 of 3.
    Channel ... was created but ChannelCreated could not be published

Start the broker again and wait a few seconds for its health check:

    docker compose start rabbitmq

Create another channel and time it:

    Measure-Command { Invoke-RestMethod -Method Post -Uri http://localhost:8000/channels -Headers @{ "X-UserId" = [guid]::NewGuid().ToString() } -ContentType "application/json" -Body '{ "name": "recovery-check", "description": "Created after the broker came back" }' }

It takes about 0.14 seconds, and the log shows `Received ChannelCreated` from the handler, which is the event completing its round trip through RabbitMQ.

The fallback also has a unit test, `CreateAsync_CreatesTheChannel_WhenPublishingFails`, which uses a message client that always throws.

## 3. Security

Week 45 Task 01 (east/west security) and Task 02 (HashiCorp Vault integration).

### Design decisions — east/west

**This service is the source of truth for membership, so other services have to be able to ask it.** `GET /channels/{channelId}/members/{userId}` answers whether a user belongs to a channel and with which role. The Messaging Service needs that answer before accepting a message into a channel.

**The endpoint is for services, not for clients.** It requires an `X-Role` header with the value `internal-service` and returns `403` without one. A client's token is refused even though it is valid, because it carries a scope and no role. Why that distinction is expressed as a role rather than a scope is explained in [section 1](#1-api-gateway).

**The service trusts a header it cannot verify.** `X-Role` and `X-UserId` are plain strings. The service has no way of telling whether they came from a gateway that validated a token or from somebody who typed them into a terminal. What makes them trustworthy is that the gateway removes whatever the client sent before setting them from validated claims — and that the service is not reachable except through the gateway.

The second half of that is not true in this local setup: port 8000 is published on the host, so the service can be called directly. A real deployment has to close that path, by keeping the service on an internal network with only the gateway exposed. The `403` on a direct call without `X-Role` is a guard, not a substitute.

### Design decisions — Vault

**The broker credentials are not in this repository.** They live in Vault under `secret/channel-service`, and the service reads them at startup. Before this change, the username and password sat in two places in version control: `appsettings.json` and `docker-compose.yml`.

**The host name stayed in ordinary configuration.** `localhost` in `appsettings.json`, `rabbitmq` in `docker-compose.yml`. A host name is not a secret, and moving it into Vault would have made the service harder to run without making it safer.

**The service gets a scoped, read-only token — never the root token.** The policy `channel-service-read` grants `read` on exactly one path, `secret/data/channel-service`. The token is created with `-no-default-policy`, so it carries nothing beyond that. The root token is for administration.

**The token reaches the service as an environment variable.** `VAULT_TOKEN`, supplied from `.env`, which is in `.gitignore` and must stay there. A token in a configuration file would put the secret back in version control, one level removed.

**The read is synchronous and happens before the host is built.** `VaultSecretReader.ReadMessagingCredentials` runs in `Program.cs` before `builder.Build()`, because the messaging client needs the credentials in order to be registered. There is no host yet, and so nothing to `await` into.

**There is no fallback.** If Vault is the named source and it is unreachable, sealed, or refuses the token, the service does not start. A fallback would mean a second copy of the credentials somewhere outside Vault, which is the thing this was meant to remove.

**Vault is not the only source, and the service is told which one to use.** `Messaging:CredentialsSource` names it, and the only two values it accepts are `Vault` and `Configuration`. Under Docker Compose it is `Vault`, as described here. In Kubernetes it is `Configuration`, and the credentials arrive as environment variables that the Deployment projects from a Secret the RabbitMQ cluster operator generated. The setting is required: a missing or misspelt value stops the service rather than letting it pick a source nobody intended. Neither source puts the credentials in version control, which is what week 45 was about.

**A service that is already running keeps working while Vault is sealed.** It read the secret once and holds it in memory. The task text expects requests to fail while Vault is sealed; that holds for a service that reads the secret on every request, not for one that reads it at startup — which the same task text asks for. The failure surfaces on the next start, and that is the behaviour this service has.

### Running and verifying — east/west

With the service and the gateway up. Create a channel and note a user who is a member of it:

    $owner = [guid]::NewGuid().ToString()
    $channel = Invoke-RestMethod -Method Post -Uri http://localhost:8000/channels -Headers @{ "X-UserId" = $owner } -ContentType "application/json" -Body '{ "name": "east-west-check", "description": "Checking the internal endpoint" }'

Ask the faucet for a client token and a service token:

    $client = (Invoke-RestMethod -Method Post -Uri http://localhost:8080/faucet -ContentType "application/json" -Body (@{ claims = @{ sub = $owner; scope = "channel.read" } } | ConvertTo-Json)).value
    $service = (Invoke-RestMethod -Method Post -Uri http://localhost:8080/faucet -ContentType "application/json" -Body (@{ claims = @{ sub = "messaging-service"; role = "internal-service" } } | ConvertTo-Json)).value

Four calls:

    Invoke-Check Get "http://localhost:8080/channels/$($channel.id)/members/$owner" @{} $null
    Invoke-Check Get "http://localhost:8080/channels/$($channel.id)/members/$owner" @{ Authorization = "Bearer $client" } $null
    Invoke-Check Get "http://localhost:8080/channels/$($channel.id)/members/$owner" @{ Authorization = "Bearer $service" } $null
    Invoke-Check Get "http://localhost:8000/channels/$($channel.id)/members/$owner" @{} $null

One row per call, in the order above.

| Call | Expected | Why |
| --- | --- | --- |
| Through the gateway, no token | `401` | Authentication refuses it before any routing |
| Through the gateway, client token | `403` | The token is valid, but `RouteClaimsRequirement` wants `role: internal-service` and the token has no role |
| Through the gateway, service token | `200` with `isMember: true` and `role: Admin` | The gateway sets `X-Role` from the validated claim |
| Straight to the service, no `X-Role` | `403` | The service's own guard. This is what a call that bypassed the gateway looks like |

### Running and verifying — Vault

**An invalid token is refused.** Ask Vault for the secret with a token that is not real:

    Invoke-Check Get "http://localhost:8200/v1/secret/data/channel-service" @{ "X-Vault-Token" = "hvs.not-a-real-token" } $null

It answers `403`.

**The service's own token reaches one path and no other.** Using the token from `.env`, read from `apps/channel-microservice`:

    $vault = ((Get-Content .env | Select-String "^VAULT_TOKEN=") -split "=", 2)[1]
    Invoke-Check Get "http://localhost:8200/v1/secret/data/channel-service" @{ "X-Vault-Token" = $vault } $null
    Invoke-Check Get "http://localhost:8200/v1/secret/data/some-other-service" @{ "X-Vault-Token" = $vault } $null

The first answers `200` with the credentials. The second answers `403`, because the policy names one path.

**The service's own token cannot write.** The same token, used to overwrite the secret:

    Invoke-Check Post "http://localhost:8200/v1/secret/data/channel-service" @{ "X-Vault-Token" = $vault } '{"data":{"Username":"intruder","Password":"intruder"}}'

It answers `403`. The policy grants `read` and nothing else.

**A sealed Vault stops the service from starting.** Vault's storage is a file, and the container comes up sealed every time it restarts:

    docker compose restart vault
    docker compose restart channel-service
    docker compose logs channel-service --tail 20

The log ends with the service refusing to start:

    System.InvalidOperationException: Vault is sealed. Unseal it with two of the unseal keys and start the service again.
       at ChannelService.Secrets.VaultSecretReader.ReadMessagingCredentials

Unseal Vault at `http://localhost:8200` with two keys and start the service again:

    docker compose restart channel-service

It comes up, and the secret is unchanged — Vault's `created_time` for `secret/channel-service` is the same as before the restart, so nothing was rewritten along the way.

## 4. Data Management

Week 46 Task 01 (saga workflow scenarios) and Task 02 (implement the saga pattern).

The design is in [saga: a user is banned](saga-user-ban.md): the participants, the order of the steps, the happy path, the failure paths, what cannot be undone, and why the saga is orchestrated rather than choreographed. It is not repeated here. What follows is what exists in code, and how to see it work.

### Design decisions

**Orchestration, not choreography.** The ban has a strict order — the user must be banned before their calls are cut, and their calls before their memberships are removed — and a failure part of the way through has to undo earlier steps in reverse. With choreography that order lives nowhere: each service reacts to the previous event, and no single place can be read to find out what the workflow is. An orchestrator makes the order explicit in one class.

**Rebus was not used.** The assignment names it. This project already had a working messaging abstraction over EasyNetQ from week 38, with retry and timeout added in week 44, and adding a second message library would have meant two sets of conventions for exchanges, queues and serialisation in one service. The saga is implemented on the existing abstraction instead. The pattern is the subject of the assignment; the library is a means to it.

**The saga state is persisted, not held in memory.** `BanSagaState` is stored through `SagaContext`, a second `DbContext` separate from `ChannelContext`. A saga that lives only in memory forgets every workflow in flight when the process restarts, and a half-finished ban is exactly the state that must survive a restart.

**Each step is guarded against being handled twice.** A message broker delivers at least once, so the same event can arrive again. Each handler checks the saga's recorded step before acting, so a repeated event changes nothing.

**Removed memberships are recorded before they are removed.** `RemovedMembership` stores which channels the user belonged to and with which role. Without that record the compensating action has nothing to restore: the information only exists in the rows that are about to be deleted.

**One step has no compensation, and one needs none.** Terminating a call cannot be undone — the call is over. Posting removal notices is the last step, so nothing follows it that could fail and require it to be rolled back. The difference matters: the first is a limit of the world, the second is a property of the order.

### What exists here, and what does not

This repository contains one of the four participants. User Management, Streaming and Messaging do not exist, so the saga cannot be run end to end on this machine. What can be verified is this service's two roles: as the orchestrator that drives the workflow, and as the participant that removes and restores memberships.

### Running and verifying

The saga is driven by messages, not by HTTP calls, so it is exercised by the test suite. From `apps/channel-microservice`, with the broker and an unsealed Vault up and the `channel-service` container stopped:

    docker compose stop channel-service
    dotnet test

Seven of the 26 tests are the saga's: four in `BanSagaOrchestratorTests` for the orchestrator, and three in `UserBanParticipantTests` for this service's own two steps.

That the wiring is real, and not only exercised in tests, shows in the service's startup log:

    docker compose up -d channel-service
    docker compose logs channel-service | Select-String "Subscribed to channel-service.(InitiateBan|UserBanned|RemoveUserFromChannels|RestoreChannelMemberships)" | Select-Object -Last 4

The filter names four of them, and `Select-Object -Last 4` keeps only the most recent startup — the container's log holds one set of subscription lines for every time it has started. Thirteen of the fifteen subscriptions in that log belong to the saga — every command and event in `Shared.Contracts` that carries a `SagaId`. The two that do not are `ChannelCreated` and `MessagePostedEvent`, which predate it. The service listens for all of them on the broker whether or not the other three services exist.

### A compensating action that had never run

`RestoreChannelMembershipsHandler` adds a member back to a channel that is already stored. Until December 2026 that operation failed against Entity Framework Core — the same fault described in [the service's README](../apps/channel-microservice/README.md#running-the-tests) — and no test noticed, because every saga test uses a fake repository that stores channels in a dictionary.

It is worth stating plainly: a compensating action that has only ever run against a fake has not been tested. The fault was found when a new feature happened to use the same code path, not by the tests that were meant to cover it.

## 5. Maintainability and decoupling

Week 47 Task 01 (a logging sidecar) and Task 02 (a GraphQL presentation layer).

Both are described in full in [the service's README](../apps/channel-microservice/README.md) — [Logging](../apps/channel-microservice/README.md#logging) and [GraphQL](../apps/channel-microservice/README.md#graphql). The decisions are summarised here with the commands that show them working.

### Design decisions — the logging sidecar

**The service knows nothing about where its logs go.** It writes to stdout. Neither its code nor its `appsettings.json` mentions Fluentd. Only `docker-compose.yml`, which wires the containers together, knows the sidecar exists — and all it says is that the service should start after it and keep Docker's default log driver. Shipping logs is a peripheral concern, and the point of the pattern is that it is not solved inside the service.

**Three departures from the assignment's example**, each forced by something that did not work:

`user: root` on the `fluentd` service, because Docker's log files are readable only by root while the Fluentd image runs as the user `fluent`.

`logging: driver: "local"` on the `fluentd` service, because without it Fluentd tails its own output: it writes to stdout, Docker stores that as JSON, and Fluentd reads it back and writes it again. The `local` driver stores its logs under a path the pattern does not match.

A `<parse>` block in `fluentd/fluent.conf` instead of `format json`, because the example takes the `time` field as the record's timestamp but expects a number, while Docker writes a string. Every record was stamped `1970-01-01` until the format was named.

**This is a node-level log agent, not a sidecar in the strict sense.** A sidecar runs alongside one service and sees only that service. This one mounts the host's log directory, so it collects from every container on the machine. That is what the assignment's example produces, and the difference is worth knowing.

### Design decisions — the GraphQL layer

**It runs inside this service, not as a separate one.** The assignment's objective describes a new service, while its requirements say to add a presentation layer to this microservice and reuse its service layer. Both cannot hold: reusing the service layer means running in the same process. The requirements were followed.

**Both presentation layers call `IChannelAppService`.** Neither can drift away from the other's behaviour, because there is only one place where the behaviour is.

**They do not expose the same surface, and that is the point.** GraphQL has a `members` field that the REST interface has no equivalent for: over REST the same answer takes two calls, and the second does not exist. In the other direction, `query { channels { name } }` returns names and nothing else, where `GET /channels` always sends the whole object.

**What this is not.** A backend-for-frontend in the strict sense is its own deployable unit with its own release cycle, calling the services it aggregates over the network. What is here is a second presentation layer inside one service. It shows the shaping a backend-for-frontend does, but not the independence.

### Running and verifying — the sidecar

With everything up. Create a channel so there is something to log:

    Invoke-RestMethod -Method Post -Uri http://localhost:8000/channels -Headers @{ "X-UserId" = [guid]::NewGuid().ToString() } -ContentType "application/json" -Body '{ "name": "sidecar-check", "description": "Something for the sidecar to collect" }'

Then look at what the sidecar collected:

    docker compose logs fluentd | Select-String "sidecar-check"

The record carries the originating container in its tag, the line itself in `log`, and whether it came from stdout or stderr in `stream`.

**If nothing comes back, wait a minute and create another channel under a different name.** Fluentd discovers a log file on a refresh that runs about once a minute, and starts tailing it at the end. Everything written between the file appearing and its being discovered is never collected.

This only bites when the container is created anew — after `docker compose up --build`, or after a `down` — because that gives it a new id and therefore a new log file. A container that is merely restarted keeps both, and Fluentd is already tailing it, so its lines are collected at once.

It is a property of the pattern rather than a fault in the configuration, and it was visible the first time this was set up: a channel created 33 seconds too early never reached Fluentd.

### Running and verifying — GraphQL

Open `http://localhost:8000/graphql` in a browser. It serves Nitro, HotChocolate's query editor.

Create a channel with two members first, so there is something to query — create it as one user, then join as another:

    $owner = [guid]::NewGuid().ToString()
    $channel = Invoke-RestMethod -Method Post -Uri http://localhost:8000/channels -Headers @{ "X-UserId" = $owner } -ContentType "application/json" -Body '{ "name": "graphql-check", "description": "Two members to query" }'
    Invoke-Check Post "http://localhost:8000/channels/$($channel.id)/members/me" @{ "X-UserId" = [guid]::NewGuid().ToString() } $null

Then run this in Nitro, with the channel's id:

    query {
      channel(id: "paste-the-id-here") {
        name
        memberCount
        members { userId role joinedAt }
      }
    }

It returns both members in one request, one `Admin` and one `Member`. The same answer over REST takes two calls, and the second one does not exist.

Asking for less returns less:

    query { channels { name } }

That returns names only, where `GET /channels` always sends the whole object.