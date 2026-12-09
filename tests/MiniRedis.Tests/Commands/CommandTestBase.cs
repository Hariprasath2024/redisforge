using Microsoft.Extensions.Time.Testing;
using MiniRedis.Core.Commands;
using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;
using static MiniRedis.Tests.TestHelpers;

namespace MiniRedis.Tests.Commands;

/// <summary>
/// Shared setup for command tests: a fresh database on a fake clock, plus a helper to run a command as text.
/// </summary>
/// <remarks>
/// xUnit creates a NEW instance of the test class for every test, so each test gets its own
/// empty <see cref="Db"/> and its own clock: tests cannot affect each other.
/// </remarks>
public abstract class CommandTestBase
{
    private readonly CommandDispatcher _dispatcher = new(BuiltInCommands.All);

    protected CommandTestBase()
    {
        Db = new Database(Time);
    }

    /// <summary>Time only moves when a test calls <c>Time.Advance(...)</c>: no sleeps, no flakiness.</summary>
    protected FakeTimeProvider Time { get; } = new();

    protected Database Db { get; }

    /// <summary><c>Run("SET", "k", "v")</c>.</summary>
    protected Reply Run(params string[] args) => _dispatcher.Execute(Db, Args(args));

    /// <summary>For binary arguments that are not valid text.</summary>
    protected Reply RunBytes(params byte[][] args) => _dispatcher.Execute(Db, args);
}
