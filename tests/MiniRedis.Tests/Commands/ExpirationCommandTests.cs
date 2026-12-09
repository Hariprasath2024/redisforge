using MiniRedis.Core.Replies;
using static MiniRedis.Tests.TestHelpers;

namespace MiniRedis.Tests.Commands;

public sealed class ExpirationCommandTests : CommandTestBase
{
    private void Advance(int milliseconds) => Time.Advance(TimeSpan.FromMilliseconds(milliseconds));

    // ---------- the expiry boundary ----------

    [Fact]
    public void Key_is_alive_at_the_deadline_and_gone_one_millisecond_after()
    {
        Run("SET", "k", "v", "EX", "10");

        Advance(10_000); // now == deadline: still alive (expired means now > deadline)
        Assert.Equal(Bulk("v"), Run("GET", "k"));

        Advance(1);
        Assert.Equal(NullReply.Instance, Run("GET", "k"));
        Assert.Equal(Int(0), Run("EXISTS", "k"));
    }

    [Fact]
    public void Px_sets_ttl_in_milliseconds()
    {
        Run("SET", "k", "v", "PX", "250");

        Advance(251);
        Assert.Equal(NullReply.Instance, Run("GET", "k"));
    }

    // ---------- TTL / PTTL ----------

    [Fact]
    public void Ttl_reports_missing_and_persistent_keys_with_negative_codes()
    {
        Assert.Equal(Int(-2), Run("TTL", "missing"));
        Assert.Equal(Int(-2), Run("PTTL", "missing"));

        Run("SET", "k", "v");
        Assert.Equal(Int(-1), Run("TTL", "k"));
        Assert.Equal(Int(-1), Run("PTTL", "k"));
    }

    [Fact]
    public void Ttl_counts_down_and_rounds_to_the_nearest_second()
    {
        Run("SET", "k", "v");
        Assert.Equal(Int(1), Run("EXPIRE", "k", "100"));
        Assert.Equal(Int(100), Run("TTL", "k"));
        Assert.Equal(Int(100_000), Run("PTTL", "k"));

        Advance(1_500); // 98.5 s left
        Assert.Equal(Int(98_500), Run("PTTL", "k"));
        Assert.Equal(Int(99), Run("TTL", "k")); // .5 rounds up

        Advance(100); // 98.4 s left
        Assert.Equal(Int(98), Run("TTL", "k"));
    }

    // ---------- EXPIRE / PEXPIRE ----------

    [Fact]
    public void Expire_on_missing_key_returns_zero()
    {
        Assert.Equal(Int(0), Run("EXPIRE", "missing", "10"));
        Assert.Equal(Int(0), Run("PEXPIRE", "missing", "10"));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    public void Expire_with_non_positive_ttl_deletes_the_key_immediately(string seconds)
    {
        Run("SET", "k", "v");

        Assert.Equal(Int(1), Run("EXPIRE", "k", seconds));
        Assert.Equal(Int(0), Run("EXISTS", "k"));
    }

    [Fact]
    public void Expire_replaces_the_previous_ttl()
    {
        Run("SET", "k", "v", "EX", "10");
        Run("EXPIRE", "k", "100");

        Advance(50_000);
        Assert.Equal(Bulk("v"), Run("GET", "k"));
    }

    [Fact]
    public void Expire_rejects_invalid_values()
    {
        Run("SET", "k", "v");

        Assert.Equal(ErrorReply.NotInteger, Run("EXPIRE", "k", "abc"));
        Assert.Equal(ErrorReply.NotInteger, Run("EXPIRE", "k", "1.5"));
        // × 1000 would overflow a long: must be rejected, not wrap around to a negative deadline.
        Assert.Equal(ErrorReply.InvalidExpireTime("EXPIRE"), Run("EXPIRE", "k", "9223372036854775807"));
        Assert.Equal(ErrorReply.InvalidExpireTime("PEXPIRE"), Run("PEXPIRE", "k", "9223372036854775807"));
        Assert.Equal(Bulk("v"), Run("GET", "k")); // still there
    }

    // ---------- PERSIST ----------

    [Fact]
    public void Persist_removes_the_ttl()
    {
        Run("SET", "k", "v", "EX", "10");

        Assert.Equal(Int(1), Run("PERSIST", "k"));
        Assert.Equal(Int(-1), Run("TTL", "k"));

        Advance(60_000);
        Assert.Equal(Bulk("v"), Run("GET", "k"));
    }

    [Fact]
    public void Persist_returns_zero_without_a_ttl_or_key()
    {
        Run("SET", "k", "v");

        Assert.Equal(Int(0), Run("PERSIST", "k"));
        Assert.Equal(Int(0), Run("PERSIST", "missing"));
    }

    // ---------- which commands keep or clear a TTL ----------

    [Fact]
    public void Set_clears_an_existing_ttl()
    {
        Run("SET", "k", "v1", "EX", "10");
        Run("SET", "k", "v2");

        Assert.Equal(Int(-1), Run("TTL", "k"));
    }

    [Fact]
    public void Set_with_keepttl_keeps_the_existing_ttl()
    {
        Run("SET", "k", "v1", "EX", "10");
        Run("SET", "k", "v2", "KEEPTTL");

        Assert.Equal(Int(10), Run("TTL", "k"));
        Advance(10_001);
        Assert.Equal(NullReply.Instance, Run("GET", "k"));
    }

    [Theory]
    [InlineData("APPEND", "s", "x")]
    [InlineData("RPUSH", "l", "x")]
    [InlineData("SADD", "st", "x")]
    [InlineData("HSET", "h", "f2", "x")]
    public void Modifying_commands_keep_the_ttl(params string[] command)
    {
        Run("SET", "s", "v");
        Run("RPUSH", "l", "v");
        Run("SADD", "st", "v");
        Run("HSET", "h", "f", "v");
        Run("EXPIRE", command[1], "100");

        Run(command);

        Assert.Equal(Int(100), Run("TTL", command[1]));
    }

    [Fact]
    public void Del_on_an_expired_key_returns_zero()
    {
        Run("SET", "k", "v", "EX", "1");
        Advance(1_001);

        Assert.Equal(Int(0), Run("DEL", "k"));
    }

    // ---------- SET option validation ----------

    [Theory]
    [InlineData("EX", "10", "PX", "100")]
    [InlineData("EX", "10", "EX", "10")]
    [InlineData("EX", "10", "KEEPTTL")]
    [InlineData("KEEPTTL", "PX", "100")]
    [InlineData("EX")] // missing value
    public void Set_rejects_conflicting_or_incomplete_ttl_options(params string[] options)
    {
        Assert.Equal(ErrorReply.Syntax, Run(["SET", "k", "v", .. options]));
        Assert.Equal(Int(0), Run("EXISTS", "k")); // nothing written
    }

    [Theory]
    [InlineData("EX", "0")]
    [InlineData("EX", "-1")]
    [InlineData("PX", "0")]
    [InlineData("EX", "9223372036854775807")]
    public void Set_rejects_non_positive_or_overflowing_ttl(string option, string value)
    {
        Assert.Equal(ErrorReply.InvalidExpireTime("SET"), Run("SET", "k", "v", option, value));
        Assert.Equal(Int(0), Run("EXISTS", "k"));
    }

    [Fact]
    public void Set_rejects_non_integer_ttl()
    {
        Assert.Equal(ErrorReply.NotInteger, Run("SET", "k", "v", "EX", "ten"));
    }

    [Fact]
    public void Set_combines_nx_with_ex()
    {
        Assert.Equal(Reply.Ok, Run("SET", "lock", "owner1", "NX", "EX", "30"));
        Assert.Equal(NullReply.Instance, Run("SET", "lock", "owner2", "NX", "EX", "30")); // lock is held

        Advance(30_001); // lock expires
        Assert.Equal(Reply.Ok, Run("SET", "lock", "owner2", "NX", "EX", "30"));
    }

    // ---------- lazy expiry is visible to every command ----------

    [Fact]
    public void Expired_collection_behaves_as_missing_everywhere()
    {
        Run("RPUSH", "list", "a", "b");
        Run("EXPIRE", "list", "1");
        Advance(1_001);

        Assert.Equal(Int(0), Run("LLEN", "list"));
        Assert.Equal(new SimpleStringReply("none"), Run("TYPE", "list"));
        Assert.Empty(Strings(Run("KEYS", "*")));
        Assert.Equal(Int(-2), Run("TTL", "list"));

        // Recreating it starts fresh: old elements and old TTL are gone.
        Assert.Equal(Int(1), Run("RPUSH", "list", "c"));
        Assert.Equal(Int(-1), Run("TTL", "list"));
    }

    // ---------- stale heap entries never delete a live key ----------

    [Fact]
    public void Extending_a_ttl_leaves_a_stale_entry_that_the_cycle_ignores()
    {
        // The Phase 3 briefing question: EXPIRE k 10, then EXPIRE k 100.
        Run("SET", "k", "v");
        Run("EXPIRE", "k", "10");
        Run("EXPIRE", "k", "100");

        Advance(11_000); // the first heap entry (deadline +10 s) is now due
        Assert.Equal(0, Db.RemoveExpiredKeys(maxEntries: 100));
        Assert.Equal(Bulk("v"), Run("GET", "k"));
    }

    [Fact]
    public void Persisted_key_is_not_removed_by_the_cycle()
    {
        Run("SET", "k", "v", "EX", "10");
        Run("PERSIST", "k");

        Advance(11_000);
        Assert.Equal(0, Db.RemoveExpiredKeys(maxEntries: 100));
        Assert.Equal(Bulk("v"), Run("GET", "k"));
    }

    [Fact]
    public void Recreated_key_is_not_removed_by_the_old_entry()
    {
        Run("SET", "k", "old", "EX", "10");
        Run("DEL", "k");
        Run("SET", "k", "new"); // no TTL

        Advance(11_000);
        Assert.Equal(0, Db.RemoveExpiredKeys(maxEntries: 100));
        Assert.Equal(Bulk("new"), Run("GET", "k"));
    }
}
