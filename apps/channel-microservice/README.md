# Channel Service

Part of the Bizcord platform. Owns channels and channel membership,
and is the source of truth for who may read and write in a channel.

## Running with Docker Compose

Starts RabbitMQ, HashiCorp Vault, a Fluentd logging sidecar and the service together. The service waits for RabbitMQ to pass its health check, and reads its messaging credentials from Vault at startup. See "Secrets" below for what Vault needs before the first run, and "Logging" for what the sidecar does.

    docker compose up -d --build

- REST API: http://localhost:8000
- GraphQL: http://localhost:8000/graphql
- RabbitMQ management UI: http://localhost:15672 (guest / guest)
- Vault UI: http://localhost:8200
- Collected logs: `docker compose logs fluentd`

Stop everything again:

    docker compose down

Do not use `docker compose down -v`. That deletes the `vault-data` volume, and with it every secret and the initialisation itself.

## Secrets

The RabbitMQ username and password are not in this repository. They live in Vault under `secret/channel-service`, and the service reads them at startup. The host name stays in ordinary configuration — `localhost` in `appsettings.json`, `rabbitmq` in `docker-compose.yml` — because a host name is not a secret.

Where they come from is named by `Messaging:CredentialsSource`, which must be `Vault` or `Configuration`. `appsettings.json` sets it to `Vault`, so running locally and under Docker Compose works as described below. The Kubernetes Deployment in `kubernetes/deployment.yml` sets it to `Configuration` instead, and supplies `Messaging__Username` and `Messaging__Password` from the Secret that the RabbitMQ cluster operator generated. A missing or unknown value stops the service.

### First-time setup

Vault starts empty and sealed.

1. Open http://localhost:8200 and initialise it with 3 key shares and a threshold of 2. Save the unseal keys and the root token somewhere outside this repository. They are shown once.
2. Unseal with two of the keys and sign in with the root token.
3. Create the secret, a read-only policy and a scoped token:

       docker compose exec vault sh
       vault login
       vault secrets enable -path=secret kv-v2
       vault kv put secret/channel-service Username=guest Password=guest
       printf 'path "secret/data/channel-service" { capabilities = ["read"] }' | vault policy write channel-service-read -
       vault token create -policy=channel-service-read -no-default-policy -ttl=1h
       exit

4. Put the token from the last command in a file named `.env` next to `docker-compose.yml`:

       VAULT_TOKEN=hvs.your-token-here

   `.env` is ignored by git and must stay that way. The root token is for administration and must never be given to the service.

### Every time

Vault is sealed again whenever its container restarts. Unseal it at http://localhost:8200 before starting the service.

The application token expires. Create a new one with the `vault token create` command above and update `.env`.

### When Vault is unavailable

When Vault is the named source, the service does not start. There is no fallback, and that is deliberate: a fallback would mean a copy of the credentials somewhere outside Vault, which is what this is meant to remove.

A service that is **already running** keeps working while Vault is sealed, because it read the secret once at startup and holds it in memory. The task text says requests should fail while Vault is sealed; that holds for a service that reads the secret on every request, not for one that reads it at startup, which is what the same task text asks for. The failure shows up on the next start.

## Logging

The service writes its logs to stdout and knows nothing about where they go from there. A Fluentd sidecar collects them.

Docker stores each container's stdout as a JSON file under `/var/lib/docker/containers`. The `fluentd` service mounts that directory read-only, tails the files, and writes what it finds to its own stdout, standing in for a central log system. Neither the service's code nor its `appsettings.json` mentions Fluentd. Only `docker-compose.yml`, which wires the containers together, knows the sidecar exists — and all it says there is that the service should start after it and keep Docker's default log driver. That is the point of the pattern: shipping logs is a peripheral concern, and the service is not the place where it is solved.

See what the sidecar collected:

    docker compose logs fluentd

Each record carries the originating container in its tag, the line itself in `log`, and whether it came from stdout or stderr in `stream`.

### Three departures from the assignment's example

`user: root` on the `fluentd` service. Docker's log files are readable only by root, and the Fluentd image runs as the user `fluent`.

`logging: driver: "local"` on the `fluentd` service. Without it Fluentd tails its own log file: it writes to stdout, Docker stores that as JSON, Fluentd reads it back and writes it again. The `local` driver stores logs under a path the `*/*.log` pattern does not match, and `docker compose logs fluentd` keeps working.

A `<parse>` block in `fluentd/fluent.conf` instead of `format json`. The example takes the `time` field as the record's timestamp but expects a number, while Docker writes a string. Every record was stamped `1970-01-01` until the format was named explicitly.

### What this is, and what it is not

A sidecar in the strict sense runs alongside one service and sees only that service. This one mounts the host's log directory, so it collects from every container on the machine, RabbitMQ and Vault included. It is closer to a node-level log agent than to a sidecar. That is what the assignment's example produces, and it is worth knowing the difference.

A new container's log file is discovered on a refresh that runs about once a minute, and tailing then starts at the end of the file. Lines written between a container starting and its file being discovered are not collected. That was visible the first time the service was restarted under the sidecar: the channel created 33 seconds too early never reached Fluentd.

## Running the tests

Unit tests run on their own. The integration test boots the service through `WebApplicationFactory`, so it needs everything the service needs: a running broker, an unsealed Vault, and a token. In PowerShell:

    docker compose up -d rabbitmq vault
    $env:VAULT_TOKEN = "hvs.your-token-here"
    dotnet test

Stop the `channel-service` container first if it is running. It shares the subscription id with the test and will consume the test's messages.

The integration test can fail the first time it runs against a broker that was just created, with `No ChannelActivityUpdatedEvent received within 00:00:05`. The test publishes its message as soon as the service has started, and a message published before the queue and its binding exist goes nowhere. Run it again: the queues are there the second time.

Visual Studio's Test Explorer cannot run the integration test unless Visual Studio itself was started with `VAULT_TOKEN` in its environment. A variable set in a PowerShell window afterwards is not inherited, and the test fails with the service unable to start. Run `dotnet test` from the window that holds the token instead.

`ChannelRepositoryTests` use a real `ChannelContext` rather than a fake, and read the result back through a context of their own, whose change tracker is empty. That is deliberate: a fake repository is a dictionary and cannot reproduce how Entity Framework Core decides whether an object is new. Adding a member to a channel that was already stored failed for that reason, and no test could notice, because no test went through Entity Framework Core on that path.

## Running locally

Requires RabbitMQ on localhost:5672 and an unsealed Vault on localhost:8200. In PowerShell:

    $env:VAULT_TOKEN = "hvs.your-token-here"
    dotnet run --project src/ChannelService

## Running on Kubernetes

The manifests are in `kubernetes/`. They were written for the local cluster Docker Desktop creates with the Kubeadm provisioner, which shares its image store with Docker: the image is built locally and never pushed to a registry.

| File | What it creates |
| --- | --- |
| `rabbitmq.yml` | A `RabbitmqCluster`. The operator turns it into a StatefulSet, services, a disk, and a Secret with generated credentials |
| `deployment.yml` | This service, one replica, taking those credentials from that Secret |
| `service.yml` | A ClusterIP service in front of it, port 80 to the container's 8080 |
| `headlamp-reader.yml` | A read-only account for the Headlamp dashboard. A separate exercise, not part of the service |

The RabbitMQ cluster operator has required cert-manager since its version 2.20.0, which the upstream quickstart URL does not mention: without it the operator's pod waits forever for a certificate that nothing issues. Install both, pinned:

    kubectl apply -f https://github.com/cert-manager/cert-manager/releases/download/v1.21.1/cert-manager.yaml
    kubectl -n cert-manager rollout status deployment/cert-manager-webhook --timeout=180s
    kubectl apply -f "https://github.com/rabbitmq/cluster-operator/releases/download/v2.23.3/cluster-operator.yml"
    kubectl -n rabbitmq-system rollout status deployment/rabbitmq-cluster-operator --timeout=180s

Then build the image and apply the manifests, from `apps/channel-microservice`:

    docker build -t channel-service:lab1 .
    kubectl apply -f kubernetes/rabbitmq.yml
    kubectl -n default rollout status statefulset/rabbitmq-server --timeout=300s
    kubectl apply -f kubernetes/deployment.yml
    kubectl apply -f kubernetes/service.yml
    kubectl -n default rollout status deployment/channel-service --timeout=180s

Reach it with a port-forward, which runs until it is stopped:

    kubectl -n default port-forward service/channel-service 8082:80

### One replica, and why

The service keeps its data in an in-memory database inside the process. A second replica would be a second database, and `GET /channels` would answer differently depending on which pod took the call. Scaling out needs a shared database first; until then the number stays at one.

## Endpoints

One row per endpoint. "Method" is the HTTP method, "Path" the address, and "Purpose" what the call does.

| Method | Path                            | Purpose                                                      |
| ------ | ------------------------------- | ------------------------------------------------------------ |
| GET    | /channels                       | List all channels                                            |
| GET    | /channels/{id}                  | Get a single channel                                         |
| GET    | /channels/user/me               | List channels the caller is a member of                      |
| GET    | /channels/{id}/members/{userId} | Whether a user is a member of a channel, and with which role |
| POST   | /channels                       | Create a channel                                             |
| POST   | /channels/{id}/members/me       | Join a channel as the caller                                 |
| PUT    | /channels/{id}                  | Update a channel                                             |
| DELETE | /channels/{id}                  | Delete a channel                                             |

Example:

    curl -X POST http://localhost:8000/channels \
      -H "Content-Type: application/json" \
      -d '{ "name": "general", "description": "General discussion" }'

### Caller identity

`GET /channels/user/me` needs an `X-UserId` header holding the caller's id, and returns `401` without it. `POST /channels` reads the same header and records the caller as an `Admin` member of the new channel; without the header the channel is still created, but with no members.

`POST /channels/{id}/members/me` reads the same header and adds the caller to the channel as a `Member`. It returns `401` without a usable header, `404` when the channel does not exist, and `409` when the caller is already a member. There is no endpoint for adding somebody else: a membership can only be created by the person it belongs to, or by whoever creates the channel.

An API gateway in front of this service is expected to populate that header from a validated token and to strip whatever the client sent. A direct call to this service bypasses that, so a real deployment must keep the service unreachable except through the gateway.

### Internal endpoints

`GET /channels/{id}/members/{userId}` is meant for other services, not for clients. It needs an `X-Role` header with the value `internal-service` and returns `403` without one.

An API gateway sets that header from a `role` claim in the caller's token and removes whatever the client sent, in the same way it sets `X-UserId`. A client's own token is refused even though it is valid, because it carries a scope rather than a role.

## GraphQL

Alongside the REST API the service exposes a GraphQL endpoint at `/graphql`. Opening it in a browser serves Nitro, HotChocolate's query editor.

    http://localhost:8000/graphql

Both presentation layers call the same service layer, `IChannelAppService`, so neither can drift away from the other's behaviour.

### What the schema offers

| Field | Kind | What it does |
| --- | --- | --- |
| `channels` | Query | Every channel |
| `channel(id)` | Query | One channel |
| `channelsForUser(userId)` | Query | The channels a user belongs to |
| `createChannel(input)` | Mutation | Creates a channel, with the creator as an `Admin` member |

A channel also has a `members` field, which the REST API has no equivalent for:

    query {
      channel(id: "...") {
        name
        memberCount
        members { userId role joinedAt }
      }
    }

Over REST the same answer takes two calls, and the second one does not exist. `GET /channels/{id}/members/{userId}` answers for one user at a time, and `ChannelDto` carries only a count. Here the members are fetched in the same request, and only when the query asks for them.

The reverse holds as well. `query { channels { name } }` returns names and nothing else, where `GET /channels` always sends the whole DTO.

### Why it lives in this service

The assignment's objective describes a new service, while its requirements say to add a presentation layer to this microservice and to reuse its service layer. Both cannot hold: reusing the service layer means running in the same process. The requirements were followed.

A backend-for-frontend in the strict sense is its own deployable unit, with its own release cycle, calling the services it aggregates over the network. What is here is a second presentation layer inside one service. It demonstrates the shaping a backend-for-frontend does, but not the independence.

## Structure

    src/ChannelService/         service code
    src/ChannelService.Shared/  this service's outward contract (DTOs)
    src/Shared.Contracts/       events shared across the system
    tests/                      unit, repository, contract and integration tests
    kubernetes/                 manifests for running it on a local cluster