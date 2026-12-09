# Protocol Specification

> Filled in during Phases 4–5.

## Scope
- **Inline commands** (Phase 4, implemented): one command per line. See below.
- **RESP2 replies** (Phase 4, implemented): every reply, even to inline commands.
- **RESP2 requests** (Phase 5, planned): arrays of bulk strings, as sent by `redis-cli`.
- **Not supported:** RESP3 (`HELLO 3`), Pub/Sub push messages.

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
| Connected clients | `MiniRedis:MaxClients` (10,000) | `-ERR max number of clients reached`, then close |

After a protocol error the connection is closed, because the server can no longer tell where the next command starts.

## Connection commands

| Command | Behaviour |
|---|---|
| `PING [message]` | `+PONG`, or the message as a bulk string |
| `ECHO message` | The message as a bulk string |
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
| `LPUSH` / `RPUSH key element [element ...]` | Phase 2 | — |
| `LPOP` / `RPOP key [count]` | Phase 2 | — |
| `LRANGE key start stop` | Phase 2 | — |
| `LLEN key` | Phase 2 | — |
| `SADD` / `SREM key member [member ...]` | Phase 2 | — |
| `SMEMBERS key`, `SISMEMBER key member` | Phase 2 | — |
| `HSET key field value [field value ...]` | Phase 2 | — |
| `HGET key field`, `HDEL key field [field ...]`, `HGETALL key` | Phase 2 | — |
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
| String over 512 MB | `ERR string exceeds maximum allowed size (proto-max-bulk-len)` |
