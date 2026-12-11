# Protocol Specification

## Scope
- **RESP2 requests** (Phase 5): arrays of bulk strings, as sent by `redis-cli` and client libraries.
- **Inline commands** (Phase 4): one command per line, for typing by hand.
- **RESP2 replies** (Phase 4): every reply, for both request formats.
- **Not supported:** RESP3 (`HELLO 3`), Pub/Sub push messages, `MULTI`/`EXEC`.

The server picks the format per command from its first byte: `*` starts a RESP request, anything else
starts an inline command. The two formats can be mixed on one connection.

Checked against redis-py 8 with [tests/compatibility/redis_py_check.py](../tests/compatibility/redis_py_check.py).
Clients must use RESP2 (in redis-py, `protocol=2`).

## RESP2 request format

```text
*3\r\n$3\r\nSET\r\n$8\r\ngreeting\r\n$5\r\nhello\r\n
```

| Rule | Detail |
|---|---|
| Header | `*<count>\r\n`: the number of arguments |
| Argument | `$<length>\r\n<length bytes>\r\n`. The bytes are raw, so they may contain `\r\n` or `\0` |
| Count ≤ 0 | `*0\r\n` and `*-1\r\n` are consumed and ignored, with no reply (as in Redis) |
| Split reads | A command may arrive in any number of TCP reads; it runs only once it has fully arrived |
| Bulk terminator | The two bytes after the data must be `\r\n`. Redis skips them without checking; MiniRedis rejects anything else |

## Inline command format

```text
SET greeting "hello world"\r\n
```

| Rule | Detail |
|---|---|
| Line end | `\n`; a preceding `\r` is optional and stripped |
| Separators | Space, tab, `\v`, `\f` (any amount) |
| `"double quotes"` | Allow spaces. Escapes: `\n \r \t \b \a \\ \"` and `\xHH` |
| `'single quotes'` | Allow spaces. Only `\'` is an escape |
| Closing quote | Must be followed by whitespace or the end of the line |
| Blank line | Ignored, no reply |

## RESP2 reply format

| Reply | Bytes |
|---|---|
| Simple string | `+OK\r\n` |
| Error | `-ERR message\r\n` (any `\r`/`\n` in the message is replaced by a space) |
| Integer | `:42\r\n` |
| Bulk string | `$5\r\nhello\r\n` (length in bytes, then the raw bytes) |
| Null bulk string | `$-1\r\n` |
| Null array | `*-1\r\n` |
| Array | `*2\r\n` followed by each element |

## Limits

| Limit | Value | On violation |
|---|---|---|
| Inline line length | 64 KB (Redis `PROTO_INLINE_MAX_SIZE`) | `-ERR Protocol error: too big inline request`, then close |
| Unbalanced quotes | — | `-ERR Protocol error: unbalanced quotes in request`, then close |
| RESP argument count | `MiniRedis:MaxArguments` (1,048,576) | `-ERR Protocol error: invalid multibulk length`, then close |
| RESP bulk length | `MiniRedis:MaxBulkLength` (512 MB, Redis `proto-max-bulk-len`) | `-ERR Protocol error: invalid bulk length`, then close |
| RESP header line (`*n`, `$n`) | 64 KB without `\r\n` | `-ERR Protocol error: too big mbulk count string` (or `bulk`), then close |
| RESP argument prefix | Must be `$` | `-ERR Protocol error: expected '$', got 'x'`, then close |
| RESP bulk terminator | Must be `\r\n` | `-ERR Protocol error: expected CRLF after bulk string`, then close |
| Connected clients | `MiniRedis:MaxClients` (10,000) | `-ERR max number of clients reached`, then close |

After a protocol error the connection is closed, because the server can no longer tell where the next command starts.

## Connection commands

| Command | Behaviour |
|---|---|
| `PING [message]` | `+PONG`, or the message as a bulk string |
| `ECHO message` | The message as a bulk string |
| `COMMAND COUNT` | The number of supported commands. Clients call it on connect |
| `COMMAND DOCS [name ...]` | An empty array (no docs yet). `redis-cli` calls it on start for hints |
| `COMMAND` (no subcommand), other subcommands | An error; the full command table is not implemented |

## Server commands (persistence)

Handled by the server, not Core, because they do file I/O (ADR-012, ADR-015).

| Command | Behaviour | Differences from Redis |
|---|---|---|
| `SAVE` | `+OK` once the snapshot is durable on disk | Other clients are blocked only while the data is serialized, not during disk I/O |
| `BGSAVE [SCHEDULE]` | `+Background saving started`, or `-ERR Background save already in progress` | `SCHEDULE` starts the save at once (there is never another background process to wait for) |
| `LASTSAVE` | Unix time in seconds of the last successful save (or of startup) | — |
| `QUIT` | `+OK`, then the server closes the connection (handled by the server, not Core) |

## Supported commands

| Command | Since | Differences from Redis |
|---|---|---|
| `GET key` | Phase 1 | — |
| `SET key value [NX\|XX] [EX s\|PX ms\|KEEPTTL]` | Phase 1, 3 | `GET`, `EXAT`, `PXAT` not supported |
| `EXPIRE key seconds`, `PEXPIRE key ms` | Phase 3 | Redis 7 options `NX`/`XX`/`GT`/`LT` not supported (arity error) |
| `TTL key`, `PTTL key` | Phase 3 | — |
| `PERSIST key` | Phase 3 | — |
| `APPEND key value` | Phase 2 | — |
| `INCR key`, `DECR key`, `INCRBY key n`, `DECRBY key n` | Phase 6 | — (keeps the TTL; a missing key counts as 0) |
| `LPUSH` / `RPUSH key element [element ...]` | Phase 2 | — |
| `LPOP` / `RPOP key [count]` | Phase 2 | — |
| `LRANGE key start stop` | Phase 2 | — |
| `LLEN key` | Phase 2 | — |
| `SADD` / `SREM key member [member ...]` | Phase 2 | — |
| `SMEMBERS key`, `SISMEMBER key member` | Phase 2 | — |
| `HSET key field value [field value ...]` | Phase 2 | — |
| `HGET key field`, `HDEL key field [field ...]`, `HGETALL key` | Phase 2 | — |
| `DBSIZE` | Phase 7 | — (like Redis, may include expired keys not yet reclaimed) |
| `FLUSHDB [ASYNC\|SYNC]` | Phase 7 | Always synchronous |
| `TYPE key` | Phase 2 | Only `string`, `list`, `set`, `hash` and `none` exist |
| `DEL key [key ...]` | Phase 1 | — |
| `EXISTS key [key ...]` | Phase 1 | — |
| `KEYS pattern` | Phase 1 | Supports `*`, `?`, `\` escapes and classes `[abc]`, `[^abc]`, `[a-z]`. One difference: `[a-]` treats `-` as a literal dash (Redis reads it as a range ending in `]`) |

## Error messages

| Situation | Message |
|---|---|
| Unknown command | `ERR unknown command 'x', with args beginning with: 'a' 'b' ` (echo capped at ~128 bytes) |
| Wrong argument count | `ERR wrong number of arguments for 'get' command` |
| Bad option | `ERR syntax error` |
| Wrong value type | `WRONGTYPE Operation against a key holding the wrong kind of value` |
| Not an integer (strict: no `+`, spaces or leading zeros) | `ERR value is not an integer or out of range` |
| Negative count (`LPOP k -1`) | `ERR value is out of range, must be positive` |
| TTL ≤ 0 in `SET`, or a TTL that overflows | `ERR invalid expire time in 'set' command` (or `'expire'`, `'pexpire'`) |
| `INCR`/`DECR`/`INCRBY`/`DECRBY` result outside 64 bits | `ERR increment or decrement would overflow` |
| `DECRBY k -9223372036854775808` (cannot be negated) | `ERR decrement would overflow` |
| String over 512 MB | `ERR string exceeds maximum allowed size (proto-max-bulk-len)` |
