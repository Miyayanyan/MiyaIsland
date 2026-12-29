using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MiyaIsland.Models;

namespace MiyaIsland.Services;

/// <summary>
/// 在线歌词：本地缓存 → lrclib → 网易云音乐 → QQ 音乐 → 酷狗音乐。
/// 外语歌在纯原文源命中时会自动向网易云 / QQ 音乐补充中文译文并缓存；
/// 全部没找到的歌会记 24 小时，期间不再联网查。
/// </summary>
public sealed class LyricService
{
    private static readonly Regex TimeTag = new(@"\[(\d{1,3}):(\d{2})(?:[.:](\d{1,3}))?\]", RegexOptions.Compiled);
    private static readonly Regex CreditLine = new(@"^(?:作词|作曲|编曲|制作人|监制|词|曲|編曲|作詞|翻译|译者|翻譯|譯者|lyrics?\s+by|composed\s+by|arranged\s+by|producer|translated\s+by)\s*[:：]", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly TimeSpan MissLifetime = TimeSpan.FromHours(24);
    private static readonly TimeSpan TranslationCheckLifetime = TimeSpan.FromDays(7);
    private const string InstrumentalLrc = "[00:00.00]纯音乐，请欣赏 ♪";
    private const string BrowserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36";
    private readonly HttpClient _client;
    private readonly string _cacheFolder;

    public LyricService(HttpMessageHandler? handler = null, string? cacheFolder = null)
    {
        _client = handler is null ? new HttpClient() : new HttpClient(handler);
        _client.DefaultRequestHeaders.UserAgent.ParseAdd("MiyaIsland/1.5 (personal Windows lyric display)");
        _client.Timeout = TimeSpan.FromSeconds(12);
        _cacheFolder = cacheFolder ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MiyaIsland",
            "lyrics");
        Directory.CreateDirectory(_cacheFolder);
    }

    /// <summary>最近一次查询命中的来源（cache / lrclib / netease / qq / kugou / instrumental），用于测试和排查。</summary>
    public string? LastSource { get; private set; }

    public string MakeTrackKey(string title, string artist) =>
        $"{Normalize(title)}|{Normalize(artist)}";

    public async Task<IReadOnlyList<LyricLine>> GetLyricsAsync(
        string title,
        string artist,
        TimeSpan duration,
        CancellationToken token = default,
        bool ignoreMissCache = false)
    {
        LastSource = null;
        var key = MakeTrackKey(title, artist);
        var (cachedRaw, cached) = await TryReadCacheAsync(key, token);
        if (cached.Count > 0)
        {
            if (cachedRaw is not null && LyricQuery.NeedsChineseTranslation(cached) && (ignoreMissCache || !IsRecentTranslationCheck(key)))
            {
                var enriched = await TryEnrichTranslationAsync(title, artist, duration, cachedRaw, token);
                if (enriched is not null)
                {
                    await WriteCacheAsync(key, enriched.Value.Lrc, token);
                    ForgetTranslationCheck(key);
                    LastSource = enriched.Value.Source;
                    return enriched.Value.Lines;
                }
                RememberTranslationCheck(key);
            }
            LastSource = "cache";
            return cached;
        }
        if (!ignoreMissCache && IsRecentMiss(key)) return [];

        var responded = false;
        Exception? lastError = null;
        var sources = new (string Name, Func<Task<string?>> Fetch)[]
        {
            ("lrclib", () => FromLrclibAsync(title, artist, duration, token)),
            ("netease", () => FromNetEaseAsync(title, artist, duration, token)),
            ("qq", () => FromQqMusicAsync(title, artist, duration, token)),
            ("kugou", () => FromKuGouAsync(title, artist, duration, token))
        };
        foreach (var (name, fetch) in sources)
        {
            try
            {
                var lrc = await fetch();
                responded = true;
                if (lrc is null) continue;
                var parsed = Parse(lrc);
                if (parsed.Count == 0) continue;

                // lrclib / 酷狗命中了外语纯原文歌词时，顺带尝试从网易云 / QQ 音乐补充中文译文。
                if (lrc != InstrumentalLrc && name is "lrclib" or "kugou" && LyricQuery.NeedsChineseTranslation(parsed))
                {
                    var enriched = await TryEnrichTranslationAsync(title, artist, duration, lrc, token);
                    if (enriched is not null)
                    {
                        await WriteCacheAsync(key, enriched.Value.Lrc, token);
                        ForgetTranslationCheck(key);
                        LastSource = enriched.Value.Source;
                        return enriched.Value.Lines;
                    }
                    RememberTranslationCheck(key);
                }

                await WriteCacheAsync(key, lrc, token);
                LastSource = lrc == InstrumentalLrc ? "instrumental" : name;
                return parsed;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex) when (IsRecoverableNetworkError(ex))
            {
                // 某个来源失败（超时、接口变化）就换下一个，不影响整体。
                lastError = ex;
            }
        }

        if (!responded && lastError is not null) throw new HttpRequestException("所有歌词来源都无法访问", lastError);
        RememberMiss(key);
        return [];
    }

    private async Task<(string Lrc, IReadOnlyList<LyricLine> Lines, string Source)?> TryEnrichTranslationAsync(
        string title,
        string artist,
        TimeSpan duration,
        string originalLrc,
        CancellationToken token)
    {
        var bilingualSources = new (string Name, Func<Task<(string? Lyric, string? Translation)>> Fetch)[]
        {
            ("netease", () => FetchNetEaseRawAsync(title, artist, duration, token)),
            ("qq", () => FetchQqRawAsync(title, artist, duration, token))
        };
        foreach (var (name, fetch) in bilingualSources)
        {
            try
            {
                var (lyric, translation) = await fetch();
                if (!LyricQuery.IsSynced(translation)) continue;
                var baseLrc = LyricQuery.IsSynced(lyric) ? lyric! : originalLrc;
                var merged = MergeTranslation(baseLrc, translation!);
                var parsed = Parse(merged);
                if (parsed.Any(line => !string.IsNullOrWhiteSpace(line.Translation)))
                    return (merged, parsed, name);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex) when (IsRecoverableNetworkError(ex)) { }
        }
        return null;
    }

    // ---------- lrclib ----------

    private async Task<string?> FromLrclibAsync(string title, string artist, TimeSpan duration, CancellationToken token)
    {
        var candidates = new List<(double Score, string? Synced, bool Instrumental)>();
        var seen = new HashSet<long>();
        var responded = false;
        Exception? lastError = null;

        async Task Collect(string url)
        {
            try
            {
                using var response = await _client.GetAsync(url, token);
                responded = true;
                if (response.StatusCode == HttpStatusCode.NotFound) return;
                response.EnsureSuccessStatusCode();
                using var stream = await response.Content.ReadAsStreamAsync();
                using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token);
                if (document.RootElement.ValueKind != JsonValueKind.Array) return;
                foreach (var item in document.RootElement.EnumerateArray())
                {
                    if (item.TryGetProperty("id", out var id) && id.TryGetInt64(out var value) && !seen.Add(value)) continue;
                    var score = LyricQuery.Score(title, artist, duration,
                        Text(item, "trackName") ?? Text(item, "name") ?? "", Text(item, "artistName") ?? "",
                        item.TryGetProperty("duration", out var d) && d.TryGetDouble(out var seconds) ? seconds : 0);
                    if (score is null) continue;
                    var synced = Text(item, "syncedLyrics");
                    var instrumental = item.TryGetProperty("instrumental", out var flag) && flag.ValueKind == JsonValueKind.True;
                    candidates.Add((score.Value, LyricQuery.IsSynced(synced) ? synced : null, instrumental));
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                lastError = ex;
            }
        }

        string? Best() =>
            candidates.Where(c => c.Synced is not null).OrderByDescending(c => c.Score).Select(c => c.Synced).FirstOrDefault();

        foreach (var (variantTitle, variantArtist) in LyricQuery.Variants(title, artist))
        {
            var url = "https://lrclib.net/api/search?track_name=" + Uri.EscapeDataString(variantTitle) +
                      (variantArtist.Length > 0 ? "&artist_name=" + Uri.EscapeDataString(variantArtist) : "");
            await Collect(url);
            if (Best() is { } hit) return hit;
        }

        var main = LyricQuery.SplitArtists(artist).FirstOrDefault() ?? "";
        await Collect("https://lrclib.net/api/search?q=" + Uri.EscapeDataString((LyricQuery.CleanTitle(title) + " " + main).Trim()));
        if (Best() is { } free) return free;

        // 只有“纯音乐”结果，并且它是最匹配的那一个时，才显示纯音乐提示
        if (candidates.Count > 0 && candidates.OrderByDescending(c => c.Score).First().Instrumental) return InstrumentalLrc;

        if (!responded && lastError is not null) throw new HttpRequestException("lrclib 无法访问", lastError);
        return null;
    }

    // ---------- 网易云音乐（非官方接口，随时可能变化；失败就静默跳过） ----------

    private async Task<string?> FromNetEaseAsync(string title, string artist, TimeSpan duration, CancellationToken token)
    {
        var (lyric, translated) = await FetchNetEaseRawAsync(title, artist, duration, token);
        if (!LyricQuery.IsSynced(lyric)) return null;
        return LyricQuery.IsSynced(translated) ? MergeTranslation(lyric!, translated!) : lyric;
    }

    private async Task<(string? Lyric, string? Translation)> FetchNetEaseRawAsync(string title, string artist, TimeSpan duration, CancellationToken token)
    {
        var queries = BuildSearchQueries(title, artist);
        var candidates = new List<(double Score, long Id)>();
        var seen = new HashSet<long>();
        var endpoints = new[]
        {
            "https://music.163.com/api/search/get/web?type=1&offset=0&limit=10&s=",
            "https://music.163.com/api/cloudsearch/pc?type=1&offset=0&limit=10&s="
        };

        foreach (var query in queries)
        {
            foreach (var endpoint in endpoints)
            {
                using var document = await FetchJsonAsync(endpoint + Uri.EscapeDataString(query), "https://music.163.com/", token);
                if (document is null || !document.RootElement.TryGetProperty("result", out var result) ||
                    result.ValueKind != JsonValueKind.Object ||
                    !result.TryGetProperty("songs", out var songs) || songs.ValueKind != JsonValueKind.Array) continue;
                foreach (var song in songs.EnumerateArray())
                {
                    if (!song.TryGetProperty("id", out var idElement) || !idElement.TryGetInt64(out var id) || !seen.Add(id)) continue;
                    var artists = song.TryGetProperty("artists", out var a) ? a : song.TryGetProperty("ar", out var ar) ? ar : default;
                    var artistNames = artists.ValueKind == JsonValueKind.Array
                        ? string.Join(", ", artists.EnumerateArray().Select(x => Text(x, "name")).Where(x => !string.IsNullOrWhiteSpace(x)))
                        : "";
                    var milliseconds = song.TryGetProperty("duration", out var d) && d.TryGetDouble(out var ms) ? ms
                        : song.TryGetProperty("dt", out var dt) && dt.TryGetDouble(out var ms2) ? ms2 : 0;
                    var score = LyricQuery.Score(title, artist, duration, Text(song, "name") ?? "", artistNames, milliseconds / 1000);
                    if (score is not null) candidates.Add((score.Value, id));
                }
                if (candidates.Count > 0) break;
            }
            if (candidates.Count > 0) break;
        }

        string? fallbackLyric = null;
        foreach (var (_, id) in candidates.OrderByDescending(c => c.Score).Take(4))
        {
            using var document = await FetchJsonAsync($"https://music.163.com/api/song/lyric?id={id}&lv=1&kv=1&tv=-1", "https://music.163.com/", token);
            if (document is null || !document.RootElement.TryGetProperty("lrc", out var lrc)) continue;
            var lyric = Text(lrc, "lyric");
            var translated = document.RootElement.TryGetProperty("tlyric", out var tlyric) ? Text(tlyric, "lyric") : null;
            if (!LyricQuery.IsSynced(lyric)) continue;
            if (LyricQuery.IsSynced(translated)) return (lyric, translated);
            fallbackLyric ??= lyric;
            if (!LyricQuery.NeedsChineseTranslation(Parse(lyric!))) return (lyric, null);
        }
        return (fallbackLyric, null);
    }

    // ---------- QQ 音乐（中文/日韩曲库覆盖广，附带官方中文译文 trans） ----------

    private async Task<string?> FromQqMusicAsync(string title, string artist, TimeSpan duration, CancellationToken token)
    {
        var (lyric, translated) = await FetchQqRawAsync(title, artist, duration, token);
        if (!LyricQuery.IsSynced(lyric)) return null;
        return LyricQuery.IsSynced(translated) ? MergeTranslation(lyric!, translated!) : lyric;
    }

    private async Task<(string? Lyric, string? Translation)> FetchQqRawAsync(string title, string artist, TimeSpan duration, CancellationToken token)
    {
        var queries = BuildSearchQueries(title, artist);
        var candidates = new List<(double Score, string Mid)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var query in queries)
        {
            var url = "https://c.y.qq.com/soso/fcgi-bin/client_search_cp?p=1&n=10&format=json&w=" + Uri.EscapeDataString(query);
            using var document = await FetchJsonAsync(url, "https://y.qq.com/", token, expectCode: 0);
            if (document is null ||
                !document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object ||
                !data.TryGetProperty("song", out var songObj) || songObj.ValueKind != JsonValueKind.Object ||
                !songObj.TryGetProperty("list", out var list) || list.ValueKind != JsonValueKind.Array) continue;

            foreach (var song in list.EnumerateArray())
            {
                var mid = Text(song, "songmid");
                if (string.IsNullOrWhiteSpace(mid) || !seen.Add(mid!)) continue;
                var singers = song.TryGetProperty("singer", out var s) && s.ValueKind == JsonValueKind.Array
                    ? string.Join(", ", s.EnumerateArray().Select(x => Text(x, "name")).Where(x => !string.IsNullOrWhiteSpace(x)))
                    : "";
                var seconds = song.TryGetProperty("interval", out var iv) && iv.TryGetDouble(out var sec) ? sec : 0;
                var score = LyricQuery.Score(title, artist, duration, Text(song, "songname") ?? "", singers, seconds);
                if (score is not null) candidates.Add((score.Value, mid!));
            }
            if (candidates.Count > 0) break;
        }

        string? fallbackLyric = null;
        foreach (var (_, mid) in candidates.OrderByDescending(c => c.Score).Take(4))
        {
            var url = "https://c.y.qq.com/lyric/fcgi-bin/fcg_query_lyric_new.fcg?format=json&nobase64=1&songmid=" + Uri.EscapeDataString(mid);
            using var document = await FetchJsonAsync(url, "https://y.qq.com/", token, expectCode: 0);
            if (document is null) continue;
            var lyric = DecodeQqLyric(Text(document.RootElement, "lyric"));
            var translated = DecodeQqLyric(Text(document.RootElement, "trans"));
            if (!LyricQuery.IsSynced(lyric)) continue;
            if (LyricQuery.IsSynced(translated)) return (lyric, translated);
            fallbackLyric ??= lyric;
            if (!LyricQuery.NeedsChineseTranslation(Parse(lyric!))) return (lyric, null);
        }
        return (fallbackLyric, null);
    }

    private static string? DecodeQqLyric(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var text = raw!.Trim();
        if (text.IndexOf('[') < 0 && TryDecodeBase64Utf8(text, out var decoded)) text = decoded;
        return WebUtility.HtmlDecode(text);
    }

    // ---------- 酷狗音乐（补充小众 / 动漫 / 独立音乐曲库） ----------

    private async Task<string?> FromKuGouAsync(string title, string artist, TimeSpan duration, CancellationToken token)
    {
        var queries = BuildSearchQueries(title, artist);
        var durationMs = duration.TotalSeconds > 1 ? (long)Math.Round(duration.TotalMilliseconds) : 0;
        var candidates = new List<(double Score, string Id, string AccessKey)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var query in queries)
        {
            var url = "https://krcs.kugou.com/search?ver=1&man=yes&client=mobi&keyword=" + Uri.EscapeDataString(query) +
                      (durationMs > 0 ? $"&duration={durationMs}" : "");
            using var document = await FetchJsonAsync(url, "https://www.kugou.com/", token, expectCode: null);
            if (document is null || !document.RootElement.TryGetProperty("candidates", out var list) ||
                list.ValueKind != JsonValueKind.Array) continue;

            foreach (var item in list.EnumerateArray())
            {
                var id = Text(item, "id");
                var key = Text(item, "accesskey");
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(key) || !seen.Add(id!)) continue;
                var ms = item.TryGetProperty("duration", out var d) && d.TryGetDouble(out var v) ? v : 0;
                var score = LyricQuery.Score(title, artist, duration, Text(item, "song") ?? "", Text(item, "singer") ?? "", ms / 1000);
                if (score is not null) candidates.Add((score.Value, id!, key!));
            }
            if (candidates.Count > 0) break;
        }

        foreach (var (_, id, key) in candidates.OrderByDescending(c => c.Score).Take(3))
        {
            var url = $"https://lyrics.kugou.com/download?ver=1&client=pc&id={Uri.EscapeDataString(id)}&accesskey={Uri.EscapeDataString(key)}&fmt=lrc&charset=utf8";
            using var document = await FetchJsonAsync(url, "https://www.kugou.com/", token, expectCode: null);
            var content = document is null ? null : Text(document.RootElement, "content");
            if (string.IsNullOrWhiteSpace(content)) continue;
            var lrc = TryDecodeBase64Utf8(content!, out var decoded) ? decoded : content!;
            lrc = lrc.TrimStart('\uFEFF');
            if (LyricQuery.IsSynced(lrc)) return lrc;
        }
        return null;
    }

    private static List<string> BuildSearchQueries(string title, string artist)
    {
        var main = LyricQuery.SplitArtists(artist).FirstOrDefault() ?? "";
        var cleaned = LyricQuery.CleanTitle(title);
        return new[] { (cleaned + " " + main).Trim(), cleaned }
            .Where(q => q.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private async Task<JsonDocument?> FetchJsonAsync(string url, string referer, CancellationToken token, int? expectCode = 200)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Referrer = new Uri(referer);
        request.Headers.UserAgent.Clear();
        request.Headers.UserAgent.ParseAdd(BrowserAgent);
        using var response = await _client.SendAsync(request, timeout.Token);
        if (!response.IsSuccessStatusCode) return null;
        var text = UnwrapJsonp((await response.Content.ReadAsStringAsync()).Trim());
        if (text.Length == 0 || text[0] != '{') return null;
        var document = JsonDocument.Parse(text);
        if (expectCode is { } expected &&
            document.RootElement.TryGetProperty("code", out var code) && code.TryGetInt32(out var value) && value != expected)
        {
            document.Dispose();
            return null;
        }
        return document;
    }

    private static string UnwrapJsonp(string text)
    {
        if (text.Length == 0 || text[0] == '{') return text;
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        return start >= 0 && end > start ? text[start..(end + 1)] : text;
    }

    private static bool TryDecodeBase64Utf8(string input, out string decoded)
    {
        try
        {
            var bytes = Convert.FromBase64String(input.Trim());
            decoded = Encoding.UTF8.GetString(bytes);
            return true;
        }
        catch (FormatException)
        {
            decoded = "";
            return false;
        }
    }

    private static bool IsRecoverableNetworkError(Exception ex) =>
        ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException;

    // ---------- 导入、解析、缓存 ----------

    public async Task<IReadOnlyList<LyricLine>> ImportAsync(
        string title,
        string artist,
        string sourceFile,
        CancellationToken token = default)
    {
        var content = await Task.Run(() => File.ReadAllText(sourceFile), token);
        var parsed = Parse(content);
        if (parsed.Count == 0) return [];
        var key = MakeTrackKey(title, artist);
        await WriteCacheAsync(key, content, token);
        ForgetTranslationCheck(key);
        return parsed;
    }

    /// <summary>
    /// 解析 LRC，顺带认双语写法：同一时间戳两行（先原文、后译文），
    /// 或带时间戳的一行后面紧跟一行没有时间戳的译文。没有译文时结果和以前一样，
    /// 只是同一时间戳的重复行不再各算一句（第一句是原文，多出来的当译文）。
    /// </summary>
    public IReadOnlyList<LyricLine> Parse(string lrc)
    {
        var entries = new List<(TimeSpan Time, string Text, string? PlainTranslation)>();
        var lastTagged = new List<int>();   // 上一个带时间戳的行在 entries 里的位置
        foreach (var rawLine in lrc.Replace("\r", string.Empty).Split('\n'))
        {
            var matches = TimeTag.Matches(rawLine);
            if (matches.Count == 0)
            {
                // [ti:标题] 之类的元数据、空行、词曲行、QQ 占位 "//" 都不是译文；其余纯文本行算上一句的译文。
                var plain = rawLine.Trim();
                if (plain.Length > 0 && plain[0] != '[' && plain != "//" && !CreditLine.IsMatch(plain))
                    foreach (var i in lastTagged)
                        if (entries[i].PlainTranslation is null) entries[i] = (entries[i].Time, entries[i].Text, plain);
                continue;
            }
            var text = rawLine[(matches[^1].Index + matches[^1].Length)..].Trim();
            if (CreditLine.IsMatch(text)) { lastTagged.Clear(); continue; }
            if (string.IsNullOrWhiteSpace(text) || text == "//") text = "♪";

            lastTagged.Clear();
            foreach (Match match in matches)
            {
                if (!int.TryParse(match.Groups[1].Value, out var minutes)) continue;
                if (!int.TryParse(match.Groups[2].Value, out var seconds)) continue;
                var fraction = match.Groups[3].Success
                    ? double.Parse("0." + match.Groups[3].Value, CultureInfo.InvariantCulture)
                    : 0;
                lastTagged.Add(entries.Count);
                entries.Add((TimeSpan.FromMinutes(minutes) + TimeSpan.FromSeconds(seconds + fraction), text, null));
            }
        }

        var result = new List<LyricLine>();
        // OrderBy 是稳定排序：同一时间戳内仍保持文件里的先后，原文在前。
        foreach (var group in entries.OrderBy(entry => entry.Time).GroupBy(entry => entry.Time))
        {
            var lines = group.ToList();
            var sung = lines.FindIndex(line => line.Text != "♪");
            var original = lines[sung < 0 ? 0 : sung];
            var translation = original.PlainTranslation ??
                lines.Select(line => line.Text).FirstOrDefault(text => text != "♪" && text != "//" && text != original.Text) ??
                lines.Select(line => line.PlainTranslation).FirstOrDefault(text => text is not null);
            result.Add(new LyricLine(group.Key, original.Text,
                string.IsNullOrWhiteSpace(translation) || translation == "//" || translation == original.Text ? null : translation));
        }
        return result;
    }

    /// <summary>
    /// 把网易云 / QQ 音乐单独给的译文 LRC 并进原文，输出仍是普通双语 LRC（同一时间戳两行），
    /// 这样缓存文件不用换格式。译文时间戳偶尔和原文差几百毫秒，所以按最近的一句对（800ms 内），
    /// 过滤空行与 QQ 占位 "//"，避免同一句译文被重复贴到相邻两行。
    /// </summary>
    private string MergeTranslation(string originalLrc, string translationLrc)
    {
        var original = Parse(originalLrc);
        var translated = Parse(translationLrc)
            .Where(line => line.Text != "♪" && line.Text != "//" && !string.IsNullOrWhiteSpace(line.Text))
            .ToList();
        if (original.Count == 0 || translated.Count == 0) return originalLrc;

        var used = new bool[translated.Count];
        var merged = new StringBuilder();
        foreach (var line in original)
        {
            var tag = $"[{(int)line.Time.TotalMinutes:00}:{line.Time.Seconds:00}.{line.Time.Milliseconds:000}]";
            merged.Append(tag).Append(line.Text).Append('\n');
            if (line.Text == "♪") continue;

            int bestIndex = -1;
            double bestDiff = 800.1;
            for (int i = 0; i < translated.Count; i++)
            {
                if (used[i]) continue;
                var diff = Math.Abs((translated[i].Time - line.Time).TotalMilliseconds);
                if (diff < bestDiff) { bestDiff = diff; bestIndex = i; }
            }
            if (bestIndex >= 0 && translated[bestIndex].Text != line.Text)
            {
                used[bestIndex] = true;
                merged.Append(tag).Append(translated[bestIndex].Text).Append('\n');
            }
        }
        return merged.ToString();
    }

    private async Task<(string? Raw, IReadOnlyList<LyricLine> Lines)> TryReadCacheAsync(string key, CancellationToken token)
    {
        var path = GetCachePath(key);
        if (!File.Exists(path)) return (null, []);
        try
        {
            var raw = await Task.Run(() => File.ReadAllText(path), token);
            return (raw, Parse(raw));
        }
        catch
        {
            return (null, []);
        }
    }

    private async Task WriteCacheAsync(string key, string content, CancellationToken token)
    {
        await Task.Run(() => File.WriteAllText(GetCachePath(key), content, Encoding.UTF8), token);
        ForgetMiss(key);
    }

    private bool IsRecentMiss(string key)
    {
        var path = GetCachePath(key) + ".miss";
        return File.Exists(path) && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < MissLifetime;
    }

    private void RememberMiss(string key)
    {
        try { File.WriteAllText(GetCachePath(key) + ".miss", DateTime.UtcNow.ToString("O")); } catch { }
    }

    private void ForgetMiss(string key)
    {
        try { File.Delete(GetCachePath(key) + ".miss"); } catch { }
    }

    private bool IsRecentTranslationCheck(string key)
    {
        var path = GetCachePath(key) + ".trchecked";
        return File.Exists(path) && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < TranslationCheckLifetime;
    }

    private void RememberTranslationCheck(string key)
    {
        try { File.WriteAllText(GetCachePath(key) + ".trchecked", DateTime.UtcNow.ToString("O")); } catch { }
    }

    private void ForgetTranslationCheck(string key)
    {
        try { File.Delete(GetCachePath(key) + ".trchecked"); } catch { }
    }

    private string GetCachePath(string key)
    {
        var hash = DesktopCompat.Hash(Encoding.UTF8.GetBytes(key)).ToLowerInvariant();
        return Path.Combine(_cacheFolder, hash + ".lrc");
    }

    private static string? Text(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string Normalize(string value) =>
        Regex.Replace(value.Trim().ToLowerInvariant(), @"\s+", " ");
}
