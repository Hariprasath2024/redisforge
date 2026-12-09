namespace MiniRedis.Core.Storage;

/// <summary>
/// A binary-safe string value with spare capacity for cheap <c>APPEND</c>s.
/// </summary>
/// <remarks>
/// <para>
/// <b>Layout</b>, the same idea as Redis SDS and <see cref="List{T}"/>:
/// </para>
/// <code>
///  _buffer: [ H | e | l | l | o | . | . | . ]
///             └──── _length = 5 ────┘└ spare ┘
/// </code>
/// <para>
/// <b>Growth.</b> Reallocating to the exact size on every append makes N appends cost
/// 1 + 2 + … + N = O(N²) byte copies. Instead we over-allocate: double the size while under 1 MB,
/// then add 1 MB at a time (Redis's SDS rule, which caps wasted space on big strings).
/// Each append is then O(1) amortized for small strings.
/// </para>
/// <para>
/// <b>Why handing out <see cref="Value"/> without copying is safe.</b> Appends only ever write
/// <i>after</i> <c>_length</c>, so the bytes of an earlier <see cref="Value"/> slice are never
/// overwritten. If the buffer grows, the old slice keeps pointing at the old array, which the GC
/// keeps alive while the slice is in use. (An in-place command such as <c>SETRANGE</c> would break
/// this, so it would need copy-on-write.)
/// </para>
/// <para>
/// <b>Ownership:</b> the constructor takes ownership of the array passed in (no copy).
/// The caller must not modify it afterwards.
/// </para>
/// </remarks>
public sealed class RedisString(byte[] value) : RedisObject
{
    /// <summary>Redis's default <c>proto-max-bulk-len</c>: 512 MB.</summary>
    public const int MaxLength = 512 * 1024 * 1024;

    private const int MaxPreallocation = 1024 * 1024;

    private byte[] _buffer = value;
    private int _length = value.Length;

    public override string TypeName => "string";

    /// <summary>The used bytes only. No copy.</summary>
    public ReadOnlyMemory<byte> Value => _buffer.AsMemory(0, _length);

    public int Length => _length;

    /// <summary>Allocated size, including spare room. Exposed so tests can verify the growth policy.</summary>
    public int Capacity => _buffer.Length;

    /// <summary>Appends bytes. Callers must first check the result stays within <see cref="MaxLength"/>.</summary>
    public void Append(ReadOnlySpan<byte> data)
    {
        if (data.Length > MaxLength - _length)
        {
            // Our own bug if reached: AppendCommand validates first and returns an error reply.
            throw new InvalidOperationException("String would exceed the maximum length.");
        }

        int required = _length + data.Length;
        if (required > _buffer.Length)
        {
            int newCapacity = required < MaxPreallocation ? required * 2 : required + MaxPreallocation;
            var newBuffer = new byte[newCapacity];
            _buffer.AsSpan(0, _length).CopyTo(newBuffer);
            _buffer = newBuffer;
        }

        data.CopyTo(_buffer.AsSpan(_length));
        _length = required;
    }
}
