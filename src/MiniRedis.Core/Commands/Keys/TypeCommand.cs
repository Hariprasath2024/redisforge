using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Core.Commands.Keys;

/// <summary>
/// <c>TYPE key</c>: <c>string</c>, <c>list</c>, <c>set</c>, <c>hash</c>, or <c>none</c> if missing. O(1).
/// </summary>
/// <remarks>The reply is a simple string (<c>+list</c>), not a bulk string, which matches Redis.</remarks>
public sealed class TypeCommand : ICommand
{
    private static readonly SimpleStringReply None = new("none");

    public string Name => "TYPE";

    public int Arity => 2;


    public bool IsWrite => false;

    public Reply Execute(Database db, ReadOnlySpan<byte[]> args) =>
        db.TryGet(RedisKey.From(args[1]), out var value)
            ? new SimpleStringReply(value.TypeName)
            : None;
}
