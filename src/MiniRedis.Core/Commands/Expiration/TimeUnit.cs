namespace MiniRedis.Core.Commands.Expiration;

/// <summary>Unit of a TTL argument: <c>EXPIRE</c>/<c>TTL</c>/<c>EX</c> use seconds, <c>PEXPIRE</c>/<c>PTTL</c>/<c>PX</c> milliseconds.</summary>
public enum TimeUnit
{
    Seconds,
    Milliseconds,
}
