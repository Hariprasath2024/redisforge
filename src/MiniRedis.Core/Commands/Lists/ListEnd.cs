namespace MiniRedis.Core.Commands.Lists;

/// <summary>Which end of a list a push/pop command works on. Head = left (L...), Tail = right (R...).</summary>
public enum ListEnd
{
    Head,
    Tail,
}
