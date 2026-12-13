using System.Text;
using System.Text.Json.Nodes;

namespace Ambient;

/// <summary>Minimal client for SteelSeries GG's local GameSense API, sending full 128x40 bitmaps.</summary>
public class GameSense
{
    private const string Game = "AMBIENT_OLED";
    private const string Event = "MEDIA";
    private const string ImageKey = "image-data-128x40";
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(3) };
    private string? _address;
    private int _value;

    public string Address => _address ??= ReadAddress();
    public void ResetAddress() => _address = null;

    private static string ReadAddress()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SteelSeries", "SteelSeries Engine 3", "coreProps.json");
        var props = JsonNode.Parse(File.ReadAllText(path))!;
        return "http://" + props["address"]!.GetValue<string>();
    }

    private async Task PostAsync(string path, string json)
    {
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var res = await _http.PostAsync(Address + path, content);
        if (!res.IsSuccessStatusCode)
            throw new Exception($"{path} -> {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
    }

    public async Task RegisterAsync()
    {
        await PostAsync("/game_metadata", new JsonObject
        {
            ["game"] = Game,
            ["game_display_name"] = "Ambient",
            ["developer"] = "Local",
            ["deinitialize_timer_length_ms"] = 60000,
        }.ToJsonString());

        var blank = new JsonArray();
        for (int i = 0; i < Canvas.W * Canvas.H / 8; i++) blank.Add(0);
        await PostAsync("/bind_game_event", new JsonObject
        {
            ["game"] = Game,
            ["event"] = Event,
            ["min_value"] = 0,
            ["max_value"] = 100,
            ["icon_id"] = 0,
            ["value_optional"] = true,
            ["handlers"] = new JsonArray(new JsonObject
            {
                ["device-type"] = "screened-128x40",
                ["zone"] = "one",
                ["mode"] = "screen",
                ["datas"] = new JsonArray(new JsonObject { ["has-text"] = false, ["image-data"] = blank }),
            }),
        }.ToJsonString());
    }

    public Task SendImageAsync(byte[] frame)
    {
        _value = (_value + 1) % 100; // always change the value so GG never treats a frame as a duplicate
        var sb = new StringBuilder(4000);
        sb.Append("{\"game\":\"").Append(Game).Append("\",\"event\":\"").Append(Event)
          .Append("\",\"data\":{\"value\":").Append(_value).Append(",\"frame\":{\"").Append(ImageKey).Append("\":[");
        for (int i = 0; i < frame.Length; i++) { if (i > 0) sb.Append(','); sb.Append(frame[i]); }
        sb.Append("]}}}");
        return PostAsync("/game_event", sb.ToString());
    }

    public Task StopAsync() => PostAsync("/stop_game", new JsonObject { ["game"] = Game }.ToJsonString());
}
