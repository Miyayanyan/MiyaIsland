using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MiyaIsland.Models;

namespace MiyaIsland.Services;

public sealed class LyricService
{
    private static readonly Regex TimeTag = new(@"\[(\d{1,3}):(\d{2}(?:\.\d{1,3})?)\]", RegexOptions.Compiled);
    private readonly HttpClient _client = new();
    private readonly string _cacheFolder;

    public LyricService()
    {
        _client.DefaultRequestHeaders.UserAgent.ParseAdd("MiyaIsland/0.7 (personal Windows lyric display)");
        _client.Timeout = TimeSpan.FromSeconds(12);
        _cacheFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MiyaIsland",
            "lyrics");
        Directory.CreateDirectory(_cacheFolder);
    }

    public string MakeTrackKey(string title, string artist) =>
        $"{Normalize(title)}|{Normalize(artist)}";

    public async Task<IReadOnlyList<LyricLine>> GetLyricsAsync(
        string title,
        string artist,
        TimeSpan duration,
        CancellationToken token = default)
    {
        var key = MakeTrackKey(title, artist);
        var cached = await TryReadCacheAsync(key, token);
        if (cached.Count > 0) return cached;

        var request = "https://lrclib.net/api/search?track_name=" + Uri.EscapeDataString(title) +
                      "&artist_name=" + Uri.EscapeDataString(artist);

        using var response = await _client.GetAsync(request, token);
        if (response.StatusCode == HttpStatusCode.NotFound) return [];
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token);
        if (document.RootElement.ValueKind != JsonValueKind.Array) return [];

        var candidates = document.RootElement.EnumerateArray()
            .Where(item => item.TryGetProperty("syncedLyrics", out var lyrics) &&
                           lyrics.ValueKind == JsonValueKind.String &&
                           !string.IsNullOrWhiteSpace(lyrics.GetString()))
            .Select(item => new
            {
                Lyrics = item.GetProperty("syncedLyrics").GetString()!,
                Duration = item.TryGetProperty("duration", out var d) && d.TryGetDouble(out var seconds)
                    ? seconds
                    : 0d
            })
            .OrderBy(item => duration.TotalSeconds > 0 && item.Duration > 0
                ? Math.Abs(item.Duration - duration.TotalSeconds)
                : 0)
            .ToList();

        var best = candidates.FirstOrDefault();
        if (best is null) return [];

        var parsed = Parse(best.Lyrics);
        if (parsed.Count > 0)
            await WriteCacheAsync(key, best.Lyrics, token);
        return parsed;
    }

    public async Task<IReadOnlyList<LyricLine>> ImportAsync(
        string title,
        string artist,
        string sourceFile,
        CancellationToken token = default)
    {
        var content = await File.ReadAllTextAsync(sourceFile, token);
        var parsed = Parse(content);
        if (parsed.Count == 0) return [];
        await WriteCacheAsync(MakeTrackKey(title, artist), content, token);
        return parsed;
    }

    public IReadOnlyList<LyricLine> Parse(string lrc)
    {
        var result = new List<LyricLine>();
        foreach (var rawLine in lrc.Replace("\r", string.Empty).Split('\n'))
        {
            var matches = TimeTag.Matches(rawLine);
            if (matches.Count == 0) continue;
            var text = rawLine[(matches[^1].Index + matches[^1].Length)..].Trim();
            if (string.IsNullOrWhiteSpace(text)) text = "♪";

            foreach (Match match in matches)
            {
                if (!int.TryParse(match.Groups[1].Value, out var minutes)) continue;
                if (!double.TryParse(match.Groups[2].Value, NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture, out var seconds)) continue;
                result.Add(new LyricLine(TimeSpan.FromMinutes(minutes) + TimeSpan.FromSeconds(seconds), text));
            }
        }
        return result.OrderBy(line => line.Time).ToList();
    }

    private async Task<IReadOnlyList<LyricLine>> TryReadCacheAsync(string key, CancellationToken token)
    {
        var path = GetCachePath(key);
        if (!File.Exists(path)) return [];
        try
        {
            return Parse(await File.ReadAllTextAsync(path, token));
        }
        catch
        {
            return [];
        }
    }

    private Task WriteCacheAsync(string key, string content, CancellationToken token) =>
        File.WriteAllTextAsync(GetCachePath(key), content, Encoding.UTF8, token);

    private string GetCachePath(string key)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();
        return Path.Combine(_cacheFolder, hash + ".lrc");
    }

    private static string Normalize(string value) =>
        Regex.Replace(value.Trim().ToLowerInvariant(), @"\s+", " ");
}
