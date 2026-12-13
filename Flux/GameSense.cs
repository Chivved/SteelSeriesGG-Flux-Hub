using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Flux;

/// <summary>The one GameSense call Flux makes: unregistering a deleted app's game from SteelSeries GG.</summary>
static class GameSense
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(3) };

    /// <summary>POST /remove_game. Never throws: GG not running just means there's nothing to remove right now.</summary>
    public static async Task RemoveGameAsync(string game)
    {
        try
        {
            var props = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "SteelSeries", "SteelSeries Engine 3", "coreProps.json");
            var address = JsonNode.Parse(File.ReadAllText(props))?["address"]?.GetValue<string>();
            if (string.IsNullOrEmpty(address)) throw new InvalidDataException("no address in coreProps.json");

            using var body = new StringContent(new JsonObject { ["game"] = game }.ToJsonString(), Encoding.UTF8, "application/json");
            using var res = await Http.PostAsync($"http://{address}/remove_game", body);
            Log.Write(res.IsSuccessStatusCode
                ? $"Removed GG game {game}"
                : $"GG didn't remove game {game}: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        }
        catch (Exception ex) { Log.Write($"Could not remove GG game {game} (is GG running?): {ex.Message}"); }
    }
}
