namespace MiniRedis.Core.Storage;

/// <summary>
/// A double-ended queue backed by a ring buffer: O(1) push/pop at both ends and O(1) indexing.
/// </summary>
/// <remarks>
/// <para>
/// Items live in one array. <c>_head</c> is the physical slot of the first item, and the items
/// continue to the right, <b>wrapping around</b> to slot 0 when they reach the end:
/// </para>
/// <code>
///  slot:    0   1   2   3   4   5
///         [ E | F | . | . | C | D ]      logical order: C D E F
///                           ^head=4      count = 4
/// </code>
/// <para>
/// Logical index <c>i</c> lives at physical slot <c>(head + i) % capacity</c>.
/// PushFront moves head one slot left (wrapping to the end); PushBack writes after the last item.
/// </para>
/// <para>
/// When full, the capacity doubles. We cannot just <c>Array.Resize</c>: in the picture above the
/// result would be <c>[E F . . C D . . . . . .]</c>, and walking right from head (C D, then empty
/// slots) gives the wrong order. Growing <b>unwraps</b> the items into the new array, so head becomes 0.
/// </para>
/// <para>Not thread-safe (ADR-002). Never shrinks, like <see cref="Queue{T}"/>.</para>
/// </remarks>
public sealed class Deque<T>
{
    private const int MinimumGrowCapacity = 4;

    private T[] _buffer;
    private int _head;
    private int _count;

    public Deque(int capacity = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        _buffer = capacity == 0 ? [] : new T[capacity];
    }

    public int Count => _count;

    /// <summary>Item at logical position <paramref name="index"/> (0 = front). O(1).</summary>
    public T this[int index]
    {
        get
        {
            // Casting to uint folds "index < 0" and "index >= count" into one comparison:
            // a negative int becomes a huge uint.
            if ((uint)index >= (uint)_count)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }

            return _buffer[PhysicalIndex(index)];
        }
    }

    /// <summary>Amortized O(1).</summary>
    public void PushFront(T item)
    {
        EnsureSpaceForOneMore();
        _head = _head == 0 ? _buffer.Length - 1 : _head - 1;
        _buffer[_head] = item;
        _count++;
    }

    /// <summary>Amortized O(1).</summary>
    public void PushBack(T item)
    {
        EnsureSpaceForOneMore();
        _buffer[PhysicalIndex(_count)] = item;
        _count++;
    }

    /// <summary>O(1). Throws if empty.</summary>
    public T PopFront()
    {
        ThrowIfEmpty();
        T item = _buffer[_head];
        _buffer[_head] = default!; // drop the reference so the GC can reclaim the item
        _head = _head + 1 == _buffer.Length ? 0 : _head + 1;
        _count--;
        return item;
    }

    /// <summary>O(1). Throws if empty.</summary>
    public T PopBack()
    {
        ThrowIfEmpty();
        int tail = PhysicalIndex(_count - 1);
        T item = _buffer[tail];
        _buffer[tail] = default!;
        _count--;
        return item;
    }

    /// <summary>Maps a logical index to a slot. A compare-and-subtract is cheaper than <c>%</c>.</summary>
    private int PhysicalIndex(int logicalIndex)
    {
        int index = _head + logicalIndex;
        return index >= _buffer.Length ? index - _buffer.Length : index;
    }

    private void EnsureSpaceForOneMore()
    {
        if (_count == _buffer.Length)
        {
            Grow();
        }
    }

    private void Grow()
    {
        int newCapacity = Math.Max(MinimumGrowCapacity, checked(_buffer.Length * 2));
        var newBuffer = new T[newCapacity];

        // Copy in two segments: [head .. end of array], then the wrapped part [0 .. rest].
        int firstSegment = Math.Min(_count, _buffer.Length - _head);
        Array.Copy(_buffer, _head, newBuffer, 0, firstSegment);
        Array.Copy(_buffer, 0, newBuffer, firstSegment, _count - firstSegment);

        _buffer = newBuffer;
        _head = 0;
    }

    private void ThrowIfEmpty()
    {
        if (_count == 0)
        {
            throw new InvalidOperationException("The deque is empty.");
        }
    }
}
