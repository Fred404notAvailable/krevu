namespace Todo;

public sealed record Item(string Text, bool Done);

public static class List
{
    public static Item[] Add(Item[] items, string text) => [.. items, new Item(text, false)];
}
