namespace MiniRedis.LoadTest;

/// <summary>Command-line settings, given as <c>--name value</c> pairs.</summary>
public sealed record LoadOptions
{
    public string Host { get; private init; } = "127.0.0.1";

    public int Port { get; private init; } = 6379;

    public int Connections { get; private init; } = 50;

    /// <summary>Commands sent together before waiting for replies.</summary>
    public int Pipeline { get; private init; } = 1;

    public double WarmupSeconds { get; private init; } = 2;

    public double DurationSeconds { get; private init; } = 8;

    /// <summary><c>ping</c>, <c>get</c>, <c>set</c>, <c>incr</c> or <c>mixed</c> (80% GET, 20% SET).</summary>
    public string Mix { get; private init; } = "mixed";

    public int ValueSize { get; private init; } = 64;

    public int Keys { get; private init; } = 100_000;

    /// <summary>0 = closed loop (as fast as possible). Otherwise open loop: total requests per second.</summary>
    public int Rate { get; private init; }

    /// <summary>Send <c>BGSAVE</c> this many seconds into the measured period. 0 = never.</summary>
    public double BgsaveAtSeconds { get; private init; }

    /// <summary>Use the keys already on the server instead of filling it first.</summary>
    public bool SkipFill { get; private init; }

    public static LoadOptions Parse(string[] args)
    {
        var options = new LoadOptions();
        for (int i = 0; i < args.Length; i += 2)
        {
            if (i + 1 >= args.Length)
            {
                throw new ArgumentException($"Missing value for {args[i]}.");
            }

            string value = args[i + 1];
            options = args[i] switch
            {
                "--host" => options with { Host = value },
                "--port" => options with { Port = int.Parse(value) },
                "--connections" => options with { Connections = int.Parse(value) },
                "--pipeline" => options with { Pipeline = int.Parse(value) },
                "--warmup" => options with { WarmupSeconds = double.Parse(value) },
                "--duration" => options with { DurationSeconds = double.Parse(value) },
                "--mix" => options with { Mix = value },
                "--value-size" => options with { ValueSize = int.Parse(value) },
                "--keys" => options with { Keys = int.Parse(value) },
                "--rate" => options with { Rate = int.Parse(value) },
                "--bgsave-at" => options with { BgsaveAtSeconds = double.Parse(value) },
                "--skip-fill" => options with { SkipFill = bool.Parse(value) },
                _ => throw new ArgumentException($"Unknown option {args[i]}."),
            };
        }

        if (options.Connections < 1 || options.Pipeline < 1 || options.Keys < 1 || options.Rate < 0)
        {
            throw new ArgumentException("--connections, --pipeline and --keys must be positive; --rate must not be negative.");
        }

        if (options.Mix is not ("ping" or "get" or "set" or "incr" or "mixed"))
        {
            throw new ArgumentException($"Unknown mix '{options.Mix}'.");
        }

        return options;
    }
}
