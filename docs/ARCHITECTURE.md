# MiniRedis Architecture

> **Status:** Phase 0 (design). This document is updated as each phase lands.
> Anything marked *planned* is not implemented yet.

## 1. Overview

MiniRedis is an educational, Redis-inspired, in-memory key-value server written in
C# on .NET 10. It speaks a **subset of RESP2** over TCP, so the standard `redis-cli`
can talk to it for the commands we support.

It is **not** a drop-in replacement for Redis. Whenever our behaviour or internals
differ from real Redis, the docs say so explicitly.

## 2. Requirements

### 2.1 Functional requirements

| Area | Requirement | Phase |
|---|---|---|
| Keyspace | `SET` (with `NX`/`XX`), `GET`, `DEL`, `EXISTS`, `KEYS pattern` (glob `*`, `?`; `[..]` stretch) | 1 |
| Data types | Strings: `APPEND`. Lists: `LPUSH`, `RPUSH`, `LPOP`, `RPOP`, `LRANGE`, `LLEN`. Sets: `SADD`, `SREM`, `SMEMBERS`, `SISMEMBER`. Hashes: `HSET`, `HGET`, `HDEL`, `HGETALL`. `TYPE`. `WRONGTYPE` errors | 2 |
| Expiration | `EXPIRE`, `PEXPIRE`, `TTL`, `PTTL`, `PERSIST`, `SET ... EX/PX`; lazy + active expiry | 3 |
| Networking | TCP server, many concurrent clients, inline (line-based) commands, `PING`, `ECHO`, `QUIT` | 4 |
| Protocol | RESP2 requests and replies, pipelining, protocol error handling, `redis-cli` works | 5 |
| Concurrency | Every command is atomic with respect to every other command. `INCR`, `DECR`, `INCRBY`, `DECRBY` (atomic read-modify-write) | 6 |
| Persistence | Snapshot to disk (`SAVE`, on shutdown, periodic), load on startup, crash-safe file replace, checksum. Append-only log is optional | 7 |
| Performance | BenchmarkDotNet micro-benchmarks, load tests, comparison with real Redis | 8 |
| Operations | Configuration (file/env/args), structured logging, Dockerfile, health check, README | 9 |

### 2.2 Non-functional requirements

| Quality | Requirement |
|---|---|
| **Correctness first** | Supported commands match the documented Redis behaviour (reply type, edge cases). Every deviation is documented. |
| **Atomicity** | A command is never observed half-applied by another client. |
| **Binary safety** | Keys and values are arbitrary bytes, not just UTF-8 text. |
| **Performance** | No fixed number is promised up front; Phase 8 measures it ([BENCHMARKS.md](BENCHMARKS.md)). Target: single-key operations well under 1 ms on localhost, met: p99 0.7–0.9 ms at 50 connections, about 210k req/s without pipelining. The comparison with real Redis waits for Docker. |
| **Memory** | Measured in Phase 8: 143 bytes for a small string key, 1,351 for a 10-field hash ([DATABASE_INTERNALS.md §6](DATABASE_INTERNALS.md)). |
| **Durability** | Point-in-time snapshots: writes after the last snapshot can be lost (same trade-off as Redis RDB). A crash *during* a snapshot must never corrupt the previous snapshot. |
| **Robustness** | Malformed or oversized input leads to an error reply or a closed connection, never a crashed server. |
| **Security** | No AUTH, no TLS. Binds to `127.0.0.1` by default. Never expose it to the internet. |
| **Testability** | Core logic is testable without sockets, threads or the real clock. |
| **Portability** | Runs on Windows, Linux and in Docker. |

## 3. High-level architecture

The process does three kinds of work, and the design keeps them apart:

1. **I/O work.** Many async *connection tasks* read bytes, parse commands and write replies.
   There is one task per client.
2. **Execution work.** One *command executor* loop runs commands **one at a time**
   against the database. **Only the executor touches the database.**
3. **Background work.** A timer posts "expire some keys" and "take a snapshot" jobs
   *into the same executor queue*, so they never race with commands.

This is the same idea as real Redis: network I/O can be concurrent, but command
execution is sequential (see [ADR-002](DESIGN_DECISIONS.md#adr-002-single-threaded-command-execution)).

### 3.1 Runtime components

```mermaid
flowchart LR
    subgraph clients["Clients"]
        cli["redis-cli"]
        app["Any RESP client"]
    end

    subgraph server["MiniRedis.Server process"]
        listener["TcpListener<br/>accept loop"]
        conn1["Connection task 1"]
        connN["Connection task N"]
        channel[["Command channel<br/>FIFO queue"]]
        executor["Command executor<br/>one command at a time"]
        timer["Background timer<br/>expiry + snapshot jobs"]
    end

    subgraph protocol["MiniRedis.Protocol"]
        parser["RESP parser"]
        writer["RESP writer"]
    end

    subgraph core["MiniRedis.Core"]
        dispatcher["Command dispatcher"]
        handlers["Command handlers<br/>SET, GET, LPUSH ..."]
        db[("Database<br/>keyspace + expires")]
    end

    subgraph persistence["MiniRedis.Persistence"]
        snapWriter["Snapshot writer"]
        snapReader["Snapshot loader"]
    end

    disk[("Snapshot file")]

    cli --> listener
    app --> listener
    listener --> conn1
    listener --> connN
    conn1 --> parser
    connN --> parser
    conn1 --> channel
    connN --> channel
    timer --> channel
    channel --> executor
    executor --> dispatcher
    dispatcher --> handlers
    handlers --> db
    executor --> snapWriter
    snapWriter --> disk
    disk --> snapReader
    snapReader --> db
    conn1 --> writer
    connN --> writer
```

### 3.2 Lifecycle of one request

```mermaid
sequenceDiagram
    participant C as Client
    participant T as Connection task
    participant P as RESP parser
    participant Q as Command channel
    participant E as Executor loop
    participant D as Dispatcher and Database
    participant W as RESP writer

    C->>T: bytes for SET user:1 alice
    T->>P: parse buffered bytes
    P-->>T: complete command, or need more bytes
    T->>Q: enqueue command plus reply promise
    Q->>E: dequeue in FIFO order
    E->>D: execute SET
    D-->>E: Reply OK
    E-->>T: complete the reply promise
    T->>W: serialize reply
    W-->>C: +OK
```

Key points:

- A TCP read can return **half a command or three commands at once**. The parser
  handles this ("framing", Phases 4–5).
- The connection task *awaits* the reply promise (`TaskCompletionSource<Reply>`),
  so one client's commands stay in order, while the executor serves other clients.

## 4. Projects and dependencies

### 4.1 Folder structure

Projects are created **just in time**, in the phase that needs them
([ADR-010](DESIGN_DECISIONS.md#adr-010-create-projects-just-in-time)).

```text
redisforge/
├── MiniRedis.slnx                 # solution (XML format, Phase 1)
├── Directory.Build.props          # shared build settings for every project
├── global.json                    # pins the .NET SDK version
├── README.md
├── docs/
│   ├── ARCHITECTURE.md            # this file
│   ├── DESIGN_DECISIONS.md        # ADRs: why we chose X over Y
│   ├── LEARNING_PATH.md           # prerequisites + links per phase
│   ├── DATABASE_INTERNALS.md      # data structures, expiry, memory
│   ├── PROTOCOL_SPECIFICATION.md  # supported RESP subset
│   └── BENCHMARKS.md              # methodology + results
├── src/
│   ├── MiniRedis.Core/            # Phase 1
│   ├── MiniRedis.Server/          # Phase 4
│   ├── MiniRedis.Protocol/        # Phase 4/5
│   └── MiniRedis.Persistence/     # Phase 7
├── tests/
│   └── MiniRedis.Tests/           # Phase 1 (unit), later integration
└── benchmarks/
    ├── MiniRedis.Benchmarks/      # Phase 8: BenchmarkDotNet + memory per key
    └── MiniRedis.LoadTest/        # Phase 8: TCP load generator (black box)
```

### 4.2 Module responsibilities

| Project | Owns | Must NOT know about |
|---|---|---|
| **MiniRedis.Core** | `Database` (keyspace + expiry metadata), `RedisKey`, value types (string/list/set/hash), command handlers, the command dispatcher, the `Reply` model, glob matching, expiry logic | Sockets, bytes on the wire, RESP, files, DI containers, logging frameworks |
| **MiniRedis.Protocol** | Parsing bytes into a command (argument list); serializing `Reply` into RESP bytes; protocol errors and limits | Sockets, the `Database`, files |
| **MiniRedis.Persistence** | Snapshot file format, writing and reading snapshots, checksums, crash-safe file replacement | Sockets, RESP |
| **MiniRedis.Server** | Generic Host, configuration, logging, `TcpListener`, connection lifecycle, the command executor loop, background timers, graceful shutdown. **Composition root**: the only place that wires everything together | Command semantics (it delegates to Core) |
| **MiniRedis.Tests** | Unit tests (Core, Protocol, Persistence), integration tests (real TCP), concurrency tests | — |
| **MiniRedis.Benchmarks** | BenchmarkDotNet micro-benchmarks (dispatcher, parser, writer, executors, snapshot), memory per key | — |
| **MiniRedis.LoadTest** | Load generator over TCP: closed and open loop, latency histogram, coordinated-omission correction | Every MiniRedis project: it only speaks RESP, so it can measure real Redis too |

### 4.3 Dependency flow

```mermaid
flowchart TD
    srv["MiniRedis.Server<br/>composition root"]
    proto["MiniRedis.Protocol"]
    pers["MiniRedis.Persistence"]
    coreP["MiniRedis.Core<br/>no project dependencies"]
    tests["MiniRedis.Tests"]
    bench["MiniRedis.Benchmarks"]

    srv --> proto
    srv --> pers
    srv --> coreP
    proto --> coreP
    pers --> coreP
    tests -.-> srv
    tests -.-> proto
    tests -.-> pers
    tests -.-> coreP
    bench -.-> srv
    bench -.-> pers
    bench -.-> proto
    bench -.-> coreP
    load["MiniRedis.LoadTest<br/>no project dependencies"]
    tests -.-> load
```

Rules:

1. **Every arrow points towards Core.** Core depends on nothing but the .NET base
   class library, so the most important logic is the easiest to test.
2. **No cycles.** For example, Persistence can never reference Server.
3. **Protocol → Core** exists only because the RESP writer needs the `Reply` model
   ([ADR-004](DESIGN_DECISIONS.md#adr-004-core-returns-a-protocol-neutral-reply-model)).
4. **Only Server** references `Microsoft.Extensions.Hosting`. Libraries stay host-agnostic.

## 5. Core components (planned)

| Component | Responsibility | Phase |
|---|---|---|
| `RedisKey` | Immutable, binary-safe key with value equality and hashing | 1 |
| `RedisObject` hierarchy | `RedisString`, `RedisList`, `RedisSet`, `RedisHash` | 1–2 |
| `Database` | `Dictionary<RedisKey, RedisObject>` keyspace + `Dictionary<RedisKey, long>` expiry table | 1, 3 |
| `Reply` | Reply model: simple string, error, integer, bulk string, null, array | 1 |
| `ICommand` + `CommandDispatcher` | Name lookup, arity check, execution | 1 |
| `GlobMatcher` | `KEYS` pattern matching | 1 |
| `ExpirationManager` | Lazy expiry on access + active expiry cycle | 3 |

## 6. Technology choices

| Concern | Choice | Alternatives | Why |
|---|---|---|---|
| Runtime | **.NET 10 (LTS)** | .NET 8 (support ended Nov 2026), .NET 9 (STS) | Supported LTS; same APIs as the brief |
| Solution file | **`.slnx`** | `.sln` | Readable XML; the default in the .NET 10 SDK |
| Networking | **`TcpListener` + `NetworkStream`** (Phase 4). Phase 8 kept it: the profile found no buffer cost worth `System.IO.Pipelines` (ADR-011) | Raw `Socket`; Kestrel connection middleware | Kestrel would hide exactly what we want to learn |
| Hand-off to executor | **`System.Threading.Channels`** | `BlockingCollection` (blocks threads); `ConcurrentQueue` + `SemaphoreSlim` (reinventing channels) | Async, allocation-light, supports backpressure |
| Hosting | **.NET Generic Host** (Server only) | Hand-written `Main` | DI, configuration, logging and graceful Ctrl+C shutdown out of the box |
| Time | **`TimeProvider`** | `DateTime.UtcNow` everywhere; custom `IClock` | Built into .NET; `FakeTimeProvider` makes TTL tests deterministic |
| Tests | **xUnit v3** | NUnit, MSTest | Required by the brief; modern and widely used |
| Benchmarks | **BenchmarkDotNet** + `redis-benchmark` | `Stopwatch` loops | Handles warm-up, JIT tiering, GC noise and statistics correctly |
| Logging | **Microsoft.Extensions.Logging** (JSON console in Docker) | Serilog | Enough for structured logs; no extra dependency |
| Snapshot format | **Custom binary + CRC32** | JSON; Redis RDB; MessagePack | JSON is not binary-safe without base64 and is slow. RDB is complex. A custom format teaches more ([ADR-008](DESIGN_DECISIONS.md#adr-008-custom-binary-snapshot-format-not-rdb)) |
| Container | **Docker multi-stage build** | Single-stage image | Small runtime image without the SDK |

## 7. Development roadmap

Revised from the original brief. Changes are marked ★.

| Phase | Deliverable | Key concepts | Done when |
|---|---|---|---|
| 0 | Design docs, build settings | Requirements, layering, ADRs | Docs reviewed |
| 1 | `SET GET DEL EXISTS KEYS` in Core + unit tests | Hash tables, hashing, collisions, O(1), binary-safe keys | All tests pass |
| 2 | Lists, sets, hashes, `APPEND`, `TYPE`, ★read-back commands | Deque/ring buffer, HashSet, type checks, `WRONGTYPE` | All tests pass |
| 3 | `EXPIRE PEXPIRE TTL PTTL PERSIST`, `SET EX/PX` | Lazy vs active expiry, PriorityQueue/heaps, clocks | Deterministic TTL tests pass |
| 4 | TCP server, ★inline protocol, ★executor loop, `PING ECHO QUIT` | Sockets, framing, partial reads, async I/O, channels | Many clients via `telnet`/test client |
| 5 | RESP2 parser and writer, pipelining | Protocol framing, binary parsing | `redis-cli` works for supported commands |
| 6 | Concurrency tests, lock-based variant for comparison | Races, atomicity, memory visibility | Stress tests pass; trade-offs documented |
| 7 | Snapshots + recovery (optional AOF) | Serialization, fsync, atomic rename, checksums | Kill-and-restart test recovers data |
| 8 | Benchmarks, profiling, optimizations | Allocation, GC, throughput vs latency | `BENCHMARKS.md` filled with honest numbers |
| 9 | Docker, configuration, logging, health check, README | Containers, options pattern, observability | `docker compose up` + `redis-cli` works |

★ **Concurrency is decided now, not in Phase 6.** Background expiry (Phase 3) and multiple
clients (Phase 4) make the store concurrent before Phase 6. Phase 6 becomes "prove it,
stress it, compare it."

## 8. Explicitly out of scope

Clustering, replication, Pub/Sub, transactions (`MULTI/EXEC`), Lua scripting, blocking
commands (`BLPOP`), `SCAN`, memory eviction (`maxmemory`), RESP3, AUTH/ACL, TLS, and
RDB/AOF file compatibility with real Redis.
