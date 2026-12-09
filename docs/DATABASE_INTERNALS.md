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
real latency risk. We accept it for now and measure it in Phase 8.

### 1.5 Complexity of Phase 1 commands

| Command | Time | Note |
|---|---|---|
| `GET`, `SET` | O(1) average | Plus O(key length) to hash and copy the key |
| `DEL k1..kN`, `EXISTS k1..kN` | O(N) | N = number of keys given |
| `KEYS pattern` | O(total keys × match cost) | Blocks every client while running |

### 1.6 Rough memory cost of one small string key (64-bit, estimate)

| Part | Bytes |
|---|---|
| Dictionary entry (hash + next + key ref + value ref) + bucket slot | 24 + 4 |
| Key `byte[]` (object header + length + data, padded) | ~32 |
| `RedisString` object | ~24 |
| Value `byte[]` | ~32 |
| **Total** | **~115**, plus unused capacity after a resize |

These are estimates. Phase 8 measures the real numbers.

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
small ones. We will measure that gap in Phase 8.

## 3. Expiration (Phase 3)
*Planned:* expiry table, lazy vs active expiry, heap vs sampling, clocks.

## 4. Execution model (Phases 4 and 6)
*Planned:* the executor loop, atomicity, and why there are no locks in Core.

## 5. Persistence (Phase 7)
*Planned:* snapshot format, crash safety, recovery.

## 6. Memory layout and overhead (Phase 8)
*Planned:* measured bytes per key, allocation profile.
