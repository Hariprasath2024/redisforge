# MiniRedis

A Redis-inspired, in-memory key-value database built from scratch in C# / .NET 10,
built to learn database internals, TCP networking, concurrency and persistence.

> **Not a Redis replacement.** MiniRedis implements a documented subset of Redis
> commands and of the RESP2 protocol. See [docs/PROTOCOL_SPECIFICATION.md](docs/PROTOCOL_SPECIFICATION.md).

## Features

- **Data types:** strings, lists, sets and hashes, all binary-safe.
- **Expiration:** per-key TTLs, removed both on access and by a background cycle.
- **Protocol:** RESP2 with pipelining, plus inline commands you can type by hand.
- **Concurrency:** many async clients, one command at a time, so every command is atomic.
- **Persistence:** point-in-time snapshots with a checksum, replaced atomically on disk.

## Quick start

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```bash
dotnet run --project src/MiniRedis.Server
# listening on 127.0.0.1:6379
```

To change a setting, pass it after `--`, for example the port:

```bash
dotnet run --project src/MiniRedis.Server -- --MiniRedis:Port 6380
```

MiniRedis speaks RESP2, so you can use a standard Redis client:

```bash
redis-cli -p 6379 SET greeting "hello world"
redis-cli -p 6379 GET greeting
```

Any raw TCP client (telnet, `nc`) works too: type `SET greeting "hello world"` and press Enter.

Clients that try RESP3 first (`HELLO 3`) get an error and should fall back to RESP2;
in redis-py, pass `protocol=2`.

There is no authentication. The server listens on loopback only unless you change `MiniRedis:BindAddress`.

## Supported commands

| Group | Commands |
|---|---|
| Strings | `GET` `SET` `APPEND` `INCR` `DECR` `INCRBY` `DECRBY` |
| Lists | `LPUSH` `RPUSH` `LPOP` `RPOP` `LRANGE` `LLEN` |
| Sets | `SADD` `SREM` `SMEMBERS` `SISMEMBER` |
| Hashes | `HSET` `HGET` `HDEL` `HGETALL` |
| Keys | `DEL` `EXISTS` `KEYS` `TYPE` `DBSIZE` `FLUSHDB` |
| Expiration | `EXPIRE` `PEXPIRE` `TTL` `PTTL` `PERSIST`, and `SET … EX/PX/KEEPTTL` |
| Persistence | `SAVE` `BGSAVE` `LASTSAVE` |
| Connection | `PING` `ECHO` `QUIT` `COMMAND COUNT` `COMMAND DOCS` |

Differences from Redis are listed per command in the
[protocol specification](docs/PROTOCOL_SPECIFICATION.md).

## How it works

```text
client ──TCP──► connection task ──► RESP parser ──► queue ──► executor ──► database
client ──TCP──► connection task ──► RESP parser ──►   │       (one loop, one command at a time)
                                                      │
                           expiry cycle, snapshots ──►┘
```

Connections are handled concurrently, but a single executor runs every command, so the data structures
need no locks. Snapshots are serialized in memory on the executor, then written to disk in the background.

| Project | Responsibility |
|---|---|
| `src/MiniRedis.Core` | Data structures, commands, expiration. No dependencies |
| `src/MiniRedis.Protocol` | RESP2 and inline parsing, reply serialization |
| `src/MiniRedis.Persistence` | Snapshot format and crash-safe file replacement |
| `src/MiniRedis.Server` | TCP, hosting, configuration, the command executor |
| `tests/MiniRedis.Tests` | Unit, integration and concurrency tests |
| `benchmarks/` | Micro-benchmarks and a load generator |

## Persistence

MiniRedis saves point-in-time snapshots to `data/dump.mrdb` (relative to the working directory) and loads
the file on startup. Writes made after the last snapshot are lost if the process crashes, the same trade-off
as Redis RDB snapshots. A crash *during* a save never damages the previous snapshot.

| Setting (`MiniRedis:…`) | Default | Meaning |
|---|---|---|
| `DataDirectory` | `data` | Folder for the snapshot file |
| `SnapshotFileName` | `dump.mrdb` | File name |
| `SnapshotIntervalSeconds` | `60` | Check for a periodic save this often (0 = off) |
| `SnapshotMinChanges` | `1` | …and save only if at least this many writes happened |
| `SaveOnShutdown` | `true` | Save once more on graceful shutdown (Ctrl+C) |

If the snapshot file is damaged, the server refuses to start and logs why. Move the file away to start
empty, or restore a backup.

## Tests

```bash
dotnet test

# Larger concurrency stress tests (about 10 s; not part of the default run)
dotnet test --filter-trait "Category=Stress" --explicit only
```

[tests/compatibility/redis_py_check.py](tests/compatibility/redis_py_check.py) runs 40 checks through
the official Python client [redis-py](https://github.com/redis/redis-py), against a running server:

```bash
python -m venv .venv
.venv/bin/pip install redis          # Windows: .venv\Scripts\pip install redis
dotnet run --project src/MiniRedis.Server -- --MiniRedis:Port 6390
.venv/bin/python tests/compatibility/redis_py_check.py --port 6390
```

## Benchmarks

```bash
# Micro-benchmarks (BenchmarkDotNet)
dotnet run -c Release --project benchmarks/MiniRedis.Benchmarks -- --filter "*"

# Load test against a running server: add --rate 50000 for latency at a fixed request rate
dotnet run -c Release --project benchmarks/MiniRedis.LoadTest -- --port 6379 --connections 50 --pipeline 1
```

Methodology and results: [docs/BENCHMARKS.md](docs/BENCHMARKS.md).

## Documentation

- [Architecture](docs/ARCHITECTURE.md): requirements, components, diagrams, roadmap
- [Design decisions](docs/DESIGN_DECISIONS.md): why we chose X over Y
- [Database internals](docs/DATABASE_INTERNALS.md): hashing, encodings, expiry, execution model, persistence
- [Protocol specification](docs/PROTOCOL_SPECIFICATION.md): requests, replies, limits, errors
- [Learning path](docs/LEARNING_PATH.md): prerequisites and links per phase

## Status

| Phase | Topic | Status |
|---|---|---|
| 0 | System design | ✅ Done |
| 1 | In-memory storage engine | ✅ Done |
| 2 | Lists, sets, hashes | ✅ Done |
| 3 | Key expiration | ✅ Done |
| 4 | TCP server | ✅ Done |
| 5 | RESP protocol | ✅ Done |
| 6 | Concurrency | ✅ Done |
| 7 | Persistence | ✅ Done |
| 8 | Benchmarks | ✅ Done (some measurements deferred, see [BENCHMARKS.md](docs/BENCHMARKS.md) §9) |
| 9 | Docker and docs | — |
