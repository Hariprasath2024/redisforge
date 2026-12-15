# Database Internals

> Filled in phase by phase. Each section explains **how MiniRedis works** and
> **how real Redis differs**.

## 1. Keyspace and hashing (Phase 1)

### 1.1 The shape of the keyspace

```text
Database
└── Dictionary<RedisKey, RedisObject>
        │            └── RedisString { byte[] Value }   (lists/sets/hashes in Phase 2)
        └── readonly struct { byte[] _bytes }  ← private copy, never mutated
```

`Database` is the only gateway to the dictionary, and it is not thread-safe on purpose (ADR-002).

### 1.2 Why `RedisKey` exists

| Problem with raw `byte[]` keys | Fix in `RedisKey` |
|---|---|
| Arrays use reference equality: `new byte[]{1}` ≠ `new byte[]{1}` | `Equals` compares bytes (`SequenceEqual`) |
| Arrays are mutable: changing bytes after insert leaves the entry in the wrong bucket, so it can never be found again | Bytes are copied on creation and never exposed mutably (`Span` is read-only; `ToArray` returns a copy) |
| Predictable hashes allow hash-flooding attacks | `HashCode.AddBytes` uses a random per-process seed |

Values are **not** copied (`RedisString` takes ownership). Mutating a value would change data;
mutating a key would corrupt the data structure. The defensive copy is spent where it protects an invariant.

### 1.3 How .NET `Dictionary<TKey,TValue>` works inside

It uses **separate chaining**, but stores the chains inside arrays instead of linked-list nodes:

```text
_buckets: int[]          _entries: Entry[]
┌───┐                    ┌──────────────────────────────────────────┐
│ 0 │─────────────┐      │ [0] hash=…  next=-1  key=K0  value=V0    │
│ 2 │──────┐      │      │ [1] hash=…  next= 0  key=K1  value=V1    │  ← K1 and K0 collided
│ 0 │      │      └────► │ [2] hash=…  next=-1  key=K2  value=V2    │
└───┘      └───────────► └──────────────────────────────────────────┘
(bucket stores entryIndex + 1, so 0 means "empty")
```

**Lookup `TryGetValue(key)`:**
1. `h = key.GetHashCode()`: our `RedisKey` hashes every byte, so O(key length).
2. `bucket = h % buckets.Length` (the length is a prime number).
3. Follow `entries[i].next` along the chain, comparing the stored hash first (a cheap int compare),
   then `Equals` (byte compare) only when the hashes match.

**Collisions** are keys in the same bucket. With a good hash and a load factor ≤ 1, chains are
~1 long on average, so lookup is **O(1) on average**. If every key collides (bad hash or an attack),
one chain holds n entries, so it is **O(n) worst case**.

**Resize:** when `_entries` is full, the capacity grows to the next prime ≥ 2× the size, and **every**
entry is re-bucketed in one go, an O(n) pause. Spread over all inserts, that is still O(1) *amortized*.

**Remove** puts the entry on an internal free list, so the next insert reuses the slot without allocating.

### 1.4 How real Redis differs

| | .NET `Dictionary` (MiniRedis) | Redis `dict.c` |
|---|---|---|
| Collision strategy | Chaining inside arrays | Chaining with linked nodes |
| Table size | Prime numbers, `hash % size` | Powers of two, `hash & (size-1)` |
| Hash function | `HashCode` (randomized) | SipHash (keyed, randomized) |
| Growing | **All at once** (an O(n) pause) | **Incremental rehash**: two tables live side by side, and each operation moves a few buckets |
| Shrinking | Never automatically (`TrimExcess` exists) | Shrinks when mostly empty |

Why does Redis rehash incrementally? Because it is single-threaded: copying 10 million keys in one go
would freeze every client for a long time. MiniRedis has the same single-executor design, so this is a
real latency risk. We accept it. Phase 8 did not isolate the resize pause; the closest measurement is the snapshot,
which also walks every key once: 44.6 ms for 1M keys (BENCHMARKS.md §4).

### 1.5 Complexity of Phase 1 commands

| Command | Time | Note |
|---|---|---|
| `GET`, `SET` | O(1) average | Plus O(key length) to hash and copy the key |
| `DEL k1..kN`, `EXISTS k1..kN` | O(N) | N = number of keys given |
| `KEYS pattern` | O(total keys × match cost) | Blocks every client while running |

### 1.6 Memory cost of one small string key

The Phase 1 estimate was ~115 bytes. The measurement in Phase 8 is **143 bytes** for a 12-byte key with an
8-byte value. The breakdown, and why the estimate was low, are in §6.

## 2. Value types and encodings (Phase 2)

### 2.1 One key, one type

```text
RedisObject (abstract, TypeName)
├── RedisString  byte[] buffer + length (spare capacity for APPEND)
├── RedisList    Deque<byte[]>              (ring buffer)
├── RedisSet     HashSet<RedisKey>
└── RedisHash    Dictionary<RedisKey, byte[]>
```

Commands check the stored type with pattern matching (through `TypedAccess.TryGetAs<T>`) and
return `WRONGTYPE` on a mismatch. `SET` and `DEL` are the exceptions: they work on any type.

**Invariant: no empty collections.** When `LPOP`/`RPOP`/`SREM`/`HDEL` removes the last element,
the command also removes the key. So `EXISTS`, `TYPE` and `KEYS` never see an empty list.
Creating commands (`LPUSH`, `SADD`, `HSET`) validate all arguments *before* creating the
collection, so a failed call never leaves an empty one behind.

### 2.2 Strings and amortized growth

`APPEND` writes into spare capacity. When it runs out, the buffer grows to `2 × required`
(below 1 MB) or `required + 1 MB` (above). This is the rule Redis uses for its SDS strings.

| Strategy | Cost of N one-byte appends |
|---|---|
| Exact-size reallocation every time | 1 + 2 + … + N = **O(N²)** bytes copied |
| Doubling | N + N/2 + N/4 + … < 2N = **O(N)** total, so **O(1) amortized** each |

`GET` returns a `ReadOnlyMemory<byte>` slice of the buffer with no copy. This is safe because
appends only write past the current length. A command that edits in place (`SETRANGE`) would need copy-on-write.

### 2.3 Lists: why a ring buffer

| Structure | Push/pop head | Push/pop tail | Index `i` | Memory per element |
|---|---|---|---|---|
| `List<T>` | O(n) | O(1)* | O(1) | 8 B reference |
| `LinkedList<T>` | O(1) | O(1) | **O(n)** | ~48 B node + reference |
| **`Deque<T>` (ours)** | **O(1)*** | **O(1)*** | **O(1)** | 8 B reference |

\* amortized: occasional O(n) growth.

Logical index `i` lives at slot `(head + i) mod capacity`. Growth must *unwrap* the items into the
new array, because `Array.Resize` would keep the wrapped part at the front and break the order.

### 2.4 Complexity of Phase 2 commands

| Command | Time | Note |
|---|---|---|
| `APPEND` | O(1) amortized | O(len) when the buffer grows |
| `LPUSH` / `RPUSH` | O(1) per element | |
| `LPOP` / `RPOP [count]` | O(count) | |
| `LRANGE start stop` | O(N returned) | Redis: O(S+N), where reaching `start` costs S in its linked list |
| `LLEN` | O(1) | |
| `SADD` / `SREM` / `SISMEMBER` | O(1) per member | |
| `SMEMBERS` | O(N) | |
| `HSET` / `HGET` / `HDEL` | O(1) per field | |
| `HGETALL` | O(N) | |
| `TYPE` | O(1) | |

### 2.5 How real Redis differs: compact encodings

Redis switches the **internal encoding** of small values to save memory (`OBJECT ENCODING key`):

| Type | Small | Large |
|---|---|---|
| String | `int` (a number stored as a long) or `embstr` (object and bytes in one allocation) | `raw` |
| List | `listpack` (one contiguous byte array) | `quicklist` (linked list of listpacks) |
| Set | `intset` (sorted array of ints) / `listpack` | `hashtable` |
| Hash | `listpack` | `hashtable` |

A listpack stores elements back to back in a single allocation. Lookup is O(n), but for 128 small
items a linear scan over contiguous memory beats a hash table, and it uses a fraction of the memory.
MiniRedis uses one encoding per type: simpler, faster for large collections, and much heavier for
small ones. Phase 8 measured the cost: a 10-field hash takes 1,351 bytes (§6).

## 3. Expiration (Phase 3)

### 3.1 Data structures

```text
_keyspace     Dictionary<RedisKey, RedisObject>    every key
_expires      Dictionary<RedisKey, long>           only keys WITH a TTL → deadline (Unix ms)
_expiryQueue  PriorityQueue<RedisKey, long>        min-heap ordered by deadline (may hold stale entries)
```

A key is expired when `now > deadline`. `EXPIRE` with a deadline that is not in the future (`deadline ≤ now`)
deletes immediately. Both rules match Redis.

### 3.2 Lazy expiry: correctness

Every read goes through `Database`, which checks the deadline before answering:

```text
TryGet(key)
  ├─ no TTLs at all? → fast path, skip the check
  ├─ deadline passed? → delete key and its TTL, report "missing"
  └─ otherwise       → normal lookup
```

On its own, lazy expiry **leaks memory**: a key that is never read again is never deleted.
The test `Lazy_expiry_alone_does_not_reclaim_memory` demonstrates this.

### 3.3 Active expiry: reclaiming memory

```text
RemoveExpiredKeys(budget):
  while budget left AND heap.min.deadline < now:
      pop (key, deadline)
      if _expires[key] == deadline:  delete key        ← live entry
      else:                          ignore            ← stale entry
  compact heap if mostly stale
```

**Why check `_expires[key] == deadline`?** `EXPIRE k 10` followed by `EXPIRE k 100` leaves two heap
entries. When the 10-second one pops, the key's current deadline is +100 s, so the entry is stale and the
key must survive. The same check covers `PERSIST` (no entry in `_expires`), `DEL`, and a key that was deleted and recreated.

**Work budget.** The executor is single-threaded, so a cycle that deleted 1 million keys at once would freeze
every client. The budget bounds each cycle, and the next cycle continues.

**Compaction.** Each `EXPIRE` adds a heap entry. A client that refreshes a session TTL on every request
would grow the heap forever. When stale entries outnumber live ones (and the heap holds more than 1,024 entries),
the heap is rebuilt from `_expires` with `EnqueueRange`, which uses bottom-up heapify in O(n).

### 3.4 Complexity

| Operation | Cost |
|---|---|
| Lazy check on every access | O(1) average (one extra hash lookup, skipped when no TTLs exist) |
| `EXPIRE` / `SET ... EX` | O(log n) heap insert, plus O(1) amortized compaction |
| `TTL` / `PTTL` / `PERSIST` | O(1) |
| Active cycle | O(k log n) for k examined entries |

### 3.5 How real Redis differs

Redis does not keep a heap. Its active cycle runs about 10 times a second and **samples**: it picks 20 random
keys from the `expires` dictionary, deletes the expired ones, and repeats if more than 25% were expired, within a
CPU-time budget. The result is that at most about 25% of the memory used by keys with a TTL is held by
already-expired keys. Redis can sample cheaply because its own hash table supports picking a random
bucket. .NET's `Dictionary` does not.

| | MiniRedis (heap) | Redis (sampling) |
|---|---|---|
| Finds the expired keys | Exactly, soonest first | Probabilistically |
| Extra memory per TTL | One heap entry (plus stale entries until compaction) | None |
| TTL update cost | O(log n) | O(1) |

### 3.6 Clocks and races

- **Wall clock.** Deadlines are Unix time, so they survive a restart. If the system clock jumps backwards,
  keys live longer; if it jumps forwards, many keys expire at once. Redis has the same property.
- **No races.** In a multithreaded store, the expirer could delete a key between a client's "is it alive?"
  check and its read, or delete a value that a client had just set again. Here, lazy checks run inside the
  command, and the active cycle runs *between* commands on the same executor, so neither interleaving can happen.
- **Not done (yet):** Redis 7 freezes "now" once per command, so a key cannot expire halfway through a
  multi-key command. Our commands read the clock on each access. The difference is microseconds, and only
  visible across multiple keys in one command.

## 4. Execution model (Phases 4 and 6)

### 4.1 Who runs what

| Work | Runs on | Concurrency |
|---|---|---|
| Accepting clients | `TcpServer` accept loop | One task |
| Reading, parsing, writing a client's bytes | One `ClientConnection` task per client | **Concurrent** across clients |
| Executing commands, expiry cycle | `ChannelCommandExecutor` loop (or, in `Lock` mode, the caller inside the global lock) | **One at a time** |

### 4.2 Life of a command

```text
ClientConnection                         ChannelCommandExecutor (single reader)
  ReadAsync → bytes appended to buffer
  parse every complete command → CommandBatch (up to 128)
  ExecuteBatchAsync(batch) ─ WriteAsync ─► Channel (bounded 10,000 work items)
     awaits TaskCompletionSource ◄─┐         │
                                   │         ▼
                                   │      for each command: dispatcher.Execute(db, args)
                                   └──── SetResult         (continuation goes to the thread pool)
  RespWriter → output buffer, one reply per command, in order
  one WriteAsync per read
```

A pipelined client's commands share one hand-off (ADR-016). Anything that replies another way, such as a
server command (`SAVE`), `QUIT` or a protocol error, first runs the commands batched before it, so replies keep
their order.

### 4.3 Why it is correct without locks

- Only the executor loop touches `Database`, and it handles one item at a time, so commands cannot interleave.
- The expiry timer does not touch the database: it posts a work item into the same queue.
- `Channel<T>` publishes each item safely between threads, so whatever one work item wrote is visible to the next,
  even if the loop resumes on a different thread-pool thread.

### 4.4 Details that matter

- **`RunContinuationsAsynchronously`.** Without it, `SetResult` would run the waiting connection's code (reply
  serialization, parsing its next command, starting the socket send) on the executor itself, until that code
  reaches an unfinished `await`. Per-connection work would pile onto the one executor thread. It is a throughput
  issue, not a correctness one: the socket send is asynchronous, so a client that stops reading cannot stall the
  executor either way (§4.6).
- **Bounded queue.** When producers outrun the executor, `WriteAsync` waits. Memory stays bounded, and
  pressure moves back to the clients' TCP windows (backpressure).
- **Exception isolation.** An exception in a command completes that work item with an error. The client gets
  `-ERR internal error`, the error is logged, and the loop continues.
- **Cost.** Each hand-off costs a work item, a closure, a `TaskCompletionSource` and a thread-pool hop.
  Phase 8 measured it at 480–1,240 ns, against 65 ns for the `GET` itself. That is why batching pays off
  (BENCHMARKS.md).

### 4.5 How real Redis differs

Redis runs an `epoll`/`kqueue` **event loop** on its main thread: the same thread reads sockets, parses,
executes and writes (since Redis 6, optional I/O threads can take over reads and writes). MiniRedis
separates I/O (many async tasks) from execution (one loop) with a queue in between. The core guarantee is
the same: commands execute one at a time.

### 4.6 What "atomic" means, and how Phase 6 proves it

**Atomic** here means a command runs as one indivisible step: no other command's reads or writes happen between
its own. Isolation is per command, not per client conversation. Two commands from one client can have
other clients' commands between them.

That is why some operations must be **one command**:

| Pattern | Broken as several commands | Atomic as one command |
|---|---|---|
| Read-modify-write | `GET n` → compute → `SET n` (two clients read 5, both write 6: an update is lost) | `INCR n` |
| Check-then-act | `EXISTS lock` → `SET lock` (both see "free", both take the lock) | `SET lock me NX` |

Both bugs are reproduced *deterministically* in `ConcurrencyTests` by forcing the bad interleaving with two
clients and explicit steps. A race is just an interleaving; tests do not have to hope for it.

**Invariant tests.** The real concurrency tests cannot control the interleaving, so they check facts that
must hold for *every* interleaving. All of them run against both execution modes:

| Scenario | Invariant |
|---|---|
| N clients × M `INCR` | Final value = N·M, and the replies are exactly 1..N·M |
| N clients × M `RPUSH` with numbered items | Length = N·M; each client's items appear in the order it sent them |
| N clients race `SET lock id NX` | Exactly one `OK`, and the lock holds the winner's id |
| `SET PX`/`PEXPIRE`/`GET` with 1–5 ms TTLs, expiry cycle every 1 ms | No command fails; active expiry eventually empties the keyspace |
| A client sends 300 × `GET` of 100 KB and never reads | Other clients are still served |
| Queue capacity 1 | Everything completes (producers wait; nothing fails) |

**Do the tests have teeth?** Removing the `lock` from `LockCommandExecutor` makes all four atomicity
scenarios fail: lost increments, two `SET NX` winners, lost list items, and internal errors from a
`Dictionary` corrupted by concurrent writes. Removing `RunContinuationsAsynchronously` makes **no** test fail,
which is how we learned that it is a performance property (§4.4).

**Head-of-line blocking.** Atomicity has a price. While one command runs, every other client waits, so an
O(n) command such as `KEYS *` on a million keys pauses the whole server. Redis has the same property and
offers `SCAN` (incremental iteration) for that reason.

### 4.7 Why not `ConcurrentDictionary` (option C)

`ConcurrentDictionary` makes each *method call* atomic, but a command is several calls:

- **`SET k v NX`** built from `ContainsKey` then `TryAdd` is check-then-act, so another thread can insert between
  the two calls. `TryAdd` alone would fix this one case. But `NX` combined with `EX` must also write the TTL into
  a second structure (`_expires`), and nothing makes two dictionaries change together.
- **`LPUSH`.** `GetOrAdd(key, _ => new RedisList())` atomically gives everyone the *same* list. Then two
  threads call `Add` on that plain list at once and corrupt it. Every value type would need its own lock.
- **`DEL a b c`, `EXISTS a b`.** Each key is atomic on its own, but another client can see a state "between"
  the keys. Multi-key atomicity needs locks on all the keys, taken in a fixed order to avoid deadlock.
- **Expiry.** `GET` checks the deadline and the active cycle deletes the key, in two different structures,
  so they need coordination again.

Each fix is possible, but together they amount to rewriting Core with fine-grained locking, with many
subtle bugs. The payoff is parallel execution, but commands take microseconds, while the network round trip
is far longer. This is the same reasoning that keeps Redis single-threaded.

## 5. Persistence (Phase 7)

### 5.1 The write path

```text
SAVE / BGSAVE / timer / shutdown
        │
        ▼  executor work item: clients wait for this part only
SnapshotWriter.Serialize(db) ──► SegmentedMemoryStream (1 MB pooled segments) + ChangeCount
        │
        ▼  background: clients are served normally
write dump.mrdb.tmp ──► fsync ──► rename over dump.mrdb ──► record ChangeCount and LASTSAVE
```

The format is described in `SnapshotFormat.cs` and ADR-008, and the strategy in ADR-015.

### 5.2 What a crash leaves behind

| Crash during… | On disk afterwards | On restart |
|---|---|---|
| Serialization (in memory) | The previous snapshot, untouched | Previous snapshot loaded |
| Writing `.tmp` | Previous snapshot plus a partial `.tmp` | Previous snapshot loaded; `.tmp` ignored, and overwritten by the next save |
| Between fsync and rename | Previous snapshot plus a complete `.tmp` | Previous snapshot loaded |
| After the rename | The new snapshot | New snapshot loaded |

The snapshot file is **never** opened for writing. It is only ever replaced whole, by a rename.

### 5.3 Why fsync, and why a checksum anyway

- **The page cache.** `Write` returns once the bytes are in the OS page cache. The OS writes them to disk later,
  in any order it likes. Without an fsync before the rename, the OS could persist the rename (a tiny metadata
  write) before the data. After a power cut, `dump.mrdb` would exist but hold zeros or garbage. This happened in
  practice with ext4 in 2009.
- **The checksum** catches what atomic renames cannot:
  - bit rot on the disk
  - a file truncated by a careless copy or a full disk
  - the missing directory fsync (below)
  - bugs in our own writer
- The exhaustive tests flip every byte and cut the file at every length, and every one of those files is
  rejected. The mutation test that removed the CRC showed something more: a flipped byte in the created-at
  timestamp is *structurally* valid, so the checksum is the **only** defence there.

**Known gap: the directory fsync.** On Linux, a rename is only durable once the *directory* is fsynced.
.NET has no portable API for that. After a power cut you may get the previous snapshot back: still valid,
just older.

### 5.4 Loading

1. Check the magic.
2. Stream the file once to verify the CRC.
3. Parse every entry into a list, validating each length against the bytes that remain, so a lying length
   cannot cause a huge allocation. Duplicates and empty collections are rejected too.
4. Only after all of that succeeds, apply the list to the empty database in one executor work item.
   Keys whose TTL passed while the server was down are skipped.

A damaged file stops the server with a clear message (ADR-015). It is never silently replaced.

### 5.5 How real Redis differs

| | Redis RDB | MiniRedis |
|---|---|---|
| Non-blocking snapshot | `fork()` plus OS copy-on-write | Serialize to memory on the executor, write in the background |
| Format | Compact encodings, optional LZF compression, CRC64 | Plain length-prefixed entries, CRC32 |
| `SAVE` | Blocks the whole server until the file is written | Blocks other clients only while serializing |
| Change tracking | `server.dirty`, counted per change | `ChangeCount`, counted per successful write command (may over-count) |
| Append-only file | Yes (AOF, optionally combined with RDB) | Not implemented |

## 6. Memory layout and overhead (Phase 8)

### 6.1 Measured bytes per key

Live heap after a full GC, with 1,000,000 keys of 12 bytes each, divided by the number of keys
(`dotnet run -c Release --project benchmarks/MiniRedis.Benchmarks -- memory`):

| Value | Bytes per key |
|---|---:|
| String, 8-byte value | 143 |
| String, 64-byte value | 199 |
| String, 64-byte value, with a TTL | 255 |
| List, 10 items of 8 bytes | 607 |
| Set, 10 members of 8 bytes | 879 |
| Hash, 10 fields of 8 + 8 bytes | 1,351 |

### 6.2 Where the bytes go (64-bit .NET)

Every .NET array carries 24 bytes before its data: an object header, a type pointer and the length.
Every object carries 16, and sizes are rounded up to 8 bytes.

| Part | Bytes |
|---|---:|
| `Dictionary` entry (hash 4 + next 4 + key 8 + value reference 8) and its bucket slot (4) | 28 |
| Key `byte[12]`: 24 + 12, rounded up | 40 |
| `RedisString` object: 16 + buffer reference 8 + length 4, rounded up | 32 |
| Value `byte[8]`: 24 + 8 | 32 |
| **Sum** | **132** |

The remaining ~11 bytes per key are unused dictionary capacity: the table grows to the next prime above
double its size, so it is rarely full. With a 64-byte value, the value array grows by 56 bytes:
132 + 56 = 188, against 199 measured.

A **TTL** adds about 56 bytes: an entry in the `_expires` dictionary (28) and an entry in the expiry heap
(key and deadline, 16), plus the unused capacity of both.

The Phase 1 estimate (~115 bytes) forgot that the 24-byte array overhead applies **twice**, once for the key
and once for the value.

### 6.3 What this means

- **Overhead dominates small values.** An 8-byte value costs 143 bytes, so 94% of the memory is bookkeeping.
- **Small collections are the expensive case.** A 10-field hash is a full `Dictionary`, and every field and
  value is its own array. Redis stores such a hash as one *listpack*: a single byte array with the fields
  back to back (§2.5). That is the main memory gap between MiniRedis and Redis for small objects.
- **Possible improvements (not implemented):**
  - store the key's bytes inline with the value
  - give small strings a compact encoding (like Redis `embstr`)
  - give small hashes a listpack-style encoding

  Each one trades code simplicity for memory.
- **A comparison with Redis's `INFO memory` needs a real Redis**, which waits until Docker is available
  (BENCHMARKS.md).
