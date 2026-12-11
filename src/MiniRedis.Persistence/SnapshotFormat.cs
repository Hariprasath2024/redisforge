namespace MiniRedis.Persistence;

/// <summary>
/// The snapshot file format, version 1 (ADR-008). All fixed-size integers are little-endian.
/// </summary>
/// <remarks>
/// <code>
/// ┌ header ─────────────────────────────────────────────────────────────┐
/// │ magic "MREDIS" (6 bytes) │ version u16 │ created-at i64 (Unix ms)   │
/// ├ entry, repeated ────────────────────────────────────────────────────┤
/// │ type u8 │ has-ttl u8 (0/1) │ [deadline i64] │ key │ value           │
/// ├ footer ─────────────────────────────────────────────────────────────┤
/// │ EOF marker u8 (0xFF) │ entry count (varint) │ CRC32 u32             │
/// └─────────────────────────────────────────────────────────────────────┘
///
/// key, string value, element    = length (varint) + raw bytes
/// list / set value               = count (varint) + that many elements
/// hash value                     = count (varint) + that many (field, value) pairs
/// </code>
/// <para><b>Why each part exists:</b></para>
/// <list type="table">
/// <item><term>Magic</term><description>"Is this even our file?" Catches a wrong path or another program's file.</description></item>
/// <item><term>Version</term><description>Lets a future MiniRedis read old files, or refuse files from a newer version clearly.</description></item>
/// <item><term>Length prefixes</term><description>Binary safety (values may contain anything) and no scanning, like RESP.</description></item>
/// <item><term>Varints</term><description>Most lengths are small: 1 byte instead of 4 or 8.</description></item>
/// <item><term>EOF + count</term><description>Proves the reader saw every entry, and that the writer finished.</description></item>
/// <item><term>CRC32</term><description>Detects truncation, flipped bits and torn writes before anything is trusted.</description></item>
/// </list>
/// </remarks>
public static class SnapshotFormat
{
    public const ushort Version = 1;

    /// <summary>Smallest valid file: header (6 + 2 + 8) + EOF (1) + count 0 (1) + CRC (4).</summary>
    public const int MinimumFileLength = HeaderLength + 1 + 1 + ChecksumLength;

    public const int HeaderLength = 6 + 2 + 8;

    public const int ChecksumLength = 4;

    public const byte EndOfFile = 0xFF;

    public static ReadOnlySpan<byte> Magic => "MREDIS"u8;

    /// <summary>Value type tags. Numbers are part of the format: never renumber them.</summary>
    public enum ValueType : byte
    {
        String = 0,
        List = 1,
        Set = 2,
        Hash = 3,
    }
}
