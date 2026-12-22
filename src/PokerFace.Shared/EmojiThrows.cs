namespace PokerFace.Shared;

public static class EmojiThrows
{
    public static IReadOnlyList<string> Allowed { get; } = Array.AsReadOnly(["✈️", "🏀", "⚾", "🤘"]);
    public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(125);
}
