using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kirinuki.Core.Editing;

public static class EditStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Serialize(EditDocument document) => JsonSerializer.Serialize(document, JsonOptions);

    /// <summary>Returns null when the file is missing or unreadable, so editing restarts from the original.</summary>
    public static EditDocument? Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var document = JsonSerializer.Deserialize<EditDocument>(File.ReadAllText(path), JsonOptions);
            if (document is null) return null;
            document.Annotations ??= [];
            return document;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    public static void Save(string path, EditDocument document)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(document, new JsonSerializerOptions(JsonOptions) { WriteIndented = true }));
    }
}
