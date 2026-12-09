# Benchmarks

> Filled in during Phase 8. No numbers are published until they are measured.

## Methodology rules
1. MiniRedis and real Redis run on the **same machine**, under the **same tool**
   (`redis-benchmark`), with the same client count, pipeline depth and payload size.
2. Release build, no debugger attached, warm-up before measuring.
3. Report the environment: CPU, OS, .NET version, Redis version, Docker or native.
4. Report latency percentiles (p50/p99/p99.9), not just averages.
5. State the functional differences that affect the comparison (for example, Redis
   compact encodings and our lack of them).

## Results
*Pending Phase 8.*
