using MiniRedis.Core.Storage;

namespace MiniRedis.Tests.Core;

public sealed class DequeTests
{
    private static int[] Contents(Deque<int> deque) =>
        Enumerable.Range(0, deque.Count).Select(i => deque[i]).ToArray();

    [Fact]
    public void Push_and_pop_at_both_ends()
    {
        var deque = new Deque<int>();
        deque.PushBack(2);
        deque.PushBack(3);
        deque.PushFront(1);

        Assert.Equal(new[] { 1, 2, 3 }, Contents(deque));
        Assert.Equal(1, deque.PopFront());
        Assert.Equal(3, deque.PopBack());
        Assert.Equal(2, deque.PopFront());
        Assert.Equal(0, deque.Count);
    }

    [Fact]
    public void PushFront_wraps_from_slot_zero_to_the_end()
    {
        var deque = new Deque<int>(capacity: 4);
        deque.PushFront(1); // head moves from 0 to 3, the last slot
        deque.PushFront(0);

        Assert.Equal(new[] { 0, 1 }, Contents(deque));
    }

    [Fact]
    public void Grows_correctly_while_wrapped()
    {
        // This is the classic ring-buffer bug: growing when the items wrap around the end.
        var deque = new Deque<int>(capacity: 4);
        deque.PushBack(1);
        deque.PushBack(2);
        deque.PushBack(3);
        deque.PushBack(4);
        deque.PopFront();
        deque.PopFront(); // head = 2:  [ . . 3 4 ]
        deque.PushBack(5);
        deque.PushBack(6); // wrapped:  [ 5 6 3 4 ], full

        deque.PushBack(7); // must unwrap into the new array: [ 3 4 5 6 7 . . . ]

        Assert.Equal(new[] { 3, 4, 5, 6, 7 }, Contents(deque));
    }

    [Fact]
    public void Popping_an_empty_deque_throws()
    {
        var deque = new Deque<int>();

        Assert.Throws<InvalidOperationException>(() => deque.PopFront());
        Assert.Throws<InvalidOperationException>(() => deque.PopBack());
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    public void Indexer_rejects_out_of_range(int index)
    {
        var deque = new Deque<int>();
        deque.PushBack(10);
        deque.PushBack(20);

        Assert.Throws<ArgumentOutOfRangeException>(() => deque[index]);
    }

    [Fact]
    public void Behaves_like_a_reference_model_under_random_operations()
    {
        // Model-based testing: run thousands of random operations against our deque AND against a
        // simple, trusted implementation (LinkedList), and require identical behaviour at every step.
        // This finds wrap-around and growth bugs that hand-written cases miss.
        var random = new Random(12345); // fixed seed, so a failure is reproducible
        var deque = new Deque<int>();
        var model = new LinkedList<int>();

        for (int i = 0; i < 20_000; i++)
        {
            switch (random.Next(4))
            {
                case 0:
                    deque.PushFront(i);
                    model.AddFirst(i);
                    break;
                case 1:
                    deque.PushBack(i);
                    model.AddLast(i);
                    break;
                case 2 when model.Count > 0:
                    Assert.Equal(model.First!.Value, deque.PopFront());
                    model.RemoveFirst();
                    break;
                case 3 when model.Count > 0:
                    Assert.Equal(model.Last!.Value, deque.PopBack());
                    model.RemoveLast();
                    break;
            }

            Assert.Equal(model.Count, deque.Count);
        }

        Assert.Equal(model, Contents(deque));
    }
}
