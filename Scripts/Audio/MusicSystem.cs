using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using SoundOfBullets.Charts;
using SoundOfBullets.Core;
using SoundOfBullets.Game;

namespace SoundOfBullets.Audio;

public enum MusicState
{
    /// <summary>No usable audio found; the classic stage script runs instead.</summary>
    Unavailable,

    /// <summary>A track is being decoded to PCM.</summary>
    Decoding,

    /// <summary>PCM is ready and the analysis is running.</summary>
    Analysing,

    /// <summary>Analysis is done and the track is playing.</summary>
    Playing,

    /// <summary>Playback finished (the next track starts imminently).</summary>
    Finished,
}

/// <summary>
/// Plays music and drives the danmaku from it.
///
/// <para>The whole pipeline is asynchronous with respect to the game loop: the
/// track is decoded and analysed in slices (<see cref="AudioDecoder"/>,
/// <see cref="SongAnalyzer"/>), so loading a four minute song never blocks a
/// frame.</para>
///
/// <para>The analysis is turned into a <see cref="Chart"/> — an explicit, editable
/// timeline of danmaku notes — which <see cref="ChartPlayer"/> plays back. A saved
/// chart for the track is loaded instead of generating a new one, and the in-game
/// editor (see <c>ChartEditor</c>) edits that same object.</para>
///
/// <para>Because playback is driven by <c>AudioStreamPlayer.GetPlaybackPosition()</c>
/// rather than a wall clock, bullets stay lined up with what is actually being
/// heard, even if the frame rate dips.</para>
/// </summary>
public sealed class MusicSystem
{
    /// <summary>
    /// Audio output latency compensation, in seconds. Onsets are dispatched this
    /// far "ahead" so the bullets reach the player's ears together with the drum.
    /// </summary>
    private const float Latency = 0.02f;

    private readonly GameRoot _game;
    private readonly AudioStreamPlayer _player;
    private readonly SongLibrary _library;
    private readonly ChartPlayer _chartPlayer;

    private AudioDecoder? _decoder;
    private SongAnalyzer? _analyzer;
    private DecodedSong? _decoded;
    private SongAnalysis? _analysis;
    private Chart? _chart;

    private int _songIndex = -1;

    /// <summary>Tracks already looked up online, so a miss is not retried every time.</summary>
    private readonly HashSet<string> _lyricsAttempted = new(StringComparer.OrdinalIgnoreCase);
    private float _songClock;
    private bool _autoAdvance;
    private float? _clockOverride;
    private bool _editorPaused;
    private bool _paused;

    public MusicState State { get; private set; } = MusicState.Unavailable;

    public IReadOnlyList<string> Songs => _library.Songs;

    public int SongIndex => _songIndex;

    public SongAnalysis? Analysis => _analysis;

    /// <summary>Per-channel spectrogram of the current track (editor display).</summary>
    public Spectrum? Spectrum => _decoded?.Spectrum;

    /// <summary>Timed lyrics for the current track, when a sidecar or fetch provided them.</summary>
    public List<LyricLine>? Lyrics { get; private set; }

    private LyricsFetcher? _fetcher;

    /// <summary>The chart currently being played (generated or loaded from disk).</summary>
    public Chart? Chart => _chart;

    /// <summary>Where <see cref="Chart"/> was saved, if it came from / went to a file.</summary>
    public string? ChartPath
    {
        get => _chartPath;
        private set => _chartPath = value;
    }

    private string? _chartPath;
    private bool _chartDirty;

    /// <summary>
    /// Optional explicit chart file to load instead of the song's default chart
    /// (set when returning to the editor after validating a saved chart version).
    /// </summary>
    public string? RequestedChartPath { get; set; }

    private string? PreferredChartFile(string songName) =>
        !string.IsNullOrEmpty(RequestedChartPath) && File.Exists(RequestedChartPath)
            ? RequestedChartPath
            : ChartStore.FindChartFile(songName);

    private Chart? LoadPreferredChart(string songName)
    {
        string? path = PreferredChartFile(songName);
        return path != null ? ChartStore.TryLoad(path) : null;
    }

    public ChartPlayer Player => _chartPlayer;

    /// <summary>True when a chart is loaded, so notes can be edited.</summary>
    public bool HasChart => _chart != null;

    public SongLibrary Library => _library;

    /// <summary>True when a track is loaded and patterns are being generated.</summary>
    public bool IsDriving => State == MusicState.Playing && _analysis != null;

    /// <summary>True while the track is still being decoded or analysed.</summary>
    public bool IsLoading => State is MusicState.Decoding or MusicState.Analysing;

    /// <summary>
    /// True when there is no music at all, so the built-in stage script should run.
    /// While a track is being decoded or analysed the screen stays clear.
    /// </summary>
    public bool WantsClassicStage => State == MusicState.Unavailable;

    /// <summary>0..1 progress through the current track.</summary>
    public float SongProgress
    {
        get
        {
            if (_decoded == null)
            {
                return 0f;
            }

            return Math.Clamp(_songClock / Math.Max(0.01f, _decoded.Duration), 0f, 1f);
        }
    }

    public string SongName => _decoded?.Name ?? (CurrentPath != null ? System.IO.Path.GetFileNameWithoutExtension(CurrentPath) : "no track");

    /// <summary>Full length of the current track in seconds; 0 when unknown.</summary>
    public float TrackDuration => _decoded?.Duration ?? _analysis?.Duration ?? 0f;

    public string? CurrentPath { get; private set; }

    /// <summary>Progress of the current load/analysis step, 0..1.</summary>
    public float LoadProgress => State switch
    {
        MusicState.Decoding => _decoder?.Progress ?? 0f,
        MusicState.Analysing => _analyzer?.Progress ?? 0f,
        _ => 1f,
    };

    public string StatusLine => State switch
    {
        MusicState.Unavailable => "no music - drop a song in user://TestData",
        MusicState.Decoding => $"decoding {LoadProgress * 100:0}%",
        MusicState.Analysing => $"analysing {LoadProgress * 100:0}%",
        MusicState.Playing => _analysis == null
            ? "playing"
            : $"{_analysis.Bpm:0.0} BPM  {_analysis.KeyName}  {_chart?.Notes.Count ?? 0} notes",
        MusicState.Finished => "track finished",
        _ => string.Empty,
    };

    private readonly bool _trackLoadingEnabled = true;

    public MusicSystem(GameRoot game, AudioStreamPlayer player, string? initialSong = null, bool loadTrack = true)
    {
        _game = game;
        _player = player;
        _trackLoadingEnabled = loadTrack;
        _library = new SongLibrary();
        _chartPlayer = new ChartPlayer(game.Bullets)
        {
            Target = () => game.PlayerTarget(),
            Emitter = () => game.ConductorPos,
            Lead = Latency,
        };

        _player.Finished += OnPlaybackFinished;
        ApplyChartVolume(null);

        foreach (string path in _library.Songs)
        {
            _knownPaths.Add(path);
        }

        if (!loadTrack)
        {
            // Pattern test room: no track is decoded or played.
            State = MusicState.Unavailable;
        }
        else if (_library.Count > 0)
        {
            // The menu's choice wins; then SOB_SONG (a substring match) which is
            // handy for testing; otherwise the first track.
            string? wanted = !string.IsNullOrEmpty(initialSong)
                ? initialSong
                : OS.GetEnvironment("SOB_SONG");

            bool selected = !string.IsNullOrEmpty(wanted) && SelectSongByPath(wanted);

            if (!selected && !string.IsNullOrEmpty(wanted))
            {
                for (int i = 0; i < _library.Count; i++)
                {
                    if (_library.Songs[i].Contains(wanted, StringComparison.OrdinalIgnoreCase))
                    {
                        SelectSong(i);
                        selected = true;
                        break;
                    }
                }
            }

            if (!selected)
            {
                SelectSong(0);
            }
        }
        else
        {
            State = MusicState.Unavailable;
        }

        _library.Changed += OnLibraryChanged;
    }

    private void OnLibraryChanged()
    {
        if (!_trackLoadingEnabled)
        {
            return;
        }

        // Treat the library as a set of paths so a new file can be identified
        // regardless of where it sorts.
        var previous = new HashSet<string>(_knownPaths, StringComparer.OrdinalIgnoreCase);
        _knownPaths.Clear();

        foreach (string path in _library.Songs)
        {
            _knownPaths.Add(path);
        }

        if (_library.Count == 0)
        {
            State = MusicState.Unavailable;
            return;
        }

        string? added = null;

        foreach (string path in _knownPaths)
        {
            if (!previous.Contains(path))
            {
                added = path;
                break;
            }
        }

        if (added == null)
        {
            // Files were removed: keep playing what we have if it still exists.
            if (CurrentPath == null || !_knownPaths.Contains(CurrentPath))
            {
                SelectSong(0);
            }

            return;
        }

        // A brand new track: switch to it, so dropping a file into the folder
        // while the game runs starts playing it immediately.
        for (int i = 0; i < _library.Count; i++)
        {
            if (string.Equals(_library.Songs[i], added, StringComparison.OrdinalIgnoreCase))
            {
                _game.Hud?.ShowBanner("NEW TRACK", Palette.Teal);
                SelectSong(i);
                return;
            }
        }
    }

    private readonly List<string> _knownPaths = new();

    private int FindCurrentIndex()
    {
        if (CurrentPath == null)
        {
            return -1;
        }

        for (int i = 0; i < _library.Count; i++)
        {
            if (string.Equals(_library.Songs[i], CurrentPath, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    public void SelectSong(int index)
    {
        if (_library.Count == 0)
        {
            State = MusicState.Unavailable;
            return;
        }

        // Never lose edited notes when moving to another track.
        if (_chartDirty && _chart != null)
        {
            SaveChart();
        }

        index = ((index % _library.Count) + _library.Count) % _library.Count;
        _songIndex = index;
        CurrentPath = _library.Songs[index];

        _player.Stop();
        _player.Stream = null;
        _decoded = null;
        _analysis = null;
        _analyzer = null;
        _decoder = null;
        _chart = null;
        _chartPath = null;
        ApplyChartVolume(null);
        _songClock = 0f;
        SongFinished = false;
        _chartPlayer.Load(null, 0f);

        AudioStream? stream = AudioStreamLoader.Load(CurrentPath);

        if (stream == null)
        {
            GD.PrintErr($"MusicSystem: cannot load {CurrentPath}");
            State = MusicState.Unavailable;
            return;
        }

        _decoder = null;

        try
        {
            _decoder = new AudioDecoder(CurrentPath, stream);
        }
        catch (Exception ex)
        {
            GD.PrintErr($"MusicSystem: cannot decode {CurrentPath}: {ex.Message}");
            State = MusicState.Unavailable;
            return;
        }

        State = MusicState.Decoding;
        GD.Print($"MusicSystem: decoding {CurrentPath}");
    }

    /// <summary>Selects a track by the path the menu handed over.</summary>
    public bool SelectSongByPath(string path)
    {
        for (int i = 0; i < _library.Count; i++)
        {
            if (string.Equals(_library.Songs[i], path, StringComparison.OrdinalIgnoreCase))
            {
                SelectSong(i);
                return true;
            }
        }

        // Fall back to matching the file name (the library may have been rescanned).
        string name = System.IO.Path.GetFileNameWithoutExtension(path);

        for (int i = 0; i < _library.Count; i++)
        {
            if (string.Equals(System.IO.Path.GetFileNameWithoutExtension(_library.Songs[i]), name,
                    StringComparison.OrdinalIgnoreCase))
            {
                SelectSong(i);
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Downloads synced lyrics for the current track from LRCLIB, writes them next to
    /// the song and regenerates the chart when it has no hand edits.
    /// </summary>
    public void FetchLyrics(Action<string> onStatus) => FetchLyrics(null, onStatus);

    /// <summary>
    /// Downloads synced lyrics for the current track from LRCLIB, writes them next to
    /// the song and regenerates the chart when it has no hand edits.
    ///
    /// The file name is parsed into artist/title (both orders are tried), several
    /// search strategies are used, and matches are verified against the track's own
    /// duration — a wrong lyric sheet is worse than none.
    /// </summary>
    public void FetchLyrics(string? queryOverride, Action<string> onStatus)
    {
        if (CurrentPath == null || _analysis == null)
        {
            onStatus("no track loaded");
            return;
        }

        if (_fetcher == null)
        {
            _fetcher = new LyricsFetcher();
            _game.AddChild(_fetcher);
        }

        string songPath = CurrentPath;
        double duration = _decoded?.Duration ?? _analysis.Duration;
        (string artist, string title) = LyricsLibrary.ParseNames(songPath);

        var candidates = string.IsNullOrWhiteSpace(queryOverride)
            ? LyricsLibrary.QueryCandidates(songPath, duration)
            : new List<string>
            {
                $"https://lrclib.net/api/search?q={Uri.EscapeDataString(queryOverride!)}",
            };

        GD.Print($"Lyrics: searching LRCLIB for '{title}' / '{artist}' " +
                 $"({duration:0}s, {candidates.Count} strategies)");

        _fetcher.Fetch(candidates, artist, title, duration, match =>
        {
            if (match == null)
            {
                onStatus("no lyrics for this track");
                return;
            }

            string saved = LyricsLibrary.Save(songPath, match.Lrc, match.Title, match.Artist);
            Lyrics = LyricsLibrary.TryLoad(songPath, _analysis.Duration);

            if (!_chartDirty)
            {
                RegenerateChart();
            }

            onStatus($"{match.Title} / {match.Artist}: {Lyrics?.Count ?? 0} lines");
            GD.Print($"Lyrics: matched '{match.Title}' by '{match.Artist}' " +
                     $"({match.Duration:0}s, saved {saved})");
        });
    }

    /// <summary>
    /// Restarts the current track at <paramref name="startTime"/> and rebuilds the chart
    /// playback, so a "restart run" also restarts the music instead of continuing mid-song.
    /// </summary>
    public void RestartTrack(float startTime = 0f)
    {
        SongFinished = false;

        if (_decoded != null)
        {
            startTime = Math.Clamp(startTime, 0f, _decoded.Duration);
        }

        startTime = Math.Max(0f, startTime);
        _songClock = startTime;

        if (_chart != null)
        {
            _chartPlayer.Load(_chart, startTime);
        }

        if (_decoded == null || _player.Stream == null)
        {
            return;
        }

        GD.Print($"Music: restarting '{SongName}' from {startTime:0.00}s");

        State = MusicState.Playing;

        if (!_player.Playing)
        {
            _player.Play(startTime);
        }
        else
        {
            _player.Seek(startTime);
        }

        _player.StreamPaused = false;
    }

    public void Next() => SelectSong(_songIndex + 1);

    public void Previous() => SelectSong(_songIndex - 1);

    /// <summary>
    /// Copies audio files dropped onto the window into <c>user://TestData</c> and
    /// rescans, so the dropped track becomes the current one immediately.
    /// Returns how many files were accepted.
    /// </summary>
    public int ImportFiles(string[] files)
    {
        string? root = _library.UserRoot;

        if (root == null || files.Length == 0)
        {
            return 0;
        }

        int imported = 0;

        try
        {
            Directory.CreateDirectory(root);
        }
        catch (Exception ex)
        {
            GD.PrintErr($"MusicSystem: cannot create {root}: {ex.Message}");
            return 0;
        }

        foreach (string file in files)
        {
            string extension = System.IO.Path.GetExtension(file).ToLowerInvariant();

            if (extension != ".mp3" && extension != ".ogg" && extension != ".wav")
            {
                continue;
            }

            try
            {
                string target = System.IO.Path.Combine(root, System.IO.Path.GetFileName(file));
                System.IO.File.Copy(file, target, overwrite: true);
                imported++;
            }
            catch (Exception ex)
            {
                GD.PrintErr($"MusicSystem: cannot import {file}: {ex.Message}");
            }
        }

        if (imported > 0)
        {
            _library.Rescan();
        }

        return imported;
    }

    /// <summary>Releases audio resources so Godot can shut down cleanly.</summary>
    public void Shutdown()
    {
        try
        {
            _player.Stop();
            _player.Stream = null;
        }
        catch (Exception)
        {
            // Shutting down anyway.
        }

        // Drop every C# reference to the decoded stream; otherwise the AudioStream
        // is still counted as in use when the engine tears down.
        _decoder = null;
        _analyzer = null;
        _decoded = null;
        _analysis = null;
        _library.Dispose();

        GC.Collect();
        GC.WaitForPendingFinalizers();
    }

    /// <summary>Stops the clock too, so a pause does not dump a burst of events on resume.</summary>
    public void SetPaused(bool paused)
    {
        _paused = paused;
        _player.StreamPaused = paused || _editorPaused;
    }

    /// <summary>
    /// Playback rate for the editor (1 = normal). Slowing the audio also slows the
    /// chart clock, because that is driven by the playback position, so patterns stay
    /// in sync while learning a section.
    /// </summary>
    public float PlaybackSpeed
    {
        get => _player.PitchScale;
        set => _player.PitchScale = Math.Clamp(value, 0.25f, 1f);
    }

    public void RescanLibrary()
    {
        _library.Rescan();

        if (_library.Count == 0)
        {
            State = MusicState.Unavailable;
            _player.Stop();
        }
    }

    /// <summary>
    /// Set when the track has played to its end. The game scene watches this to show
    /// the results screen; nothing restarts automatically.
    /// </summary>
    public bool SongFinished { get; private set; }

    private void OnPlaybackFinished()
    {
        if (!_autoAdvance || SongFinished)
        {
            return;
        }

        SongFinished = true;
        State = MusicState.Finished;
    }

    /// <summary>Called once per physics tick, before the bullets are updated.</summary>
    public void Update()
    {
        _library.Poll();

        switch (State)
        {
            case MusicState.Decoding:
                StepDecoding();
                break;

            case MusicState.Analysing:
                StepAnalysing();
                break;

            case MusicState.Playing:
                DriveFromPlayback();
                break;
        }
    }

    private void StepDecoding()
    {
        if (_decoder == null)
        {
            State = MusicState.Unavailable;
            return;
        }

        // Decode a few slices per frame, enough to finish in a second or two while
        // keeping each frame cheap.
        for (int i = 0; i < 6 && !_decoder.Finished; i++)
        {
            _decoder.Step();
        }

        if (!_decoder.Finished)
        {
            return;
        }

        _decoded = _decoder.Build();
        _decoder = null;

        if (_decoded == null || _decoded.Samples.Length < 4096)
        {
            GD.PrintErr("MusicSystem: decoded audio is too short");
            State = MusicState.Unavailable;
            return;
        }

        // A hand-authored or previously generated chart already describes the song:
        // skip the whole FFT analysis and play straight from the chart.
        Chart? saved = LoadPreferredChart(_decoded.Name);

        if (saved != null && OS.GetEnvironment("SOB_ANALYZE") != "1")
        {
            BeginChartOnly(saved);
            return;
        }

        _analyzer = new SongAnalyzer(_decoded);
        State = MusicState.Analysing;
    }

    private void StepAnalysing()
    {
        if (_analyzer == null)
        {
            State = MusicState.Unavailable;
            return;
        }

        _analyzer.Step();

        if (!_analyzer.Finished)
        {
            return;
        }

        _analysis = _analyzer.Result;
        _analyzer = null;

        if (_analysis == null || _decoded == null)
        {
            State = MusicState.Unavailable;
            return;
        }

        GD.Print($"MusicSystem: {_analysis.SongName}: {_analysis.Summary()}");
        GD.Print($"MusicSystem: decoded {_decoded.Duration:0.00}s from {_decoded.Samples.Length} samples " +
                 $"(mix rate {AudioServer.GetMixRate():0})");
        GD.Print($"MusicSystem: loudness={_analysis.IntegratedLufs:0.00} LUFS peak={_analysis.Peak:0.000}");

        if (OS.GetEnvironment("SOB_ANALYZE") == "1")
        {
            DumpAnalysis(_analysis);
            DumpGuitarBand();
        }

        Lyrics = LyricsLibrary.TryLoad(CurrentPath ?? string.Empty, _decoded.Duration);
        LoadOrGenerateChart();
        ApplyChartVolume(_chart);

        // Lyrics are part of the analysis, not an action: load them as soon as the
        // track is ready. The fetch is skipped when a sidecar already exists or when
        // this track has already been looked up in this session.
        if (Lyrics == null && CurrentPath != null && _lyricsAttempted.Add(CurrentPath))
        {
            FetchLyrics(null, status =>
            {
                GD.Print($"Lyrics: automatic lookup: {status}");

                if (Lyrics != null)
                {
                    _game.Hud?.ShowBanner($"LYRICS: {Lyrics.Count} LINES", Palette.Amber);
                }
            });
        }

        if (OS.GetEnvironment("SOB_CHARTTEST") == "1" && _chart != null)
        {
            ChartTest(_chart);
        }

        _player.Stream = _decoded.Stream;
        _songClock = 0f;
        _autoAdvance = true;
        State = MusicState.Playing;
        _player.Play();
        _chartPlayer.Load(_chart, 0f);
    }

    /// <summary>
    /// Plays a saved chart without running the analyser. The chart already carries the
    /// tempo, offset and section map, so only the track metadata the HUD reads is
    /// synthesised; no onsets or loudness are computed.
    /// </summary>
    private void BeginChartOnly(Chart chart)
    {
        _chart = chart;
        ApplyChartVolume(chart);
        _chartPath = PreferredChartFile(chart.Name);
        _analysis = ChartOnlyAnalysis(chart);
        Lyrics = LyricsLibrary.TryLoad(CurrentPath ?? string.Empty, _decoded!.Duration);

        if (OS.GetEnvironment("SOB_CHARTTEST") == "1")
        {
            ChartTest(chart);
        }

        _player.Stream = _decoded.Stream;
        _songClock = 0f;
        _autoAdvance = true;
        State = MusicState.Playing;
        _player.Play();
        _chartPlayer.Load(chart, 0f);

        GD.Print($"MusicSystem: chart-only mode ({chart.Notes.Count} notes, analysis skipped)");
    }

    private SongAnalysis ChartOnlyAnalysis(Chart chart)
    {
        var sections = new SongSection[chart.Sections.Count];

        for (int i = 0; i < sections.Length; i++)
        {
            float start = chart.Sections[i].Time;
            float end = i + 1 < chart.Sections.Count
                ? chart.Sections[i + 1].Time
                : _decoded?.Duration ?? chart.Duration;

            sections[i] = new SongSection
            {
                Start = start,
                End = end,
                Mood = chart.Sections[i].Mood,
                Energy = 0.5f,
                Index = i,
            };
        }

        return new SongAnalysis
        {
            SongName = chart.Name,
            FrameRate = 86,
            Duration = _decoded?.Duration ?? chart.Duration,
            Bpm = chart.Bpm,
            BeatsPerBar = chart.BeatsPerBar,
            BeatTimes = Array.Empty<float>(),
            Rms = Array.Empty<float>(),
            Centroid = Array.Empty<float>(),
            BarIntensity = Array.Empty<float>(),
            Events = Array.Empty<MusicEvent>(),
            Chroma = new float[12],
            KeyName = "chart",
            KickCount = 0,
            SnareCount = 0,
            HatCount = 0,
            Sections = sections,
            Genre = "chart",
        };
    }

    /// <summary>Mid-band energy curve of the first 25 s, for phrase edges in the editor.</summary>
    private void DumpGuitarBand()
    {
        Spectrum? spectrum = _decoded?.Spectrum;

        if (spectrum == null || spectrum.Frames == 0)
        {
            return;
        }

        const int low = 11;
        const int high = 31;
        float[][] data = spectrum.Mono;
        var parts = new List<string>();
        int framesPerStep = Math.Max(1, spectrum.Fps / 10);
        int limit = Math.Min(spectrum.Frames, spectrum.Fps * 25);

        for (int f = 0; f < limit; f += framesPerStep)
        {
            float sum = 0f;
            int n = 0;

            for (int k = f; k < Math.Min(limit, f + framesPerStep); k++)
            {
                for (int b = low; b <= high; b++)
                {
                    sum += data[b][k];
                }

                n++;
            }

            parts.Add((sum / Math.Max(1, n * (high - low + 1)))
                .ToString("0.000", System.Globalization.CultureInfo.InvariantCulture));
        }

        GD.Print($"ANALYSE guitar: {string.Join(",", parts)}");
    }

    /// <summary>Detailed dump used by <c>SOB_ANALYZE=1</c> to check the analysis.</summary>
    private static void DumpAnalysis(SongAnalysis a)
    {
        GD.Print($"ANALYSE bpm={a.Bpm:0.00} key={a.KeyName} frameRate={a.FrameRate} beats={a.BeatTimes.Length} " +
                 $"bars={a.BarIntensity.Length} duration={a.Duration:0.00}");

        if (a.BeatTimes.Length > 1)
        {
            GD.Print($"ANALYSE beatTimes: {string.Join(", ", Array.ConvertAll(a.BeatTimes[..Math.Min(12, a.BeatTimes.Length)], t => t.ToString("0.000")))}");
        }

        var parts = new List<string>();
        for (int i = 0; i < Math.Min(40, a.Events.Length); i++)
        {
            MusicEvent e = a.Events[i];
            parts.Add($"{e.Time:0.00}:{e.Kind.ToString()[0]}{(e.BeatInBar >= 0 ? e.BeatInBar.ToString() : "-")}/{e.Strength:0.0}");
        }

        GD.Print($"ANALYSE first40: {string.Join(" ", parts)}");

        var bars = new List<string>();
        for (int i = 0; i < Math.Min(24, a.BarIntensity.Length); i++)
        {
            bars.Add(a.BarIntensity[i].ToString("0.00"));
        }

        GD.Print($"ANALYSE bars: {string.Join(" ", bars)}");

        var loud = new List<string>();
        for (float t = 0; t < a.Duration; t += 2f)
        {
            loud.Add($"{t:0}:{a.LoudnessAt(t):0.000}/{a.BrightnessAt(t):0.00}");
        }

        GD.Print($"ANALYSE loud/bright: {string.Join(" ", loud)}");

        var layers = new List<string>();
        foreach (LayerChange change in a.LayerChanges)
        {
            layers.Add($"{change.Time:0.00}:{change.CentreHz:0}Hz/+{change.Strength:0.0}");
        }

        GD.Print($"ANALYSE layers: {string.Join(" ", layers)}");

        var sectionText = new List<string>();

        foreach (SongSection section in a.Sections)
        {
            sectionText.Add($"{section.Start:0.000}-{section.End:0.000}:{section.Mood}");
        }

        GD.Print($"ANALYSE sections: {string.Join(" ", sectionText)}");

        var allEvents = new List<string>();

        foreach (MusicEvent e in a.Events)
        {
            allEvents.Add($"{e.Time:0.000}:{e.Kind.ToString()[0]}{e.Strength:0.0}/{e.Midi:0}");
        }

        GD.Print($"ANALYSE eventsall: {string.Join(" ", allEvents)}");

        var loudAll = new List<string>();

        for (float t = 0f; t < a.Duration; t += 0.1f)
        {
            loudAll.Add(a.LoudnessAt(t).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture));
        }

        GD.Print($"ANALYSE loud01all: {string.Join(",", loudAll)}");

        var early = new List<string>();

        foreach (MusicEvent e in a.Events)
        {
            if (e.Time > 32f)
            {
                break;
            }

            early.Add($"{e.Time:0.00}:{e.Kind.ToString()[0]}{e.Strength:0.0}/{e.Midi:0}");
        }

        GD.Print($"ANALYSE events0-32: {string.Join(" ", early)}");

        var fine = new List<string>();

        for (float t = 0f; t < 45f; t += 0.1f)
        {
            fine.Add(a.LoudnessAt(t).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture));
        }

        GD.Print($"ANALYSE loud01: {string.Join(",", fine)}");

        var raw = new List<string>();
        int rawFrames = Math.Min(a.Rms.Length, a.FrameRate * 24);

        for (int i = 0; i < rawFrames; i++)
        {
            raw.Add(a.Rms[i].ToString("0.000", System.Globalization.CultureInfo.InvariantCulture));
        }

        GD.Print($"ANALYSE rms24: {string.Join(",", raw)}");
        GD.Print($"ANALYSE fps={a.FrameRate}");

        var quarter = new List<string>();

        for (float t = 0f; t < a.Duration; t += 0.25f)
        {
            quarter.Add(a.LoudnessAt(t).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture));
        }

        GD.Print($"ANALYSE loudquarter: {string.Join(",", quarter)}");
    }

    private void DriveFromPlayback()
    {
        if (_chart == null || _decoded == null)
        {
            return;
        }

        // The automated dodging test runs headless, where the dummy audio device never
        // advances its playback position. Driving the chart from the frame clock makes
        // those runs deterministic and independent of the audio hardware.
        if (DebugFlags.BotMode || DebugFlags.BenchMode)
        {
            _songClock = Math.Min(_decoded.Duration, _songClock + 1f / Sim.TicksPerSecond);
            _chartPlayer.Update(_songClock, _game.Player.Pos);

            if (DebugFlags.BenchMode && _songClock >= _decoded.Duration - 1e-4f && !SongFinished)
            {
                SongFinished = true;
                State = MusicState.Finished;
            }

            return;
        }

        _songClock = _clockOverride ?? (float)_player.GetPlaybackPosition();

        _chartPlayer.Update(_songClock, _game.Player.Pos);
    }

    // -------------------------------------------------------------------------
    // Chart management
    // -------------------------------------------------------------------------

    private void LoadOrGenerateChart()
    {
        if (_analysis == null)
        {
            return;
        }

        Chart? loaded = LoadPreferredChart(_analysis.SongName);

        if (loaded != null)
        {
            _chart = loaded;
            _chartPath = PreferredChartFile(_analysis.SongName);
            _chart.SongPath = CurrentPath ?? _chart.SongPath;
            GD.Print($"MusicSystem: using saved chart ({loaded.Notes.Count} notes)");
            return;
        }

        _chart = ChartGenerator.Generate(_analysis, CurrentPath ?? string.Empty, Lyrics);
        _chartPath = null;
        GD.Print($"MusicSystem: generated chart ({_chart.Notes.Count} notes)");
    }

    /// <summary>Colours are stored as 8-bit hex, so compare with that tolerance.</summary>
    private static bool ColourMatches(Color a, Color b)
    {
        const float tolerance = 1.5f / 255f;

        return Math.Abs(a.R - b.R) < tolerance
               && Math.Abs(a.G - b.G) < tolerance
               && Math.Abs(a.B - b.B) < tolerance;
    }

    /// <summary>Round-trips a chart through the file format (used by SOB_CHARTTEST).</summary>
    private void ChartTest(Chart chart)
    {
        string text = chart.Serialise();
        Chart reloaded = Chart.Parse(text, chart.Name);

        int sameFields = 0;
        int shown = 0;

        for (int i = 0; i < Math.Min(chart.Notes.Count, reloaded.Notes.Count); i++)
        {
            ChartNote a = chart.Notes[i];
            ChartNote b = reloaded.Notes[i];

            if (Math.Abs(a.Time - b.Time) < 0.0002f
                && a.Kind == b.Kind
                && a.Count == b.Count
                && Math.Abs(a.Speed - b.Speed) < 0.001f
                && Math.Abs(a.X - b.X) < 0.001f
                && Math.Abs(a.Angle - b.Angle) < 0.001f
                && ColourMatches(a.ColorValue, b.ColorValue)
                && a.Proto == b.Proto)
            {
                sameFields++;
            }
            else if (shown++ < 3)
            {
                GD.Print($"CHARTTEST mismatch {i}: " +
                         $"t {a.Time:0.00000}/{b.Time:0.00000} kind {a.Kind}/{b.Kind} " +
                         $"count {a.Count}/{b.Count} speed {a.Speed:0.0000}/{b.Speed:0.0000} " +
                         $"x {a.X:0.0000}/{b.X:0.0000} angle {a.Angle:0.00000}/{b.Angle:0.00000} " +
                         $"proto {a.Proto}/{b.Proto}");
            }
        }

        GD.Print($"CHARTTEST notes={chart.Notes.Count} reloaded={reloaded.Notes.Count} " +
                 $"matching={sameFields} bpm={reloaded.Bpm:0.000} chars={text.Length}");

        // Dispatch check: a player at t=10 must have fired exactly the notes due
        // there, and seeking back to 0 must fire nothing.
        var player = new ChartPlayer(_game.Bullets);
        player.Load(chart, 0f);
        player.Update(10f, _game.Player.Pos);
        int expected = chart.NoteIndexAfter(10f);
        int fired = player.FiredNotes;
        player.Seek(0f);
        player.Update(0f, _game.Player.Pos);
        int afterSeek = player.FiredNotes;
        GD.Print($"CHARTTEST dispatch fired={fired} expected={expected} afterSeek={afterSeek}");
        _game.Bullets.ClearEnemyBullets(Cx.Zero, 0);

        // Also prove the file path works end to end.
        string path = ChartStore.Save(chart);
        Chart? fromDisk = ChartStore.TryLoad(path);

        if (fromDisk != null)
        {
            GD.Print($"CHARTTEST file={path} notes={fromDisk.Notes.Count} " +
                     $"first={fromDisk.Notes[0].Time:0.000} {fromDisk.Notes[0].KindName} " +
                     $"bytes={new System.IO.FileInfo(path).Length}");
        }
    }

    /// <summary>Set by the editor whenever a note changes, so edits are not lost.</summary>
    public void MarkChartEdited()
    {
        _chartDirty = true;

        if (_chart != null)
        {
            // An edited chart is written back in expanded form; an untouched one keeps
            // its hand-written patterns on save.
            _chart.Edited = true;
        }
    }

    /// <summary>True when the chart has unsaved edits.</summary>
    public bool ChartDirty => _chartDirty;

    /// <summary>True when the generator can rebuild this chart (a real analysis is loaded).</summary>
    public bool CanRegenerate => _analysis != null && _analysis.Genre != "chart";

    /// <summary>Discards the current chart and regenerates it from the analysis.</summary>
    public void RegenerateChart()
    {
        if (_analysis == null || _analysis.Genre == "chart")
        {
            // Loaded from a chart file: there is no analysis to regenerate from.
            return;
        }

        _chart = ChartGenerator.Generate(_analysis, CurrentPath ?? string.Empty, Lyrics);
        _chartPath = null;
        ApplyChartVolume(_chart);
        _chartPlayer.Load(_chart, EditorClock ?? 0f);
    }

    private float _lastLoggedVolume = float.NaN;

    /// <summary>Applies the chart's per-track linear playback gain to the music player.</summary>
    private void ApplyChartVolume(Chart? chart)
    {
        float gain = Math.Clamp(chart?.Volume ?? 1f, 0f, 4f);
        _player.VolumeDb = gain <= 0.0001f ? -80f : (float)(20.0 * Math.Log10(gain));

        if (float.IsNaN(_lastLoggedVolume) || Math.Abs(gain - _lastLoggedVolume) > 0.0005f)
        {
            _lastLoggedVolume = gain;
            GD.Print($"MusicSystem: playback volume gain={gain:0.000} ({_player.VolumeDb:0.0} dB)");
        }
    }

    /// <summary>Linear gain currently applied from the chart's volume header.</summary>
    public float TrackVolumeGain => Math.Clamp(_chart?.Volume ?? 1f, 0f, 4f);

    /// <summary>Writes the current chart to disk and returns the path.</summary>
    public string SaveChart()
    {
        if (_chart == null)
        {
            return string.Empty;
        }

        _chart.SongPath = CurrentPath ?? _chart.SongPath;
        _chart.Name = _chart.Name.Length > 0 ? _chart.Name : SongName;
        string path = ChartStore.Save(_chart, _chartPath);
        _chartPath = path;
        _chartDirty = false;
        return path;
    }

    /// <summary>Saves a snapshot copy as the next version file for this song.</summary>
    public string SaveChartVersion()
    {
        if (_chart == null)
        {
            return string.Empty;
        }

        _chart.SongPath = CurrentPath ?? _chart.SongPath;
        _chart.Name = _chart.Name.Length > 0 ? _chart.Name : SongName;
        string path = ChartStore.SaveVersion(_chart, SongName);
        _chartDirty = false;
        return path;
    }

    /// <summary>Loads any chart file (main chart, a saved version or an import).</summary>
    public bool LoadChartPath(string path)
    {
        Chart? loaded = ChartStore.TryLoad(path);

        if (loaded == null)
        {
            return false;
        }

        loaded.Name = SongName;
        loaded.SongPath = CurrentPath ?? loaded.SongPath;
        _chart = loaded;
        _chartPath = path;
        _chartDirty = false;
        ApplyChartVolume(_chart);
        _chartPlayer.Load(_chart, EditorClock ?? 0f);
        return true;
    }

    /// <summary>Replaces the chart with one converted from a rhythm-game file.</summary>
    public bool ImportChart(string path)
    {
        Chart? imported = ChartImporter.Import(path, SongName);

        if (imported == null)
        {
            return false;
        }

        imported.SongPath = CurrentPath ?? imported.SongPath;
        _chart = imported;
        _chartPath = null;
        _chartDirty = true;
        ApplyChartVolume(_chart);
        _chartPlayer.Load(_chart, EditorClock ?? 0f);
        return true;
    }

    /// <summary>Re-reads the chart file for this track, discarding edits.</summary>
    public bool ReloadChart()
    {
        Chart? loaded = LoadPreferredChart(SongName);

        if (loaded == null)
        {
            return false;
        }

        _chart = loaded;
        _chartPath = PreferredChartFile(SongName);
        ApplyChartVolume(_chart);
        _chartPlayer.Load(_chart, EditorClock ?? 0f);
        return true;
    }

    /// <summary>
    /// Editor clock override: while set, chart playback follows this time instead
    /// of the audio position, so the editor can scrub with the audio paused.
    /// </summary>
    public float? EditorClock
    {
        get => _clockOverride;
        set
        {
            _clockOverride = value;

            if (value.HasValue)
            {
                _songClock = value.Value;
            }
        }
    }

    /// <summary>Moves the audio and chart play head to <paramref name="time"/>.</summary>
    public void Seek(float time)
    {
        if (_decoded != null)
        {
            time = Math.Clamp(time, 0f, _decoded.Duration);
        }

        _songClock = time;
        _chartPlayer.Seek(time);

        if (_decoded == null || _player.Stream == null)
        {
            return;
        }

        // Seek the audio itself. A finished track is restarted here too, so the
        // editor can play again from a scrub position after the song ended.
        bool wasStopped = State == MusicState.Finished;

        if (wasStopped)
        {
            SongFinished = false;
            State = MusicState.Playing;
        }

        if (wasStopped || !_player.Playing)
        {
            _player.Play();
        }

        _player.Seek(time);

        // Seeking must never resume a paused stream: the editor owns the pause while
        // it is open, and scrubbing while paused should stay silent.
        _player.StreamPaused = _editorPaused || _paused;

        // The editor owns the clock until playback resumes; then the audio is
        // authoritative again and the override is dropped by the caller.
        if (_clockOverride.HasValue)
        {
            _clockOverride = time;
        }
    }

    /// <summary>Where the decoder actually is, for diagnostics and the editor.</summary>
    public float AudioPosition => (float)_player.GetPlaybackPosition();

    /// <summary>True while the editor has the audio paused.</summary>
    public bool EditorPaused
    {
        get => _editorPaused;
        set
        {
            _editorPaused = value;
            _player.StreamPaused = value || _paused;
        }
    }
}
