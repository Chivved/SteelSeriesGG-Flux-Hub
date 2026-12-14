using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Flux;

/// <summary>
/// Reads an app's config.json (comments and trailing commas allowed) and changes values in place,
/// so the user's // comments, order and formatting survive. Keys not in the file are added at the end.
/// Writes atomically (temp file, then move).
/// </summary>
static class ConfigFile
{
    static readonly JsonDocumentOptions ReadOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    static readonly JsonSerializerOptions WriteOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static JsonObject Read(string path) =>
        JsonNode.Parse(File.ReadAllText(path), null, ReadOptions) as JsonObject
        ?? throw new InvalidDataException("config.json is not a JSON object.");

    public static void SetValues(string path, IReadOnlyList<KeyValuePair<string, JsonNode>> changes)
    {
        if (changes.Count == 0) return;
        byte[] result;
        if (File.Exists(path))
        {
            var bytes = File.ReadAllBytes(path);
            try { result = Patch(bytes, changes); }
            catch (JsonException ex) { throw new InvalidDataException($"config.json has a syntax error ({ex.Message}). Fix it by hand first.", ex); }
        }
        else
        {
            var obj = new JsonObject();
            foreach (var (key, value) in changes) obj[key] = value.DeepClone();
            result = Encoding.UTF8.GetBytes(obj.ToJsonString(new JsonSerializerOptions(WriteOptions) { WriteIndented = true }) + Environment.NewLine);
        }

        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, result);
        // The app checks its config.json every second; if it's reading it right now, replacing the file
        // fails for a moment. Try again shortly instead of losing the change.
        for (int attempt = 1; ; attempt++)
        {
            try { File.Move(tmp, path, overwrite: true); break; }
            catch (IOException) when (attempt < 5) { System.Threading.Thread.Sleep(40); }
            catch (UnauthorizedAccessException) when (attempt < 5) { System.Threading.Thread.Sleep(40); }
        }
    }

    static byte[] Patch(byte[] bytes, IReadOnlyList<KeyValuePair<string, JsonNode>> changes)
    {
        int bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        var reader = new Utf8JsonReader(bytes.AsSpan(bom), new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });

        // Byte range of each top-level property's value.
        var spans = new Dictionary<string, (int Start, int End)>(StringComparer.Ordinal);
        int objectOpen = -1, lastValueEnd = -1;
        while (reader.Read())
        {
            if (reader.CurrentDepth == 0 && reader.TokenType == JsonTokenType.StartObject)
                objectOpen = bom + (int)reader.TokenStartIndex;
            else if (reader.CurrentDepth == 1 && reader.TokenType == JsonTokenType.PropertyName)
            {
                string name = reader.GetString()!;
                reader.Read();
                int start = bom + (int)reader.TokenStartIndex, end;
                switch (reader.TokenType)
                {
                    case JsonTokenType.StartObject:
                    case JsonTokenType.StartArray:
                        reader.Skip();
                        end = bom + (int)reader.TokenStartIndex + 1;
                        break;
                    case JsonTokenType.String:
                        end = start + reader.ValueSpan.Length + 2; // raw (still escaped) text plus quotes
                        break;
                    default:
                        end = start + reader.ValueSpan.Length;
                        break;
                }
                spans[name] = (start, end);
                lastValueEnd = end;
            }
        }
        if (objectOpen < 0) throw new InvalidDataException("config.json is not a JSON object.");

        string newline = Encoding.UTF8.GetString(bytes).Contains("\r\n") ? "\r\n" : "\n";
        var edits = new List<(int Pos, int Length, string Text)>();
        var added = new List<string>();
        foreach (var (key, value) in changes)
        {
            // Arrays: one element per line, so lists (e.g. keybinds) stay readable by hand.
            string json = value is JsonArray arr && arr.Count > 0
                ? "[" + newline + "    " + string.Join("," + newline + "    ", arr.Select(e => e?.ToJsonString(WriteOptions) ?? "null")) + newline + "  ]"
                : value.ToJsonString(WriteOptions);
            if (spans.TryGetValue(key, out var span)) edits.Add((span.Start, span.End - span.Start, json));
            else added.Add($"  {JsonSerializer.Serialize(key, WriteOptions)}: {json}");
        }
        if (added.Count > 0)
        {
            if (lastValueEnd >= 0)
                edits.Add((lastValueEnd, 0, "," + newline + string.Join("," + newline, added)));
            else
                edits.Add((objectOpen + 1, 0, newline + string.Join("," + newline, added) + newline));
        }

        edits.Sort((a, b) => a.Pos.CompareTo(b.Pos));
        using var output = new MemoryStream(bytes.Length + 256);
        int cursor = 0;
        foreach (var (pos, length, text) in edits)
        {
            output.Write(bytes, cursor, pos - cursor);
            var data = Encoding.UTF8.GetBytes(text);
            output.Write(data, 0, data.Length);
            cursor = pos + length;
        }
        output.Write(bytes, cursor, bytes.Length - cursor);
        return output.ToArray();
    }
}
