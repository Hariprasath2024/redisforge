using MiniRedis.Core.Commands;
using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;
using static MiniRedis.Tests.TestHelpers;

namespace MiniRedis.Tests.Commands;

/// <summary>
/// Shared setup for command tests: a fresh database plus a helper to run a command as text.
/// </summary>
/// <remarks>
/// xUnit creates a NEW instance of the test class for every test, so each test gets its own
/// empty <see cref="Db"/>: tests cannot affect each other.
/// </remarks>
public abstract class CommandTestBase
{
    private readonly CommandDispatcher _dispatcher = new(BuiltInCommands.All);

    protected Database Db { get; } = new();

    /// <summary><c>Run("SET", "k", "v")</c>.</summary>
    protected Reply Run(params string[] args) => _dispatcher.Execute(Db, Args(args));

    /// <summary>For binary arguments that are not valid text.</summary>
    protected Reply RunBytes(params byte[][] args) => _dispatcher.Execute(Db, args);
}
