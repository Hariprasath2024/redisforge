"""
Compatibility check: drives a running MiniRedis server with the official Python Redis client (redis-py).

This is independent evidence that MiniRedis speaks real RESP: redis-py knows nothing about our code.

Usage:
    python -m venv .venv && .venv/bin/pip install redis      (Windows: .venv\\Scripts\\pip)
    dotnet run --project src/MiniRedis.Server -- --MiniRedis:Port 6390
    python tests/compatibility/redis_py_check.py --port 6390
"""

import argparse
import sys
import time

import redis

checks_passed = 0


def check(name, actual, expected):
    global checks_passed
    if actual != expected:
        print(f"FAIL  {name}: expected {expected!r}, got {actual!r}")
        sys.exit(1)
    checks_passed += 1
    print(f"ok    {name}")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=6379)
    args = parser.parse_args()

    # decode_responses=False: we want raw bytes back, to check binary safety exactly.
    # protocol=2: MiniRedis speaks RESP2 only. Without it, redis-py 8 first tries HELLO 3 (RESP3),
    # gets "unknown command", and falls back to RESP2 with a warning.
    r = redis.Redis(host=args.host, port=args.port, decode_responses=False, protocol=2)

    # Start clean so the script can be rerun against the same server.
    check("FLUSHDB", r.flushdb(), True)
    check("DBSIZE after FLUSHDB", r.dbsize(), 0)

    check("PING", r.ping(), True)
    check("ECHO", r.echo("hello"), b"hello")

    # Strings
    check("SET", r.set("greeting", "hello world"), True)
    check("GET", r.get("greeting"), b"hello world")
    check("GET missing", r.get("missing"), None)
    check("SET NX on existing key", r.set("greeting", "x", nx=True), None)
    check("APPEND", r.append("greeting", "!"), 12)
    check("INCR", r.incr("counter"), 1)
    check("INCRBY", r.incrby("counter", 10), 11)
    check("DECR", r.decr("counter"), 10)

    binary = b"a\r\nb\x00\xff"
    r.set("binary", binary)
    check("binary value round trip", r.get("binary"), binary)

    # Keys
    check("EXISTS", r.exists("greeting", "binary", "missing"), 2)
    check("TYPE", r.type("greeting"), b"string")
    check("KEYS", sorted(r.keys("g*")), [b"greeting"])
    check("DEL", r.delete("binary", "missing"), 1)

    # Expiration
    r.set("session", "abc", ex=100)
    check("TTL", r.ttl("session"), 100)
    check("PERSIST", r.persist("session"), True)
    check("TTL after PERSIST", r.ttl("session"), -1)
    r.set("short", "v", px=100)
    time.sleep(0.3)
    check("key expired", r.get("short"), None)

    # Lists
    check("RPUSH", r.rpush("queue", "a", "b", "c"), 3)
    check("LPUSH", r.lpush("queue", "z"), 4)
    check("LRANGE", r.lrange("queue", 0, -1), [b"z", b"a", b"b", b"c"])
    check("LPOP", r.lpop("queue"), b"z")
    check("RPOP with count", r.rpop("queue", 2), [b"c", b"b"])
    check("LLEN", r.llen("queue"), 1)

    # Sets
    check("SADD", r.sadd("tags", "x", "y", "x"), 2)
    check("SMEMBERS", r.smembers("tags"), {b"x", b"y"})
    check("SISMEMBER", r.sismember("tags", "x"), True)
    check("SREM", r.srem("tags", "x"), 1)

    # Hashes
    check("HSET", r.hset("user:1", mapping={"name": "alice", "age": "30"}), 2)
    check("HGET", r.hget("user:1", "name"), b"alice")
    check("HGETALL", r.hgetall("user:1"), {b"name": b"alice", b"age": b"30"})
    check("HDEL", r.hdel("user:1", "age"), 1)

    # Errors surface as exceptions in the client, exactly as with real Redis.
    try:
        r.lpush("greeting", "x")
        check("WRONGTYPE raised", False, True)
    except redis.ResponseError as error:
        check("WRONGTYPE raised", str(error).startswith("WRONGTYPE"), True)

    # Pipelining: many commands, one round trip. transaction=False because MULTI/EXEC is out of scope.
    pipe = r.pipeline(transaction=False)
    for i in range(1000):
        pipe.set(f"p:{i}", i)
    pipe.get("p:999")
    results = pipe.execute()
    check("pipeline of 1001 commands", (len(results), results[-1]), (1001, b"999"))

    # Persistence
    check("SAVE", r.save(), True)
    check("LASTSAVE is recent", abs(time.time() - r.lastsave().timestamp()) < 10, True)
    check("BGSAVE", r.bgsave(), True)

    print(f"\nAll {checks_passed} checks passed against MiniRedis at {args.host}:{args.port}")


if __name__ == "__main__":
    main()
