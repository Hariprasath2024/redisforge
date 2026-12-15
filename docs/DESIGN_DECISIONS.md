# Design Decisions (ADRs)

Each entry is an **Architecture Decision Record**: the context, the decision, the
alternatives we rejected, and the consequences we accept. When a decision changes,
we add a new ADR that supersedes the old one instead of rewriting history.

| ADR | Decision | Status |
|---|---|---|
| 001 | Target .NET 10 (LTS) | Accepted |
| 002 | Single-threaded command execution | Accepted |
| 003 | Binary-safe keys and values | Accepted |
| 004 | Core returns a protocol-neutral `Reply` model | Accepted |
| 005 | Inline protocol in Phase 4, RESP2 in Phase 5 | Accepted |
| 006 | Separate expiry table, min-heap active expiry, `TimeProvider` | Accepted |
| 007 | One class per command, explicit registration | Accepted |
| 008 | Custom binary snapshot format, not RDB | Accepted |
| 009 | Expanded command set for observability | Accepted |
| 010 | Create projects just in time | Accepted |
| 011 | Manual connection buffers before `System.IO.Pipelines` | Accepted |
| 012 | Connection-level commands live in Server | Accepted |
| 013 | Stateless, two-pass RESP request parser | Accepted |
| 014 | Lock-based executor as a switchable comparison | Accepted (experiment) |
| 015 | Snapshots: serialize on the executor, write in the background | Accepted |
| 016 | One executor hand-off per pipelined batch | Implemented, throughput gain pending measurement |

---

## ADR-001: Target .NET 10 (LTS)

**Context.** The original brief said .NET 8. .NET 8 LTS reached end of support on
10 November 2026. This is a portfolio project, so an unsupported runtime is a visible flaw.

**Decision.** Target `net10.0`. Pin the SDK with `global.json` (`rollForward: latestFeature`).

**Alternatives.** .NET 8: unsupported. .NET 9: Standard Term Support, a shorter window.

**Consequences.** Every API in the brief exists unchanged. We also gain newer features,
such as `System.Threading.Lock` (used by the lock executor, ADR-014) and `Dictionary` alternate lookups.
Phase 8 did not need the alternate lookups: the profile showed the command-name lookup at 0.02% of CPU time.
Tests use xUnit v3 (4.x), which runs on **Microsoft.Testing.Platform**. The .NET 10 SDK requires
opting in to it for `dotnet test`, which `global.json` does (`"test": { "runner": "Microsoft.Testing.Platform" }`).

---

## ADR-002: Single-threaded command execution

**Context.** Phase 3 adds a background expiry job, and Phase 4 adds many clients. Both
touch the keyspace concurrently. We need a concurrency model *before* writing that code.

**Decision.** Connection tasks parse requests concurrently, then push each command,
with a `TaskCompletionSource<Reply>`, into a `Channel<T>`. **One consumer loop**
executes commands sequentially against a plain, non-thread-safe `Database`.
Background jobs (expiry, snapshots) are posted into the same channel.

**Alternatives considered.**

| Option | Pros | Cons |
|---|---|---|
| **A. Single executor (chosen)** | Every command is atomic for free; no locks in Core; easy to reason about; mirrors Redis | One core does all execution; a hand-off cost per command; a slow command (`KEYS *` on 1M keys) blocks everyone |
| B. One global lock | Simple | Lock contention under load; still need care with async code (you cannot `await` inside `lock`) |
| C. `ConcurrentDictionary` + per-key locks | Parallel execution on many cores | `ConcurrentDictionary` makes *single operations* atomic, not *commands*. `LPUSH` on a shared `List<T>`, check-then-act (`SET NX`), expiry races and multi-key commands (`DEL a b c`) all need extra locking. Many subtle bugs |

**Consequences.**
- `Database` and every data structure in Core are intentionally **not** thread-safe. This is documented on the types.
- The executor loop is *logically* single-threaded: commands run one after another,
  but not necessarily on the same OS thread. The channel's internal synchronization
  guarantees memory visibility between consecutive commands.
- The `TaskCompletionSource` must be created with `TaskCreationOptions.RunContinuationsAsynchronously`.
  Otherwise the executor would run each client's continuation *inline*: serializing the reply, parsing the next
  command and starting the socket send. All connection work would then be serialized onto the executor thread.
  (Phase 6 found that this costs throughput, not correctness. The socket send is asynchronous, so a client that
  stops reading does not stall the executor even without the option. A mutation test confirmed it.)
- Phase 6 built option B behind a setting (ADR-014) and verified the atomicity claim with concurrent
  invariant tests against both A and B. Phase 8 measured them (BENCHMARKS.md §5). The lock had about 10% more
  throughput and twice the p99 latency. The hand-off was the main cost of A, so Phase 8 sends one hand-off per
  pipelined batch instead of one per command (ADR-016).

**Redis comparison.** Redis executes commands on one main thread. Since Redis 6 it can
optionally use I/O threads for socket reads and writes. Our design is the same idea at a high level,
implemented with .NET tasks instead of an `epoll` event loop.

---

## ADR-003: Binary-safe keys and values

**Context.** Redis keys and values are byte sequences ("binary-safe strings"). A client
can store an image or a protobuf as a value.

**Decision.** Values are stored as `byte[]`. Keys are a `readonly struct RedisKey`
that owns a private `byte[]` and implements `IEquatable<RedisKey>`:
- equality = byte-by-byte comparison (`ReadOnlySpan<byte>.SequenceEqual`);
- hashing = `HashCode.AddBytes(...)`, which is **randomized per process** and protects against
  hash-flooding attacks.

**Alternatives.** `string` keys: simpler, but lossy for invalid UTF-8 and not how Redis works.
Raw `byte[]` keys with a custom comparer: works, but a caller could mutate the array after
inserting it, which silently corrupts the dictionary (the stored hash no longer matches the contents).

**Consequences.** Tests and logs need helpers to convert to and from UTF-8 strings. A copy is made
when a key enters the store. This copy is the price of immutability.

---

## ADR-004: Core returns a protocol-neutral Reply model

**Context.** Commands must produce output. Where does RESP encoding happen?

**Decision.** Core defines a small `Reply` model: `SimpleString`, `Error`, `Integer`,
`BulkString`, `Null`, `Array`. Handlers return `Reply`. Protocol references Core and
turns a `Reply` into bytes.

**Alternatives.** (1) Handlers write RESP bytes directly: fast, but Core becomes untestable without
parsing bytes, and Core is welded to one protocol. (2) Protocol defines its own `RespValue`, and Server
maps `Reply` to `RespValue`: two identical models plus a mapper, with no benefit.

**Consequences.** Unit tests assert on `Reply` objects, not on byte strings. The model is
*shaped like* RESP2 because those are the reply kinds Redis has, but it contains no framing or bytes.

---

## ADR-005: Inline protocol in Phase 4, RESP2 in Phase 5

**Context.** A TCP server needs framing, a way to know where one command ends. The roadmap
puts TCP (Phase 4) before RESP (Phase 5).

**Decision.** Phase 4 supports **inline commands** (one command per line, ending with `\n` or `\r\n`,
with Redis's quoting rules). Real Redis also accepts these, which is what `telnet` uses. Phase 5 adds
RESP2 arrays of bulk strings. RESP3 (`HELLO 3`) is out of scope and returns an error.

**Replies are RESP from Phase 4 on.** Redis always answers in RESP, even to inline commands, so the RESP
*writer* ships in Phase 4 and only the RESP *request parser* waits for Phase 5.

**Consequences.** We learn framing twice: first the easy line-based way, then length-prefixed.
The difference between the two is a good interview topic.

---

## ADR-006: Separate expiry table + TimeProvider

**Context.** Keys can have a TTL. Expiry must be deterministic in tests.

**Decision (finalized in Phase 3).**
- Like Redis, store expiry in a **second dictionary**, `RedisKey → absolute Unix time in ms`.
  Keys without a TTL cost nothing extra. Deadlines are absolute and use the wall clock, so they
  survive a restart (Phase 7).
- **Lazy expiry:** `Database.TryGet`/`ContainsKey`/`Remove` check the deadline first and delete expired
  keys. `Keys` skips them. Every command gets correct TTL behaviour without changing any command.
- **Active expiry with a min-heap**, `PriorityQueue<RedisKey, long>`. `RemoveExpiredKeys(maxEntries)` pops
  due entries soonest-first, under a work budget. In Phase 4 a timer posts it to the executor.
- **Stale entries** (the TTL was changed, the key was persisted or deleted) are handled by lazy deletion: a popped
  entry acts only if its deadline equals the key's *current* deadline in the expiry dictionary.
- **Compaction:** when the heap holds more than 1,024 entries and more than 2× the live TTL count,
  rebuild it from the expiry dictionary in O(n). That's O(1) amortized, and keeps memory bounded.
- All time comes from an injected `TimeProvider`. Tests use `FakeTimeProvider`.

**Alternatives.**

| Option | Pros | Cons |
|---|---|---|
| **Min-heap + lazy deletion (chosen)** | Deterministic: always removes the soonest-due key first. O(log n) per TTL change. Testable | Stale entries need compaction. Updating a TTL costs O(log n) instead of O(1) |
| Redis-style random sampling | No extra structure per TTL. Self-tuning | .NET `Dictionary` cannot pick a random entry, so it needs an extra indexable array of TTL keys. Probabilistic, so harder to test |
| `SortedSet<(deadline, key)>` | Real removal, so no stale entries | Allocates a tree node per entry, and needs a total order on `RedisKey` to break ties |
| Hashed timing wheel (Kafka, Netty) | O(1) insert and remove | Fixed time resolution. Complex for long TTLs (needs hierarchical wheels) |

**Consequence.** Expiry needs no locking at all: lazy checks run inside commands, and the active
cycle runs *between* commands on the same executor (ADR-002).

---

## ADR-007: One class per command, explicit registration

**Decision.** Each command is a small class implementing `ICommand` (name, arity, `Execute`).
A `CommandDispatcher` holds a case-insensitive `Dictionary<string, ICommand>`, filled by an
explicit list in one place.

**Alternatives.** A giant `switch`: fast and simple at first, but it grows to over 1,000 lines and every
change touches it. Reflection or attribute scanning: "magic", hard to debug and trim-unfriendly.

**Consequences.** Each command is independently testable. Adding a command means adding one class and one registration line.
Arity follows the Redis convention: a positive value is an exact count, and a negative value is a minimum count.

---

## ADR-008: Custom binary snapshot format, not RDB

**Decision (finalized in Phase 7).** A versioned binary format, version 1:

```text
"MREDIS" | version u16 | created-at i64
entry*:  type u8 | has-ttl u8 | [deadline i64] | key | value
EOF 0xFF | entry count (varint) | CRC32 u32
```

- **Lengths and counts:** varints (`Write7BitEncodedInt`).
- **Fixed-size integers:** little-endian.
- **Value layout:**
  - string: the bytes (varint length, then the raw bytes, like a key)
  - list and set: a count, then that many elements
  - hash: a count, then that many (field, value) pairs
- **Full layout:** `SnapshotFormat.cs`.
- **The write:** a temporary file, fsynced, then atomically renamed over the old snapshot (`SnapshotFile.cs`).
- **The read:** checks the magic, then the CRC over the whole file, then every length, count, type and duplicate.
  Only then does it load, so loading is all or nothing.

**Alternatives.** JSON: not binary-safe without base64, large and slow. Real RDB: complex
(encodings, compression), and compatibility is not a goal. MessagePack: adds a dependency and hides the learning.

**Consequences.** Future versions must keep the magic and the CRC32 trailer, so that any version can at least be
recognised and integrity-checked before its version number is trusted. The snapshot strategy is ADR-015.

---

## ADR-009: Expanded command set for observability

**Context.** The brief's Phase 2 had write-only commands for some types (for example, `SADD` without `SMEMBERS`).

**Decision.** Add `LRANGE`, `LLEN`, `SMEMBERS`, `SISMEMBER`, `HGETALL`, `HDEL`, `TYPE` (Phase 2),
`PTTL` (Phase 3), and `PING`, `ECHO`, `QUIT` (Phase 4). `redis-cli` needs `PING` and sends `COMMAND DOCS`
at startup, so `COMMAND` will return a well-formed reply or error (verified in Phase 5).

---

## ADR-010: Create projects just in time

**Decision.** Create each project in the phase that first needs it: Core and Tests in Phase 1,
Server and Protocol in Phase 4, Persistence in Phase 7, Benchmarks in Phase 8.

**Why.** Empty placeholder projects are dead code. Each project's creation comes with its
own explanation when it actually matters. The target architecture is still documented in `ARCHITECTURE.md`.

---

## ADR-011: Manual connection buffers before System.IO.Pipelines

**Context.** Each connection must keep partial commands between reads (TCP has no message boundaries).

**Decision.** `ClientConnection` manages one `byte[]` input buffer with `_start`/`_end` indexes: it slides
unparsed bytes to the front when the buffer is full, and doubles it when one command fills the whole buffer.
The parser's limits bound the growth: 64 KB for an inline line, and `MaxBulkLength` (512 MB by
default, as in Redis) for a RESP bulk string. Replies for everything parsed from one read are
collected in an `ArrayBufferWriter<byte>` and sent with one write.

**Alternatives.** `System.IO.Pipelines` (what Kestrel uses) handles buffering, pooling and backpressure for
you, with `ReadOnlySequence<byte>` spanning multiple pooled segments. It is more efficient, but it hides
exactly the mechanics this project exists to teach, and parsing across segments is harder to read.

**Consequences.** Simple, visible code. Buffers are per connection and not pooled; a connection that once
received a large command keeps the large buffer. Phase 8 kept the manual buffers: the profile showed no
buffer or copying cost in the top findings (BENCHMARKS.md §6), so Pipelines would add complexity for no measured gain.

---

## ADR-012: Connection-level commands live in Server

**Decision.** `PING` and `ECHO` are pure and live in Core. `QUIT` must close *this* connection, and Core
has no concept of a connection, so `ClientConnection` handles `QUIT` before dispatching.

**Why.** Keeps Core free of networking (ARCHITECTURE.md §4.2). Future connection-scoped commands
(`CLIENT`, `SELECT`, `HELLO`) will follow the same rule.

---

## ADR-013: Stateless, two-pass RESP request parser

**Context.** A RESP command can arrive split across any number of TCP reads, at any byte. The parser must
tell "not enough bytes yet" apart from "malformed", and a hostile client must not be able to make the
server allocate memory it never sends (for example `*1000000000\r\n`).

**Decision.** `RespRequestParser.Parse(buffer, limits)` keeps no state between calls. Each call walks the
buffer from the start of the command:

1. **Validate pass.** Read the `*count` header and every `$length` header, check them against
   `ProtocolLimits`, and check that all the bulk data and its trailing `\r\n` are present. Nothing is allocated.
   Any missing byte returns `Incomplete`; any malformed byte returns `Error`.
2. **Copy pass.** Only when the whole command is present, allocate exactly one `byte[]` per argument
   and copy the data.

`RequestParser` picks the format from the first byte: `*` means RESP, anything else means inline (as in Redis).

**Alternatives.** Redis keeps per-client parse state (`multibulklen`, `bulklen`) and resumes where it
stopped, so it never rescans. That is faster for huge pipelined values, but the state machine is harder to
read and to test.

**Consequences.**
- An incomplete command is rescanned on each read. Headers are tiny, and the scan skips over bulk data by
  length without reading it, so the cost is small. Phase 8 measured a complete 64-byte `SET` at 102 ns, and
  a 1 MB value at 154 µs, which is mostly the copy of the megabyte (BENCHMARKS.md §4).
- Memory is allocated only for commands that fully arrived, so lying length headers cost nothing.
- The function is pure, so tests can feed it any chunking. A random-split model test checks that every
  split of the same bytes gives the same commands.
- One deviation from Redis: MiniRedis requires `\r\n` after bulk data and rejects anything else with
  `expected CRLF after bulk string`. Redis skips those two bytes without checking them.

---

## ADR-014: Lock-based executor as a switchable comparison

**Context.** ADR-002 chose a single executor loop (option A) and promised to compare it with an alternative.
The claim "every command is atomic" also needed evidence, not just reasoning.

**Decision.** Extract `ICommandExecutor` with two implementations, chosen by `MiniRedis:ExecutionMode`:

| Mode | Implementation | How exclusivity is achieved |
|---|---|---|
| `Channel` (default) | `ChannelCommandExecutor` | One loop drains a bounded queue |
| `Lock` | `LockCommandExecutor` | Each connection runs its command inside one global `System.Threading.Lock` |

Every concurrency test runs against both modes. Option C (`ConcurrentDictionary` with per-key locks) is
documented in DATABASE_INTERNALS.md §4.7 but not built. It would mean rewriting every type in Core.

**Trade-offs** (Phase 8 measured them in BENCHMARKS.md §4.1 and §5):

| | Channel | Lock |
|---|---|---|
| Hand-off per command | Work item, `TaskCompletionSource`, thread-pool hop | None: runs on the caller's thread |
| Waiting | Asynchronous: a queued command holds no thread | **Blocking**: a waiting thread is stuck, and many waiters can starve the thread pool |
| Fairness | First in, first out | Not fair: a thread can re-take the lock ahead of older waiters |
| Overload | Bounded queue, so backpressure | Unbounded: every connection piles up on the lock |

**Consequences.** The default stays `Channel`. `Lock` exists to measure against and to teach from, and both are
covered by the same tests. `SemaphoreSlim.WaitAsync` would remove the blocking downside of the lock.

**Measured in Phase 8.** The hand-off costs 480–1,240 ns per command against 84–140 ns for the lock. Over TCP
the lock had about 10% more throughput at pipeline 1 and about 25% more at pipeline 16, but twice the p99
latency (1.6 ms vs 0.8 ms), which is the unfairness in the table above. The default stays `Channel`: a
predictable tail matters more for a database than the best average, and batching (ADR-016) attacks the
hand-off cost directly.

---

## ADR-015: Snapshots: serialize on the executor, write in the background

**Context.** A snapshot must be a consistent point in time, and taking one should not freeze clients for long.
Redis gets both from `fork()`: the child process sees a copy-on-write image of memory and writes at its own
pace. .NET cannot fork.

**Decision.** Option B of the Phase 7 briefing:

1. **On the executor (one work item):** `SnapshotWriter.Serialize` turns the whole database into bytes in a
   `SegmentedMemoryStream`, and captures `ChangeCount`. No command can run during it, so the result is one
   consistent point in time. Clients wait for this step only. It is CPU work with no I/O.
2. **In the background:** write the bytes to a `.tmp` file, fsync it, then rename it over the snapshot.

**Triggers:**
- `SAVE`: replies once the file is durable. Unlike Redis, other clients are blocked only during step 1.
- `BGSAVE [SCHEDULE]`: replies at once.
- Periodic: every `SnapshotIntervalSeconds`, if at least `SnapshotMinChanges` writes happened.
- Graceful shutdown: one last save.
- Startup: the snapshot is loaded before the TCP server accepts clients.
- One save at a time: a `SemaphoreSlim(1)` taken with `Wait(0)`.

**Alternatives.**

| Option | Clients blocked for | Why not |
|---|---|---|
| A. Fully blocking | Serialization **and** the disk (fsync can take 10–100+ ms) | Disk latency is unpredictable, and it hurts every client |
| C. Deep-copy objects, then serialize in the background | The copy | Similar blocking time to B, but a copy of *objects* uses more memory than a copy of bytes |
| D. Persistent or copy-on-write data structures | Almost nothing | Rewrites every type in Core. This is the only true equivalent of `fork()`, and a possible future step |

**Consequences.**
- **Blocking time:** grows with the dataset size. Every save logs it ("clients blocked for N ms"). Phase 8
  measured serialization at 0.41 ms for 10k keys, 4.4 ms for 100k and 44.6 ms for 1M: linear, about 45 ns
  per key. The latency spike seen by clients during a save is still to be measured (BENCHMARKS.md §9).
- **Memory:** about one extra copy of the dataset in serialized form, held only while the file is written.
- **Corrupt file at startup:** the server refuses to start. It never starts empty, because the next save would
  replace the damaged file and destroy data that could still be recovered.
- **Change counter:** monotonic (`Database.ChangeCount`). A save records the count it *captured*, so writes made
  while the file is being written still count as unsaved.
- **No AOF:** writes after the last snapshot are lost in a crash. This is the documented RDB trade-off.

---

## ADR-016: One executor hand-off per pipelined batch

**Context.** The Phase 8 profile showed that the executor hand-off (a work item, a closure, a
`TaskCompletionSource` and a thread-pool hop) costs 480–1,240 ns, while a `GET` costs 65 ns. A client that
pipelines 16 commands paid for 16 hand-offs, and the thread pool ran 440k–660k work items per second.

**Decision.** `ClientConnection` collects every complete command from one socket read into a `CommandBatch`
(at most 128 commands) and sends the whole batch to the executor as **one** work item. The executor runs the
commands one after another and stores one reply per command. The connection then writes the replies in order.

Replies must stay in request order, so the batch is flushed (run and its replies written) **before** anything
that replies another way:

| Before... | Why |
|---|---|
| a server command (`SAVE`, `BGSAVE`, `LASTSAVE`) | It runs as its own work item, so a `SAVE` must see the writes pipelined before it, and none after |
| `QUIT` | Its `+OK` must come after the earlier replies, and the connection closes right after |
| a protocol error | The error reply must come after the earlier replies, and the connection closes right after |
| an incomplete command | The rest has not arrived yet; earlier commands must not wait for it |

**The cap of 128** bounds the time a batch holds the executor (about 128 × 65 ns ≈ 8 µs of plain commands),
so one pipelining client cannot starve the others for long. Redis has a similar idea: it processes a client's
whole query buffer, but stops after a time budget.

**Alternatives.**

| Option | Why not |
|---|---|
| Keep one hand-off per command | Measured as the largest cost after the token contention |
| No cap | A client pipelining 100,000 commands would hold the executor for milliseconds |
| Merge batches from **different** connections in the executor | More complex, and the executor already drains many items without sleeping when it is busy |

**Consequences.**
- A pipelined batch is atomic with respect to other clients, which is a stronger guarantee than Redis gives.
  Nothing relies on it: it is a side effect, not a feature. In Redis, `MULTI`/`EXEC` is the documented way to
  get atomic groups, and MiniRedis does not promise this either.
- Errors stay per command: a failing command gets its error reply and the rest of the batch still runs
  (`BatchingTests`).
- `CommandQueueCapacity` now counts work items, so one item can be up to 128 commands.
- Without pipelining (one command per read), a batch holds one command and nothing changes.
- **Pending:** the throughput gain. The first measurement was made on battery power and was discarded
  (BENCHMARKS.md §2). If the gain at pipeline 16 is under the noise level, the change is reverted.
