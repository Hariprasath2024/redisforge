using MiniRedis.Core;
using MiniRedis.Core.Storage;
using MiniRedis.Persistence;
using static MiniRedis.Tests.Persistence.SnapshotTestHelpers;

namespace MiniRedis.Tests.Persistence;

public sealed class SnapshotRoundTripTests
{
    [Fact]
    public void Empty_database_round_trips_to_the_minimum_file()
    {
        var clock = NewClock();
        byte[] file = Save(new Database(clock));

        Assert.Equal(SnapshotFormat.MinimumFileLength, file.Length);
        Assert.Equal(0, Load(file, clock).Count);
    }

    [Fact]
    public void Every_type_round_trips_with_its_ttl()
    {
        var clock = NewClock();
        var db = new Database(clock);

        db.Set(RedisKey.FromString("str"), new RedisString("hello"u8.ToArray()));

        var list = new RedisList();
        list.Items.PushBack("b"u8.ToArray());
        list.Items.PushBack("a"u8.ToArray());
        list.Items.PushBack("b"u8.ToArray()); // lists keep order and duplicates
        db.Set(RedisKey.FromString("list"), list);

        var set = new RedisSet();
        set.Members.Add(RedisKey.FromString("x"));
        set.Members.Add(RedisKey.FromString("y"));
        db.Set(RedisKey.FromString("set"), set);

        var hash = new RedisHash();
        hash.Fields[RedisKey.FromString("name")] = "alice"u8.ToArray();
        hash.Fields[RedisKey.FromString("empty")] = [];
        db.Set(RedisKey.FromString("hash"), hash);

        db.SetExpiry(RedisKey.FromString("list"), db.NowUnixMs + 60_000);

        AssertSameContent(db, Load(Save(db), clock));
    }

    [Fact]
    public void Binary_keys_and_values_survive_exactly()
    {
        var clock = NewClock();
        var db = new Database(clock);
        byte[] binary = [0x00, 0xFF, 0x0D, 0x0A, 0x80, 0x7F];
        db.Set(RedisKey.From(binary), new RedisString(binary));
        db.Set(RedisKey.From([]), new RedisString([])); // empty key and empty value are both legal

        AssertSameContent(db, Load(Save(db), clock));
    }

    [Fact]
    public void A_value_larger_than_one_segment_round_trips()
    {
        var clock = NewClock();
        var db = new Database(clock);
        byte[] big = new byte[SegmentedMemoryStream.SegmentSize * 2 + 123];
        new Random(7).NextBytes(big);
        db.Set(RedisKey.FromString("big"), new RedisString(big));

        AssertSameContent(db, Load(Save(db), clock));
    }

    [Fact]
    public void Keys_already_expired_when_saving_are_not_written()
    {
        var clock = NewClock();
        var db = new Database(clock);
        db.Set(RedisKey.FromString("short"), new RedisString("v"u8.ToArray()));
        db.SetExpiry(RedisKey.FromString("short"), db.NowUnixMs + 100);
        db.Set(RedisKey.FromString("keep"), new RedisString("v"u8.ToArray()));

        clock.Advance(TimeSpan.FromMilliseconds(101));

        var snapshot = SnapshotReader.Read(new MemoryStream(Save(db)));
        Assert.Equal(["keep"], snapshot.Entries.Select(e => e.Key.ToString()));
    }

    [Fact]
    public void Keys_that_expire_while_the_server_is_down_are_skipped_on_load()
    {
        var clock = NewClock();
        var db = new Database(clock);
        db.Set(RedisKey.FromString("session"), new RedisString("v"u8.ToArray()));
        db.SetExpiry(RedisKey.FromString("session"), db.NowUnixMs + 5_000);
        db.Set(RedisKey.FromString("forever"), new RedisString("v"u8.ToArray()));
        byte[] file = Save(db);

        clock.Advance(TimeSpan.FromMinutes(1)); // "the server was down for a minute"

        var restored = new Database(clock);
        var (loaded, expired) = SnapshotReader.Read(new MemoryStream(file)).LoadInto(restored);

        Assert.Equal((1, 1), (loaded, expired));
        Assert.False(restored.ContainsKey(RedisKey.FromString("session")));
    }

    [Fact]
    public void Loading_into_a_non_empty_database_is_refused()
    {
        var clock = NewClock();
        var db = new Database(clock);
        db.Set(RedisKey.FromString("k"), new RedisString("v"u8.ToArray()));
        var snapshot = SnapshotReader.Read(new MemoryStream(Save(db)));

        Assert.Throws<InvalidOperationException>(() => snapshot.LoadInto(db));
    }

    /// <summary>
    /// Model test: many random databases (every type, random binary keys and values, random TTLs) must come back
    /// identical. Seeded, so a failure reproduces exactly.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Random_databases_round_trip(int seed)
    {
        var random = new Random(seed);
        var clock = NewClock();
        var db = new Database(clock);

        for (int i = 0; i < 300; i++)
        {
            var key = RedisKey.From(RandomBytes(random, 0, 12));
            RedisObject value = random.Next(4) switch
            {
                0 => new RedisString(RandomBytes(random, 0, 50)),
                1 => RandomList(random),
                2 => RandomSet(random),
                _ => RandomHash(random),
            };

            db.Set(key, value);
            if (random.Next(3) == 0)
            {
                db.SetExpiry(key, db.NowUnixMs + random.Next(1, 1_000_000));
            }
        }

        AssertSameContent(db, Load(Save(db), clock));
    }

    private static byte[] RandomBytes(Random random, int minLength, int maxLength)
    {
        byte[] bytes = new byte[random.Next(minLength, maxLength + 1)];
        random.NextBytes(bytes);
        return bytes;
    }

    private static RedisList RandomList(Random random)
    {
        var list = new RedisList();
        for (int i = random.Next(1, 20); i > 0; i--)
        {
            list.Items.PushBack(RandomBytes(random, 0, 10));
        }

        return list;
    }

    private static RedisSet RandomSet(Random random)
    {
        var set = new RedisSet();
        for (int i = random.Next(1, 20); i > 0; i--)
        {
            set.Members.Add(RedisKey.From(RandomBytes(random, 0, 10)));
        }

        return set;
    }

    private static RedisHash RandomHash(Random random)
    {
        var hash = new RedisHash();
        for (int i = random.Next(1, 20); i > 0; i--)
        {
            hash.Fields[RedisKey.From(RandomBytes(random, 0, 10))] = RandomBytes(random, 0, 10);
        }

        return hash;
    }
}
