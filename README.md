# MiniRedis

A Redis-inspired, in-memory key-value database built from scratch in C# / .NET 10,
built to learn database internals, TCP networking, concurrency and persistence.

> **Not a Redis replacement.** MiniRedis implements a documented subset of Redis
> commands and of the RESP2 protocol. See [docs/PROTOCOL_SPECIFICATION.md](docs/PROTOCOL_SPECIFICATION.md).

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
| 7 | Persistence | 🔍 In review |
| 8 | Benchmarks | — |
| 9 | Docker and docs | — |

## Documentation

- [Architecture](docs/ARCHITECTURE.md): requirements, components, diagrams, roadmap
- [Design decisions](docs/DESIGN_DECISIONS.md): why we chose X over Y
- [Learning path](docs/LEARNING_PATH.md): prerequisites and links per phase
- [Database internals](docs/DATABASE_INTERNALS.md)
- [Protocol specification](docs/PROTOCOL_SPECIFICATION.md)
- [Benchmarks](docs/BENCHMARKS.md)

## Requirements

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)

## Build and test

```bash
dotnet build
dotnet test

# Larger concurrency stress tests (about 10 s; not part of the default run)
dotnet test --filter-trait "Category=Stress" --explicit only
```

## Run the server

```bash
dotnet run --project src/MiniRedis.Server
# listening on 127.0.0.1:6379; override with --MiniRedis:Port 6380
# experiment: --MiniRedis:ExecutionMode Lock (global lock instead of the executor loop, see ADR-014)
```

MiniRedis speaks RESP2, so standard Redis clients work:

```bash
redis-cli -p 6379 SET greeting "hello world"
redis-cli -p 6379 GET greeting
```

It also accepts inline commands, so any raw TCP client (telnet, `nc`) works too: type
`SET greeting "hello world"` and press Enter.

Clients that try RESP3 first (`HELLO 3`) get an error and should fall back to RESP2;
in redis-py, pass `protocol=2`.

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
| `SaveOnShutdown` | `true` | Save once more on graceful shutdown (Ctrl+C, `docker stop`) |

Commands: `SAVE`, `BGSAVE`, `LASTSAVE`. If the snapshot file is damaged, the server refuses to start and
logs why. Move the file away to start empty, or restore a backup.

## Client compatibility check

[tests/compatibility/redis_py_check.py](tests/compatibility/redis_py_check.py) runs 40 checks through
the official Python client [redis-py](https://github.com/redis/redis-py), against a running server:

```bash
python -m venv .venv
.venv/bin/pip install redis          # Windows: .venv\Scripts\pip install redis
dotnet run --project src/MiniRedis.Server -- --MiniRedis:Port 6390
.venv/bin/python tests/compatibility/redis_py_check.py --port 6390
```
