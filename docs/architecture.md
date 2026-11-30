# Architecture

Detailed internal architecture of the IEC 60870-5-104 Simulator.

```mermaid
flowchart LR
    subgraph Clients
        SCADA["IEC 104 Client / SCADA<br/>(TCP 2404)"]
        BROWSER["Browser<br/>(HTTP 4200 / 4300)"]
        RESTCLIENT["REST Client<br/>(HTTP 8080)"]
    end

    subgraph Simulator["IEC 60870-5-104 Simulator (.NET)"]
        subgraph API["API Layer"]
            CTRL["REST Controllers<br/>(DataPoints, Scenarios, Engine)"]
            HUB["SignalR Hub<br/>/hubs/simulation"]
            HEALTH["Health Checks<br/>/health/live · /health/ready"]
            ENGINE["Simulation Engine"]
        end
        subgraph Infra["Infrastructure Layer"]
            IEC["Iec104Service<br/>(lib60870.NET server)"]
            CYCLIC["Cyclic Simulation Service"]
            SCEN["Scenario Service"]
            CMD["Command Handler"]
        end
        REGISTRY["Datapoint Registry<br/>(measures, in-memory)"]
        DOMAIN["Domain Layer<br/>(datapoint model, simulation modes, registry)"]
        CONFIG[("SimulationOptions.json")]
    end

    UI["Angular Web UI"]

    SCADA <-->|"IEC 60870-5-104"| IEC
    BROWSER --> UI
    UI -->|REST| CTRL
    UI <-->|WebSocket| HUB
    RESTCLIENT --> CTRL

    CTRL --> ENGINE
    ENGINE --> REGISTRY
    ENGINE --> CYCLIC
    ENGINE --> SCEN
    CYCLIC --> REGISTRY
    SCEN --> REGISTRY
    IEC --> CMD
    CMD --> REGISTRY
    REGISTRY --> IEC
    CYCLIC -.->|push updates| HUB
    SCEN -.->|scenario status| HUB
    CONFIG --> ENGINE
    Infra --> DOMAIN
    API --> DOMAIN
```

## Layers

- **API Layer** (`src/IEC60870-5-104-simulator.API`) — REST controllers, SignalR hub, health checks, and the simulation engine orchestration
- **Infrastructure Layer** (`src/IEC60870-5-104-simulator.Infrastructure`) — IEC 104 server (lib60870.NET), cyclic simulation, scenario execution, command handling
- **Domain Layer** (`src/IEC60870-5-104-simulator.Domain`) — datapoint model, simulation mode logic, the `DatapointRegistry` that owns measures, and `Iec104ConfigurationService`, which holds the configured commands. No package dependencies.

## Datapoint ownership

`DatapointRegistry` is the single owner of measure datapoints: it holds the address uniqueness
rule and the value typing rule. Readers get live references; every write goes through a registry
method.

Commands are held separately by `Iec104ConfigurationService`, because they have disjoint callers
(the command handler) and the two halves have no shared write path.

## Value typing

`IecValueFactory.FromNumber` is the single place that turns a computed number into an
`IecValueObject` for a given type: step positions round to the nearest position, scaled values
truncate to `int`, short-float and normalized measurements keep the `float`. Everything that
needs a value from a number — the simulation strategies, profiles, and scenario steps — goes
through it, so a type's numeric representation cannot drift between call sites.

Mapping a value to a lib60870 `InformationObject` happens in one place too,
`ObjectFactory.Wrap`, which is the only type-to-template switch.
