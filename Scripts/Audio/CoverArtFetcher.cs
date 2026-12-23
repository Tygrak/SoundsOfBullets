using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Godot;

namespace SoundOfBullets.Audio;

/// <summary>
/// Looks up cover art for a song. Game tracks try the game's cover (Steam
/// library/header artwork, or the official maimai song-jacket feed); everything
/// else searches Deezer's free API for the track's album, with iTunes Search as a
/// fallback. Only one request runs at a time and successful images are cached by
/// <see cref="CoverArtCache"/>.
/// </summary>
public partial class CoverArtFetcher : Node
{
    private enum Stage
    {
        None,
        Maimai,
        SteamSearch,
        SteamDetails,
        Deezer,
        ITunes,
        Download,
    }

    private sealed class Job
    {
        public string SongPath = string.Empty;
        public Action<Texture2D?, string>? OnDone;
        public SongIdentity Identity = new();
        public List<string> Queries = new();
        public Stage Stage = Stage.None;
        public Stage DownloadFrom = Stage.None;
        public int QueryIndex;
        public List<string> ImageUrls = new();
        public int ImageIndex;
        public int SteamAppId;
        public string SteamName = string.Empty;
        public string Source = string.Empty;
    }

    private static readonly string[] Headers =
    {
        "User-Agent: SoundOfBullets/1.1 (desktop cover lookup)",
        "Accept: application/json, image/*, */*",
    };

    private static readonly System.Net.Http.HttpClient NetClient = CreateNetClient();

    private readonly Queue<Job> _queue = new();
    private HttpRequest _request = null!;
    private Job? _current;
    private bool _inFlight;
    private string _lastUrl = string.Empty;
    private bool _fallbackActive;
    private Task<(int Code, byte[] Body)>? _fallbackTask;

    private static System.Net.Http.HttpClient CreateNetClient()
    {
        var client = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SoundOfBullets/1.1 (desktop cover lookup)");
        return client;
    }

    public override void _Ready()
    {
        _request = new HttpRequest
        {
            Timeout = 15.0,
            UseThreads = true,
        };
        AddChild(_request);
        _request.RequestCompleted += OnRequestCompleted;
    }

    public override void _Process(double delta)
    {
        _ = delta;

        if (_fallbackTask == null || !_fallbackTask.IsCompleted)
        {
            return;
        }

        (int code, byte[] body) = _fallbackTask.Status == TaskStatus.RanToCompletion
            ? _fallbackTask.Result
            : (0, Array.Empty<byte>());
        _fallbackTask = null;
        OnRequestCompleted(0, code, Array.Empty<string>(), body);
    }

    /// <summary>
    /// Queues a lookup for <paramref name="songPath"/>. Cached/sidecar art is
    /// returned synchronously without touching the network.
    /// </summary>
    public void Request(string songPath, Action<Texture2D?, string>? onDone)
    {
        Texture2D? cached = CoverArtCache.TryGetCached(songPath);

        if (cached != null)
        {
            onDone?.Invoke(cached, "cache");
            return;
        }

        _queue.Enqueue(new Job
        {
            SongPath = songPath,
            OnDone = onDone,
        });

        if (_current == null && !_inFlight)
        {
            StartNext();
        }
    }

    private void StartNext()
    {
        if (_queue.Count == 0)
        {
            _current = null;
            return;
        }

        Job job = _queue.Dequeue();
        Texture2D? cached = CoverArtCache.TryGetCached(job.SongPath);

        if (cached != null)
        {
            job.OnDone?.Invoke(cached, "cache");
            StartNext();
            return;
        }

        _current = job;
        job.Identity = CoverArtLibrary.Resolve(job.SongPath);
        job.Queries = CoverArtLibrary.BuildAlbumQueries(job.Identity);

        SongIdentity id = job.Identity;

        if (id.MaimaiJacket)
        {
            job.Stage = Stage.Maimai;
            Send("https://maimai.sega.jp/data/maimai_songs.json");
        }
        else if (id.Game.Length > 0)
        {
            job.Stage = Stage.SteamSearch;
            Send("https://store.steampowered.com/api/storesearch/?term="
                 + Uri.EscapeDataString(SteamSearchTerm(id.Game)) + "&l=english&cc=US");
        }
        else
        {
            BeginDeezer(job);
        }
    }

    private static string SteamSearchTerm(string game)
    {
        // Steam's store search needs the short recognizable name; long subtitle
        // forms such as "Z.A.T.O. // I Love the World..." return zero results.
        foreach (string separator in new[] { " // ", ": ", " - " })
        {
            int cut = game.IndexOf(separator, StringComparison.Ordinal);

            if (cut > 0)
            {
                return game[..cut].Trim();
            }
        }

        return game;
    }

    private void Send(string url)
    {
        if (_current == null)
        {
            return;
        }

        // maimaidx.jp's jacket CDN trips Godot's mbedtls handshake; send it
        // straight through the OS HTTP stack instead of logging a TLS failure.
        if (url.Contains("maimaidx.jp", StringComparison.OrdinalIgnoreCase))
        {
            _inFlight = true;
            _lastUrl = url;
            StartNetFallback(url);
            return;
        }

        _inFlight = true;
        _lastUrl = url;
        _fallbackActive = false;
        Error error = _request.Request(url, Headers, Godot.HttpClient.Method.Get);

        if (error != Error.Ok)
        {
            _inFlight = false;
            GD.Print($"CoverArt: request failed to start ({error}) for {_current.Identity.FileName}");
            Advance(_current);
        }
    }

    private void StartNetFallback(string url)
    {
        _fallbackActive = true;
        _fallbackTask = Task.Run(async () =>
        {
            try
            {
                using HttpResponseMessage response = await NetClient.GetAsync(url);
                byte[] bytes = response.IsSuccessStatusCode
                    ? await response.Content.ReadAsByteArrayAsync()
                    : Array.Empty<byte>();
                return ((int)response.StatusCode, bytes);
            }
            catch (Exception)
            {
                return (0, Array.Empty<byte>());
            }
        });
    }

    private void OnRequestCompleted(long result, long responseCode, string[] headers, byte[] body)
    {
        _ = headers;

        // Godot's bundled mbedtls rejects a few otherwise-valid hosts (e.g.
        // maimaidx.jp's jacket CDN). Retry transport failures through the OS
        // HTTP stack; normal responses keep using the lightweight HttpRequest.
        if (responseCode == 0 && !_fallbackActive && _current != null)
        {
            StartNetFallback(_lastUrl);
            return;
        }

        _ = result;
        _inFlight = false;
        _fallbackActive = false;

        Job? job = _current;

        if (job == null)
        {
            return;
        }

        bool ok = responseCode == 200 && body.Length > 0;

        switch (job.Stage)
        {
            case Stage.Maimai:
                if (ok && TryMaimai(body, job, out string maimaiUrl))
                {
                    job.Source = "maimai:" + job.Identity.Title;
                    StartDownload(job, Stage.Maimai, new List<string> { maimaiUrl });
                    return;
                }
                Advance(job);
                return;

            case Stage.SteamSearch:
                if (ok && TrySteamSearch(body, job, out int appId))
                {
                    job.SteamAppId = appId;
                    job.Stage = Stage.SteamDetails;
                    Send($"https://store.steampowered.com/api/appdetails?appids={appId}&l=english");
                    return;
                }
                Advance(job);
                return;

            case Stage.SteamDetails:
                if (ok && TrySteamDetails(body, job, out List<string> steamUrls))
                {
                    job.Source = "steam:" + (job.SteamName.Length > 0 ? job.SteamName : job.SteamAppId.ToString());
                    StartDownload(job, Stage.SteamDetails, steamUrls);
                    return;
                }
                Advance(job);
                return;

            case Stage.Deezer:
                if (ok && TryDeezer(body, job, out string deezerUrl, out string deezerSource))
                {
                    job.Source = deezerSource;
                    StartDownload(job, Stage.Deezer, new List<string> { deezerUrl });
                    return;
                }
                AdvanceDeezer(job);
                return;

            case Stage.ITunes:
                if (ok && TryITunes(body, job, out string itunesUrl, out string itunesSource))
                {
                    job.Source = itunesSource;
                    StartDownload(job, Stage.ITunes, new List<string> { itunesUrl });
                    return;
                }
                AdvanceITunes(job);
                return;

            case Stage.Download:
                if (ok)
                {
                    Texture2D? texture = CoverArtCache.Store(body, job.SongPath, job.Source);

                    if (texture != null)
                    {
                        Finish(texture, job.Source);
                        return;
                    }
                }
                AdvanceDownload(job);
                return;

            default:
                Finish(null, string.Empty);
                return;
        }
    }

    private void Advance(Job job)
    {
        switch (job.Stage)
        {
            case Stage.Maimai:
            case Stage.SteamSearch:
            case Stage.SteamDetails:
                BeginDeezer(job);
                break;
            case Stage.Deezer:
                AdvanceDeezer(job);
                break;
            case Stage.ITunes:
                AdvanceITunes(job);
                break;
            case Stage.Download:
                AdvanceDownload(job);
                break;
            default:
                Finish(null, string.Empty);
                break;
        }
    }

    private void BeginDeezer(Job job)
    {
        job.Stage = Stage.Deezer;
        job.QueryIndex = 0;

        if (job.Queries.Count == 0)
        {
            BeginITunes(job);
            return;
        }

        SendDeezerQuery(job);
    }

    private void SendDeezerQuery(Job job)
    {
        job.Stage = Stage.Deezer;
        string query = job.Queries[job.QueryIndex];
        Send("https://api.deezer.com/search?q=" + Uri.EscapeDataString(query) + "&limit=10");
    }

    private void AdvanceDeezer(Job job)
    {
        job.QueryIndex++;

        if (job.QueryIndex < job.Queries.Count)
        {
            SendDeezerQuery(job);
        }
        else
        {
            BeginITunes(job);
        }
    }

    private void BeginITunes(Job job)
    {
        job.Stage = Stage.ITunes;
        job.QueryIndex = 0;

        if (job.Queries.Count == 0)
        {
            Finish(null, string.Empty);
            return;
        }

        SendITunesQuery(job);
    }

    private void SendITunesQuery(Job job)
    {
        job.Stage = Stage.ITunes;
        string query = job.Queries[job.QueryIndex];
        Send("https://itunes.apple.com/search?term=" + Uri.EscapeDataString(query)
             + "&entity=song&limit=10");
    }

    private void AdvanceITunes(Job job)
    {
        job.QueryIndex++;

        if (job.QueryIndex < job.Queries.Count)
        {
            SendITunesQuery(job);
        }
        else
        {
            Finish(null, string.Empty);
        }
    }

    private void StartDownload(Job job, Stage from, List<string> urls)
    {
        job.DownloadFrom = from;
        job.ImageUrls = urls;
        job.ImageIndex = 0;
        job.Stage = Stage.Download;
        Send(urls[0]);
    }

    private void AdvanceDownload(Job job)
    {
        job.ImageIndex++;

        if (job.ImageIndex < job.ImageUrls.Count)
        {
            Send(job.ImageUrls[job.ImageIndex]);
            return;
        }

        // Art download failed: fall back to album lookup when the failed source
        // was a game cover, otherwise try the next query in the current service.
        switch (job.DownloadFrom)
        {
            case Stage.Deezer:
                AdvanceDeezer(job);
                break;
            case Stage.ITunes:
                AdvanceITunes(job);
                break;
            default:
                BeginDeezer(job);
                break;
        }
    }

    private void Finish(Texture2D? texture, string source)
    {
        Job? job = _current;
        _current = null;
        _inFlight = false;
        job?.OnDone?.Invoke(texture, source);

        if (_current == null && !_inFlight)
        {
            StartNext();
        }
    }

    // -------------------------------------------------------------------------
    // Response parsers
    // -------------------------------------------------------------------------

    private static string GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static bool TryMaimai(byte[] body, Job job, out string imageUrl)
    {
        imageUrl = string.Empty;

        try
        {
            using JsonDocument doc = JsonDocument.Parse(body);

            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            double bestScore = 0.0;

            foreach (JsonElement item in doc.RootElement.EnumerateArray())
            {
                string title = GetString(item, "title");
                string artist = GetString(item, "artist");
                string image = GetString(item, "image_url");

                if (title.Length == 0 || image.Length == 0)
                {
                    continue;
                }

                double titleSim = CoverArtLibrary.Similarity(title, job.Identity.Title);

                if (titleSim < 0.85)
                {
                    continue;
                }

                double artistSim = job.Identity.Artist.Length == 0
                    ? 0.5
                    : CoverArtLibrary.Similarity(artist, job.Identity.Artist);

                if (artistSim < 0.4)
                {
                    continue;
                }

                double score = titleSim * 10.0 + artistSim * 4.0;

                if (score > bestScore)
                {
                    bestScore = score;
                    imageUrl = image.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                        ? image
                        : "https://maimaidx.jp/maimai-mobile/img/Music/" + image;
                }
            }

            return imageUrl.Length > 0;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"CoverArt: cannot parse maimai data: {ex.Message}");
            return false;
        }
    }

    private static bool TrySteamSearch(byte[] body, Job job, out int appId)
    {
        appId = 0;

        try
        {
            using JsonDocument doc = JsonDocument.Parse(body);

            if (!doc.RootElement.TryGetProperty("items", out JsonElement items)
                || items.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            double bestScore = 0.0;
            string bestName = string.Empty;

            foreach (JsonElement item in items.EnumerateArray())
            {
                string name = GetString(item, "name");

                if (name.Length == 0 || CoverArtLibrary.IsBadGameResultName(name))
                {
                    continue;
                }

                double score = CoverArtLibrary.Similarity(name, job.Identity.Game);

                if (score <= bestScore || score < 0.55)
                {
                    continue;
                }

                if (!item.TryGetProperty("id", out JsonElement idEl))
                {
                    continue;
                }

                int id = idEl.ValueKind == JsonValueKind.Number
                    ? idEl.GetInt32()
                    : int.TryParse(idEl.GetString(), out int parsed) ? parsed : 0;

                if (id <= 0)
                {
                    continue;
                }

                bestScore = score;
                appId = id;
                bestName = name;
            }

            job.SteamName = bestName;
            return appId > 0;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"CoverArt: cannot parse Steam search: {ex.Message}");
            return false;
        }
    }

    private static bool TrySteamDetails(byte[] body, Job job, out List<string> urls)
    {
        urls = new List<string>();

        try
        {
            using JsonDocument doc = JsonDocument.Parse(body);

            if (!doc.RootElement.TryGetProperty(job.SteamAppId.ToString(), out JsonElement app)
                || !app.TryGetProperty("data", out JsonElement data))
            {
                return false;
            }

            string header = GetString(data, "header_image");
            string capsule = GetString(data, "capsule_image");
            var candidates = new List<string>();

            void Add(string? url)
            {
                if (!string.IsNullOrEmpty(url) && !candidates.Contains(url))
                {
                    candidates.Add(url);
                }
            }

            // Older store apps ship a portrait library capsule at the un-hashed
            // CDN path; try it first so the square UI gets a proper cover crop.
            Add($"https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/{job.SteamAppId}/library_600x900_2x.jpg");
            Add(header);
            Add(capsule);
            urls = candidates;
            return urls.Count > 0;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"CoverArt: cannot parse Steam details: {ex.Message}");
            return false;
        }
    }

    private static bool TryDeezer(byte[] body, Job job, out string coverUrl, out string source)
    {
        coverUrl = string.Empty;
        source = string.Empty;

        try
        {
            using JsonDocument doc = JsonDocument.Parse(body);

            if (!doc.RootElement.TryGetProperty("data", out JsonElement data)
                || data.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            double bestScore = 0.0;
            string bestAlbum = string.Empty;
            string bestArtist = string.Empty;

            foreach (JsonElement item in data.EnumerateArray())
            {
                string title = GetString(item, "title");
                string artist = item.TryGetProperty("artist", out JsonElement artistEl)
                    ? GetString(artistEl, "name")
                    : string.Empty;
                string album = string.Empty;
                string cover = string.Empty;
                double duration = item.TryGetProperty("duration", out JsonElement durationEl)
                                 && durationEl.ValueKind == JsonValueKind.Number
                    ? durationEl.GetDouble()
                    : 0.0;

                if (item.TryGetProperty("album", out JsonElement albumEl))
                {
                    album = GetString(albumEl, "title");
                    cover = GetString(albumEl, "cover_xl");

                    if (cover.Length == 0)
                    {
                        cover = GetString(albumEl, "cover_big");
                    }
                }

                if (cover.Length == 0)
                {
                    continue;
                }

                double score = CoverArtLibrary.ScoreCandidate(artist, title, duration, job.Identity);

                if (score > bestScore
                    && CoverArtLibrary.IsAcceptableCandidate(score, artist, title, duration, job.Identity))
                {
                    bestScore = score;
                    coverUrl = cover;
                    bestAlbum = album;
                    bestArtist = artist;
                }
            }

            if (coverUrl.Length > 0)
            {
                source = $"deezer:{bestArtist} - {bestAlbum}";
                return true;
            }

            return false;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"CoverArt: cannot parse Deezer response: {ex.Message}");
            return false;
        }
    }

    private static bool TryITunes(byte[] body, Job job, out string coverUrl, out string source)
    {
        coverUrl = string.Empty;
        source = string.Empty;

        try
        {
            using JsonDocument doc = JsonDocument.Parse(body);

            if (!doc.RootElement.TryGetProperty("results", out JsonElement results)
                || results.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            double bestScore = 0.0;
            string bestAlbum = string.Empty;
            string bestArtist = string.Empty;

            foreach (JsonElement item in results.EnumerateArray())
            {
                string title = GetString(item, "trackName");
                string artist = GetString(item, "artistName");
                string album = GetString(item, "collectionName");
                string art = GetString(item, "artworkUrl100");
                double duration = item.TryGetProperty("trackTimeMillis", out JsonElement millisEl)
                                  && millisEl.ValueKind == JsonValueKind.Number
                    ? millisEl.GetDouble() / 1000.0
                    : 0.0;

                if (art.Length == 0)
                {
                    continue;
                }

                double score = CoverArtLibrary.ScoreCandidate(artist, title, duration, job.Identity);

                if (score > bestScore
                    && CoverArtLibrary.IsAcceptableCandidate(score, artist, title, duration, job.Identity))
                {
                    bestScore = score;
                    coverUrl = art.Replace("100x100bb", "600x600bb");
                    bestAlbum = album;
                    bestArtist = artist;
                }
            }

            if (coverUrl.Length > 0)
            {
                source = $"itunes:{bestArtist} - {bestAlbum}";
                return true;
            }

            return false;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"CoverArt: cannot parse iTunes response: {ex.Message}");
            return false;
        }
    }
}
