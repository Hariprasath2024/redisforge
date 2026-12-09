# Protocol Specification

> Filled in during Phases 4–5.

## Scope (planned)
- **Inline commands** (Phase 4): `COMMAND arg1 arg2\r\n`.
- **RESP2** (Phase 5): requests as arrays of bulk strings; replies as simple strings,
  errors, integers, bulk strings (including null) and arrays.
- **Not supported:** RESP3 (`HELLO 3` returns an error), Pub/Sub push messages.

## Limits (planned)
Maximum bulk length, maximum arguments per command, and maximum inline line length.
These are configurable, and a violation closes the connection with an error.

## Supported commands

| Command | Since | Differences from Redis |
|---|---|---|
| `GET key` | Phase 1 | — |
| `SET key value [NX\|XX]` | Phase 1 | `EX`/`PX`/`KEEPTTL` planned for Phase 3. `GET`, `EXAT`, `PXAT` not supported |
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
