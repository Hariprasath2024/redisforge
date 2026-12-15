# Benchmarks

Phase 8 measured MiniRedis, found the three biggest costs with a profiler, and changed code only where the
before/after numbers justified it. Every number on this page was measured. Rows that are not measured yet
are marked **Pending** and contain no number.

## 1. Environment

| | |
|---|---|
| CPU | AMD Ryzen 7 170, 8 cores / 16 threads |
| RAM | 15 GB |
| OS | Windows 11 Home, build 26300, *Balanced* power plan, **on mains power** |
| .NET | SDK 10.0.405, runtime 10.0.16, Release build, workstation GC unless stated |
| Server settings | Persistence off, default `CommandQueueCapacity` (10,000) |
| Client | The load generator runs **on the same machine**, so it competes with the server for CPU |

## 2. Methodology

1. Release build, no debugger, a warm-up (2 s) before every measured run (8 s).
2. Latency is reported as percentiles (p50/p99/p99.9/max), never as an average.
3. **Noise.** Identical runs (50 connections, pipeline 1) gave 188k–211k req/s, so the noise is about ±6%.
   A difference under about 10% is treated as noise. A change is kept only if it wins in **every**
   interleaved round (base, change, base, change...).
4. **Power.** Runs made on battery are thrown away. On battery, the same binary measured 90k–110k req/s
   instead of about 236k, because the CPU is throttled.
5. MiniRedis and real Redis must run on the same machine, under the same tool (`redis-benchmark`), with the
   same client count, pipeline depth and payload size. Docker is not installed yet, so the Redis comparison
   is **pending** (section 9).
6. **Functional differences that affect a comparison.** Redis has compact encodings (`embstr`, `listpack`)
   and a C event loop. MiniRedis stores every key and value as separate .NET arrays (DATABASE_INTERNALS.md §6).

## 3. Tools

| Tool | Where | Measures |
|---|---|---|
| **BenchmarkDotNet** | `benchmarks/MiniRedis.Benchmarks` | One component in isolation: time and bytes allocated per operation |
| **Memory per key** | `benchmarks/MiniRedis.Benchmarks -- memory` | Live heap bytes per key, with 1M keys |
| **Load generator** | `benchmarks/MiniRedis.LoadTest` | The whole server over TCP: throughput and latency percentiles |
| `redis-benchmark` | Docker image `redis` | The same, from the tool real Redis is usually measured with. Pending |
| `dotnet-trace`, `dotnet-counters` | .NET global tools | Where CPU time goes; GC, thread-pool and lock-contention rates |

### 3.1 The load generator

`MiniRedis.LoadTest` references no MiniRedis project. It speaks RESP over a socket, so it could test real Redis.

- **Closed loop** (default). Each connection sends a request (or a pipeline), waits for the reply, then sends
  the next. This measures the maximum throughput.
- **Open loop** (`--rate N`). A pacer releases requests at fixed intended times, N per second in total, whether
  or not the server keeps up.
- **Coordinated omission.** A closed-loop client that is stuck waiting does not send the requests it *would*
  have sent, so it never records how late they would have been. A slow server "coordinates" with the client to
  hide its own stalls. In open-loop mode the tool measures each request from its **intended** start time, not
  from when it was actually sent (the wrk2 method). It prints both numbers: the uncorrected one is what a naive
  tool would show.
- **Histogram.** Latencies go into a log-linear histogram, like HdrHistogram: 128 sub-buckets per power of two,
  so every percentile is within 1% of the exact value and never below it (`LatencyHistogramTests`).
- **Pacer.** Windows timers tick about every 15 ms, too coarse for microsecond pacing, so the pacer thread spins
  on `Stopwatch`.

```text
dotnet run -c Release --project benchmarks/MiniRedis.LoadTest -- --connections 50 --pipeline 1 --mix mixed
```

`--mix mixed` is 80% `GET`, 20% `SET`, 64-byte values, over 100,000 pre-filled keys.

## 4. Micro-benchmarks (BenchmarkDotNet)

Baseline, before any Phase 8 change. `ShortRun` job, so treat the last digit as noise.

| Component | Benchmark | Time | Allocated |
|---|---|---:|---:|
| Dispatcher | `GET` | 65 ns | 104 B |
| | `SET` | 58 ns | 104 B |
| | `INCR` | 109 ns | 152 B |
| Request parser | RESP `SET`, 64 B value | 102 ns | 208 B |
| | Inline `SET`, 64 B value | 256 ns | 576 B |
| | RESP `SET`, 1 MB value | 154 µs | 1 MB |
| Reply writer | `+OK` | 16 ns | 0 |
| | Integer | 8.8 ns | 0 |
| | Bulk string, 64 B | 21 ns | 0 |
| | Array of 100 bulk strings | 2.7 µs | 0 |
| Snapshot | Serialize 10k / 100k / 1M keys | 0.41 / 4.4 / 44.6 ms | |

### 4.1 Executor hand-off cost (ADR-014)

Time per command, running a trivial command through each executor:

| Callers | Channel | Lock |
|---:|---:|---:|
| 1 | 1,237 ns (559 B) | 84 ns (264 B) |
| 8 | 483 ns (464 B) | 114 ns (264 B) |
| 64 | 479 ns (464 B) | 140 ns (264 B) |

**Reading.** The command itself costs about 65 ns. The channel hand-off (a work item, a closure, a
`TaskCompletionSource` and a thread-pool hop) costs 7–19 times that. With one caller the channel is worst,
because the executor loop goes to sleep after every item and must be woken up again. The lock is cheap without
contention and slows down as callers are added.

The same benchmark with `BatchSize = 16` (one hand-off for 16 commands) is **Pending**.

## 5. Whole server: Channel vs Lock (baseline)

Closed loop, mixed workload, requests per second, average of 2 rounds:

| Executor | Pipeline | 1 conn | 10 conns | 50 conns | 200 conns |
|---|---:|---:|---:|---:|---:|
| Channel | 1 | 15.4k | 152.7k | 213.5k | 210.0k |
| Lock | 1 | 22.8k | 187.0k | 233.8k | 217.9k |
| Channel, *without* `RunContinuationsAsynchronously` | 1 | 18.7k | 51.1k | 48.5k | 44.3k |
| Channel | 16 | 122.6k | 556.8k | 599.5k | 600.0k |
| Lock | 16 | 199.8k | 794.2k | 736.3k | 751.0k |
| Channel, *without* `RunContinuationsAsynchronously` | 16 | 168.3k | 316.4k | 310.4k | 263.0k |

Latency at 50 connections, pipeline 1:

| Executor | p99 | p99.9 |
|---|---:|---:|
| Channel | 0.7–0.9 ms | 6.7–7.0 ms |
| Lock | 1.6–1.7 ms | 10–12 ms |

**Reading.**
- **The lock has higher throughput, and the channel has a better tail.** The lock is not fair: a thread that
  just released it can take it again before older waiters, so some requests wait much longer. The channel
  serves requests first in, first out.
- **`RunContinuationsAsynchronously` is worth about 4× at 50 connections** (213k vs 48k). Without it, the
  executor thread runs every client's continuation itself: writing the reply, parsing the next command and
  starting the socket send. All that connection work then happens on one thread (ADR-002).
- **Pipelining multiplies throughput by about 3** with no server change, because one round trip carries 16 commands.
- Throughput stops growing at about 50 connections: the executor, or one lock, is the bottleneck.

## 6. Profile: where the time went

`dotnet-trace` (CPU samples) and `dotnet-counters`, at 50 connections on the baseline:

| Finding | Evidence |
|---|---|
| **1. Contention on one `CancellationTokenSource`** | `CancellationTokenSource.Registrations` and `Monitor.Enter_Slowpath` were hot; about 380–390 lock contentions per second. Every queued command called `WaitAsync(token)` with the server's single stopping token, and each registration takes that token source's internal lock |
| **2. One hand-off per command** | 440k–660k thread-pool work items per second: more than one per request |
| **3. Allocation and GC** | 188 MB/s at pipeline 1 and 468 MB/s at pipeline 16, about 960 B per command. GC pauses were 10% and 23% of the time |
| Not a problem | The dispatcher's command-name `string` lookup: `String.Ctor` was 0.02% of samples, so it was left alone |

## 7. Optimizations

| # | Change | Result | Decision |
|---|---|---|---|
| A | **Token fix.** Each connection gets its own linked token (`CreateLinkedTokenSource`), and a queued command no longer registers on a token at all | Pipeline 1: 209k → 236k (**+13%**). Pipeline 16: 633k → 678k (**+7%**). Won all 3 interleaved rounds. Max latency fell from 35–48 ms to 18–21 ms | **Kept** |
| B | **Batching** (ADR-016). Every complete command from one socket read becomes one executor work item, up to 128 | **Pending.** All 432 tests and the 8 stress tests pass; the throughput run was made on battery and was thrown away | Pending |
| C | **Server GC** (`DOTNET_gcServer=1`), measured on the baseline | Pipeline 1: about 198k → 211k–236k (+13%). Pipeline 16: about 600k → 740k–824k (+30%). Working set grew from about 103 MB to 157–170 MB | **Pending:** re-measure on top of A and B, then decide |
| | A 64 MB gen0 budget (`DOTNET_GCgen0size`) | No clear gain; p99 rose to 16 ms and p99.9 also got worse | Rejected |

**Why the token fix works.** A `CancellationToken` keeps its registrations in a list protected by a lock.
With one shared token, 50 connections fought over that one lock for every command. A token per connection
spreads registrations over 50 locks. Inside the executor the token was not needed anyway: the executor loop
cancels every queued item when it stops, so a waiting command always finishes.

## 8. Memory per key

Live heap after a full GC, with 1,000,000 keys of 12 bytes each. These do not depend on CPU speed, so they
are valid regardless of power state.

| Value | Bytes per key |
|---|---:|
| String, 8-byte value | 143 |
| String, 64-byte value | 199 |
| String, 64-byte value, with a TTL | 255 |
| List, 10 items of 8 bytes | 607 |
| Set, 10 members of 8 bytes | 879 |
| Hash, 10 fields of 8 + 8 bytes | 1,351 |

Where those bytes go is explained in DATABASE_INTERNALS.md §6.

## 9. Deferred measurements

Phase 8 closed without these. They are not measured, so no numbers are given for them. Batching (B) stays in
the code: its correctness is covered by tests, but its speed gain is unproven.

| Measurement | Needs |
|---|---|
| Batching (B), 3 interleaved rounds against A | Mains power |
| Server GC decision (C), on top of A and B | Mains power |
| Snapshot latency spike: open loop at a fixed rate with 1M keys, with and without `--bgsave-at` | Mains power |
| Coordinated-omission demonstration: corrected vs uncorrected latency during a stall | Mains power |
| Final Channel vs Lock matrix after all changes, and the executor micro-benchmark with `BatchSize = 16` | Mains power |
| MiniRedis vs real Redis 7, same machine, `redis-benchmark` | Docker |
