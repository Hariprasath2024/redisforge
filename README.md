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
| 5 | RESP protocol | ⏳ Next |
| 6 | Concurrency | — |
| 7 | Persistence | — |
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
```

## Run the server

```bash
dotnet run --project src/MiniRedis.Server
# listening on 127.0.0.1:6379; override with --MiniRedis:Port 6380
```

Until RESP request parsing lands (Phase 5), talk to it with any raw TCP client using inline commands,
for example `SET greeting "hello world"` followed by Enter.
