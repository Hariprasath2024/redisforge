# Learning Path

Prerequisites for each phase. **Must know** = read before the phase starts.
**Deepen** = read during or after the phase for interview-level depth.
Each phase also starts with a short recap of this list in the conversation.

---

## Phase 0: System design and planning

**Must know**
- What Redis is and its data types: https://redis.io/docs/latest/develop/data-types/
- Architecture Decision Records (ADRs): https://adr.github.io/
- Layered and clean architecture in .NET: https://learn.microsoft.com/dotnet/architecture/modern-web-apps-azure/common-web-application-architectures

**Deepen**
- *Build Your Own Redis* (C/C++, but the concepts map 1:1): https://build-your-own.org/redis/
- *Designing Data-Intensive Applications* (Kleppmann), chapters 1 and 3: https://dataintensive.net/
- Mermaid diagram syntax: https://mermaid.js.org/syntax/flowchart.html

---

## Phase 1: In-memory storage engine

**Must know**
- Hash tables (buckets, collisions, chaining vs open addressing, load factor, resizing): https://en.wikipedia.org/wiki/Hash_table
- Big-O cheat sheet: https://www.bigocheatsheet.com/
- `Dictionary<TKey,TValue>`: https://learn.microsoft.com/dotnet/api/system.collections.generic.dictionary-2
- `IEquatable<T>` / `IEqualityComparer<T>` (how Dictionary decides two keys are equal): https://learn.microsoft.com/dotnet/api/system.collections.generic.iequalitycomparer-1
- `HashCode` (randomized hashing): https://learn.microsoft.com/dotnet/api/system.hashcode
- `Span<T>` and `ReadOnlySpan<T>`: https://learn.microsoft.com/dotnet/standard/memory-and-spans/
- Redis commands we implement: https://redis.io/docs/latest/commands/set/, https://redis.io/docs/latest/commands/get/, https://redis.io/docs/latest/commands/del/, https://redis.io/docs/latest/commands/exists/, https://redis.io/docs/latest/commands/keys/
- Unit testing best practices: https://learn.microsoft.com/dotnet/core/testing/unit-testing-best-practices

**Deepen**
- .NET Dictionary source code (look at `buckets`, `entries`, `next`, `Resize`): https://source.dot.net/#System.Private.CoreLib/src/libraries/System.Private.CoreLib/src/System/Collections/Generic/Dictionary.cs
- Redis `dict.c` (incremental rehashing with two tables): https://github.com/redis/redis/blob/unstable/src/dict.c
- Hash flooding attacks: https://en.wikipedia.org/wiki/Collision_attack#Hash_flooding
- Glob patterns: https://en.wikipedia.org/wiki/Glob_(programming)
- Structs vs classes: https://learn.microsoft.com/dotnet/csharp/language-reference/builtin-types/struct
- GC fundamentals: https://learn.microsoft.com/dotnet/standard/garbage-collection/fundamentals
- Large Object Heap: https://learn.microsoft.com/dotnet/standard/garbage-collection/large-object-heap

---

## Phase 2: Redis data types

**Must know**
- Redis lists: https://redis.io/docs/latest/develop/data-types/lists/
- Double-ended queues: https://en.wikipedia.org/wiki/Double-ended_queue
- Circular (ring) buffers: https://en.wikipedia.org/wiki/Circular_buffer
- `HashSet<T>`: https://learn.microsoft.com/dotnet/api/system.collections.generic.hashset-1
- C# pattern matching (type checks for `WRONGTYPE`): https://learn.microsoft.com/dotnet/csharp/fundamentals/functional/pattern-matching

**Deepen**
- How Redis picks compact encodings (listpack, intset, quicklist): https://redis.io/docs/latest/commands/object-encoding/

---

## Phase 3: Key expiration

**Must know**
- `EXPIRE` docs, including the section on how Redis expires keys: https://redis.io/docs/latest/commands/expire/
- Binary heaps: https://en.wikipedia.org/wiki/Binary_heap
- `PriorityQueue<TElement,TPriority>`: https://learn.microsoft.com/dotnet/api/system.collections.generic.priorityqueue-2
- `TimeProvider` (testable time): https://learn.microsoft.com/dotnet/standard/datetime/timeprovider-overview

**Deepen**
- `PeriodicTimer`: https://learn.microsoft.com/dotnet/api/system.threading.periodictimer
- Wall-clock vs monotonic time (`Stopwatch`): https://learn.microsoft.com/dotnet/api/system.diagnostics.stopwatch

---

## Phase 4: TCP server

**Must know**
- TCP basics (streams, not messages): https://en.wikipedia.org/wiki/Transmission_Control_Protocol
- `TcpListener` / `TcpClient` in .NET: https://learn.microsoft.com/dotnet/fundamentals/networking/sockets/tcp-classes
- Cancellation: https://learn.microsoft.com/dotnet/standard/threading/cancellation-in-managed-threads
- Channels: https://learn.microsoft.com/dotnet/core/extensions/channels
- Generic Host: https://learn.microsoft.com/dotnet/core/extensions/generic-host
- Worker services / `BackgroundService`: https://learn.microsoft.com/dotnet/core/extensions/workers

**Deepen**
- *Beej's Guide to Network Programming* (the classic): https://beej.us/guide/bgnet/
- Socket services in .NET: https://learn.microsoft.com/dotnet/fundamentals/networking/sockets/socket-services
- How async/await really works (Stephen Toub): https://devblogs.microsoft.com/dotnet/how-async-await-really-works/
- ConfigureAwait FAQ: https://devblogs.microsoft.com/dotnet/configureawait-faq/
- `System.IO.Pipelines`: https://learn.microsoft.com/dotnet/standard/io/pipelines

---

## Phase 5: RESP protocol

**Must know**
- RESP specification (read the RESP2 parts and "Inline commands"): https://redis.io/docs/latest/develop/reference/protocol-spec/
- `redis-cli`: https://redis.io/docs/latest/develop/tools/cli/

**Deepen**
- `Utf8Parser` (parse numbers from bytes without strings): https://learn.microsoft.com/dotnet/api/system.buffers.text.utf8parser
- `SequenceReader<T>`: https://learn.microsoft.com/dotnet/api/system.buffers.sequencereader-1

---

## Phase 6: Concurrency

**Must know**
- *Threading in C#* (Albahari), parts 1–2: https://www.albahari.com/threading/
- The `lock` statement and `System.Threading.Lock`: https://learn.microsoft.com/dotnet/csharp/language-reference/statements/lock
- `ConcurrentDictionary`: https://learn.microsoft.com/dotnet/api/system.collections.concurrent.concurrentdictionary-2
- `SemaphoreSlim`: https://learn.microsoft.com/dotnet/api/system.threading.semaphoreslim

**Deepen**
- Why Redis being single-threaded is fine: https://redis.io/docs/latest/operate/oss_and_stack/management/optimization/latency/
- Albahari part 4 (memory barriers, volatile): https://www.albahari.com/threading/

---

## Phase 7: Persistence

**Must know**
- Redis persistence (RDB vs AOF): https://redis.io/docs/latest/operate/oss_and_stack/management/persistence/
- `BinaryWriter`: https://learn.microsoft.com/dotnet/api/system.io.binarywriter
- `FileStream.Flush(bool flushToDisk)`: https://learn.microsoft.com/dotnet/api/system.io.filestream.flush
- `File.Replace` / atomic rename: https://learn.microsoft.com/dotnet/api/system.io.file.replace

**Deepen**
- "Files are hard" (Dan Luu): https://danluu.com/file-consistency/
- `Crc32`: https://learn.microsoft.com/dotnet/api/system.io.hashing.crc32
- DDIA chapter 3 (logs, SSTables, snapshots): https://dataintensive.net/

---

## Phase 8: Performance and reliability

**Must know**
- BenchmarkDotNet: https://benchmarkdotnet.org/articles/overview.html
- `redis-benchmark`: https://redis.io/docs/latest/operate/oss_and_stack/management/optimization/benchmarks/
- `dotnet-counters`: https://learn.microsoft.com/dotnet/core/diagnostics/dotnet-counters
- `dotnet-trace`: https://learn.microsoft.com/dotnet/core/diagnostics/dotnet-trace

**Deepen**
- `ArrayPool<T>`: https://learn.microsoft.com/dotnet/api/system.buffers.arraypool-1
- *How NOT to Measure Latency* (Gil Tene, on coordinated omission): https://www.youtube.com/watch?v=lJ8ydIuPFeU

---

## Phase 9: Docker and documentation

**Must know**
- Containerize a .NET app: https://learn.microsoft.com/dotnet/core/docker/build-container
- Dockerfile `HEALTHCHECK`: https://docs.docker.com/reference/dockerfile/#healthcheck
- Options pattern: https://learn.microsoft.com/dotnet/core/extensions/options
- Logging in .NET: https://learn.microsoft.com/dotnet/core/extensions/logging

**Deepen**
- Docker Compose: https://docs.docker.com/compose/
- High-performance logging (source-generated `LoggerMessage`): https://learn.microsoft.com/dotnet/core/extensions/logger-message-generator
