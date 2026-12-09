using System.Diagnostics.CodeAnalysis;
using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Core.Commands;

/// <summary>
/// "Get this key as type T" helpers. Every typed command needs the same three-way answer:
/// found with the right type, missing, or <c>WRONGTYPE</c>.
/// </summary>
/// <remarks>
/// These live in Commands, not on <see cref="Database"/>: storage should not know about
/// <see cref="ErrorReply"/>, which is a command-level concept.
/// <para>Typical use:</para>
/// <code>
/// if (!db.TryGetAs&lt;RedisList&gt;(key, out var list, out var error)) return error;  // WRONGTYPE
/// if (list is null) return NullReply.Instance;                                      // missing
/// // ... use list
/// </code>
/// </remarks>
internal static class TypedAccess
{
    /// <summary>
    /// Returns <c>false</c> (with <paramref name="error"/> set) only for a type mismatch.
    /// A missing key returns <c>true</c> with <paramref name="value"/> = <c>null</c>.
    /// </summary>
    public static bool TryGetAs<T>(
        this Database db,
        RedisKey key,
        out T? value,
        [NotNullWhen(false)] out ErrorReply? error)
        where T : RedisObject
    {
        value = null;
        error = null;

        if (!db.TryGet(key, out var stored))
        {
            return true;
        }

        if (stored is T typed)
        {
            value = typed;
            return true;
        }

        error = ErrorReply.WrongType;
        return false;
    }

    /// <summary>
    /// Like <see cref="TryGetAs{T}"/>, but creates and stores an empty <typeparamref name="T"/> if missing.
    /// </summary>
    /// <remarks>
    /// <b>Validate all arguments before calling this.</b> If a command created the empty collection
    /// and then failed, the empty collection would stay in the keyspace and break the
    /// "no empty collections" invariant.
    /// </remarks>
    public static bool TryGetOrCreate<T>(
        this Database db,
        RedisKey key,
        [NotNullWhen(true)] out T? value,
        [NotNullWhen(false)] out ErrorReply? error)
        where T : RedisObject, new()
    {
        if (!db.TryGetAs(key, out value, out error))
        {
            return false;
        }

        if (value is null)
        {
            value = new T();
            db.Set(key, value);
        }

        return true;
    }
}
