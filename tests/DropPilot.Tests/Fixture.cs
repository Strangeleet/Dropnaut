using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace DropPilot.Tests;

/// <summary>Access to the sample responses (real ones, with the account data replaced).</summary>
internal static class Fixture
{
    public static string PathOf(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    public static byte[] Bytes(string name) => File.ReadAllBytes(PathOf(name));

    public static string Text(string name) => File.ReadAllText(PathOf(name));

    /// <summary>Deserializes the <c>data</c> object of a single GQL response.</summary>
    public static T Data<T>(string name, JsonTypeInfo<T> type)
        where T : class
    {
        using var document = JsonDocument.Parse(Bytes(name));
        return document.RootElement.GetProperty("data").Deserialize(type)
               ?? throw new InvalidOperationException($"'{name}' contains no data.");
    }

    /// <summary>Deserializes the <c>data</c> object of each response in a GQL batch.</summary>
    public static List<T?> Batch<T>(string name, JsonTypeInfo<T> type)
        where T : class
    {
        using var document = JsonDocument.Parse(Bytes(name));
        return [.. document.RootElement.EnumerateArray().Select(e => e.GetProperty("data").Deserialize(type))];
    }
}
