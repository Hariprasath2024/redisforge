using System.Text;
using MiniRedis.Core;
using MiniRedis.Core.Storage;

namespace MiniRedis.Benchmarks;

/// <summary>
/// Measures live heap bytes per key: the heap after a full GC with N keys stored, minus the heap before, divided by N.
/// </summary>
/// <remarks>
/// Not a BenchmarkDotNet benchmark: its MemoryDiagnoser reports bytes <i>allocated</i> (including garbage), while the
/// question here is how many bytes stay <i>alive</i>.
/// </remarks>
internal static class MemoryPerKey
{
    private const int Keys = 1_000_000;

    public static void Run()
    {
        Console.WriteLine($"Live heap bytes per key, {Keys:N0} keys, 12-byte keys:");
        Measure("string, 8-byte value", _ => new RedisString(new byte[8]));
        Measure("string, 64-byte value", _ => new RedisString(new byte[64]));
        Measure("string, 64-byte value + TTL", _ => new RedisString(new byte[64]), withTtl: true);
        Measure("list, 10 items of 8 bytes", _ =>
        {
            var list = new RedisList();
            for (int i = 0; i < 10; i++)
            {
                list.Items.PushBack(new byte[8]);
            }

            return list;
        });
        Measure("set, 10 members of 8 bytes", _ =>
        {
            var set = new RedisSet();
            for (int i = 0; i < 10; i++)
            {
                set.Members.Add(RedisKey.FromString($"member{i:D2}"));
            }

            return set;
        });
        Measure("hash, 10 fields of 8+8 bytes", _ =>
        {
            var hash = new RedisHash();
            for (int i = 0; i < 10; i++)
            {
                hash.Fields[RedisKey.FromString($"field{i:D3}")] = new byte[8];
            }

            return hash;
        });
    }

    private static void Measure(string name, Func<int, RedisObject> create, bool withTtl = false)
    {
        long before = GC.GetTotalMemory(forceFullCollection: true);

        var db = new Database();
        long deadline = db.NowUnixMs + 3_600_000;
        for (int i = 0; i < Keys; i++)
        {
            var key = RedisKey.From(Encoding.ASCII.GetBytes($"key:{i:D8}"));
            db.Set(key, create(i));
            if (withTtl)
            {
                db.SetExpiry(key, deadline + i);
            }
        }

        long after = GC.GetTotalMemory(forceFullCollection: true);
        GC.KeepAlive(db);
        Console.WriteLine($"  {name,-32} {(after - before) / (double)Keys,8:F0} bytes");
    }
}
