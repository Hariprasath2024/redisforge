namespace MiniRedis.Core.Storage;

/// <summary>A binary-safe string value.</summary>
/// <remarks>
/// <b>Ownership rule:</b> the object takes ownership of the array passed in. It does not copy it,
/// to avoid doubling memory for large values. The caller must not modify that array afterwards.
/// Today the array comes from a freshly parsed request, so nobody else holds it.
/// (Keys are copied, values are not. Mutating a key corrupts the dictionary itself;
/// mutating a value would "only" change data. See DATABASE_INTERNALS.md §1.)
/// </remarks>
public sealed class RedisString(byte[] value) : RedisObject
{
    public byte[] Value { get; } = value;
}
