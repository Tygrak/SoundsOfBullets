using System;
using System.Collections.Generic;
using Godot;
using SoundOfBullets.Audio;
using SoundOfBullets.Charts;
using SoundOfBullets.Core;
using SoundOfBullets.Editor;
using SoundOfBullets.UI;

namespace SoundOfBullets.Game;

/// <summary>
/// Game entry point. Owns the frame clock and calls, in order, the player, the
/// enemies, the projectile field and the stage script - the same order Taisei's
/// stage loop uses.
/// </summary>
public partial class GameRoot : Node2D
{
    public int Frame;

    /// <summary>Damage dealt to enemies, in hit points.</summary>
    public double DamageDealt { get; private set; }

    /// <summary>Number of times the player has been hit.</summary>
    public int HitsTaken { get; private set; }

    /// <summary>Bonus points from kills and conductor breaks.</summary>
    public int BonusScore { get; private set; }

    /// <summary>Points earned by grazing.</summary>
    public int GrazeScore { get; private set; }

    public int GrazeCount;

    /// <summary>Points per hit point of damage dealt.</summary>
    public const int PointsPerDamage = 10;

    /// <summary>Fraction of the earned points removed by a hit.</summary>
    public const float HitPenaltyFraction = 0.15f;

    /// <summary>Floor for a single hit, so an early mistake still costs something.</summary>
    public const int MinHitPenalty = 2500;

    /// <summary>Fraction of the score lost when continuing after dying.</summary>
    public const float ContinuePenaltyFraction = 0.5f;

    /// <summary>Big end-of-run bonus for using no bombs and taking no hits.</summary>
    public const int PerfectionBonusPoints = 100000;

    /// <summary>Damage points earned so far.</summary>
    public int DamagePoints => (int)(DamageDealt * PointsPerDamage);

    /// <summary>Points earned from damage, kills and graze, before penalties.</summary>
    public int EarnedPoints => DamagePoints + BonusScore + GrazeScore;

    /// <summary>Points deducted by all hits taken so far.</summary>
    public int HitPenaltyTotal { get; private set; }

    /// <summary>Points lost to continues (50% per continue).</summary>
    public int ContinuePenaltyTotal { get; private set; }

    /// <summary>How many times the player continued after dying this run.</summary>
    public int ContinueCount { get; private set; }

    /// <summary>How many bombs the player used this run.</summary>
    public int BombsUsed { get; private set; }

    /// <summary>True while the pause-style death overlay is up.</summary>
    public bool IsDeathScreenOpen => _deathActive;

    /// <summary>
    /// The score: damage dealt to the boss (and anything else you shoot), plus
    /// graze and kill bonuses, minus hit penalties and continue fees. Never negative.
    /// </summary>
    public int Score => Math.Max(0, EarnedPoints - HitPenaltyTotal - ContinuePenaltyTotal);

    public BulletField Bullets = null!;
    public Control Playfield = null!;
    public LaserField Lasers = null!;
    public PlayerController Player = null!;
    public EnemyField Enemies = null!;
    public FxField Fx = null!;
    public Starfield Stars = null!;
    public Hud Hud = null!;

    public string BossName = "BOSS";
    public bool IsPaused { get; private set; }

    /// <summary>Music playback, analysis and chart management.</summary>
    public MusicSystem Music { get; private set; } = null!;

    /// <summary>In-game chart editor (Tab).</summary>
    public ChartEditor Editor { get; private set; } = null!;

    /// <summary>Esc menu with the options panel (volumes + rebinding).</summary>
    public PauseMenu Pause { get; private set; } = null!;

    private AudioStreamPlayer _musicPlayer = null!;
    private Enemy? _conductor;

    /// <summary>Full-window overlay shown while a track is decoded and analysed.</summary>
    private LoadingScreen Loading = null!;
    private bool _loadingActive;
    private int _loadingFrames;
    private bool _loadingWarmupShown;
    private ulong _loadingWarmupFrame;
    private bool _loadingGarbageCollected;
    private bool _loadingStartupSettled;
    private bool _loadingAudioPaused;

    // One-time cold-start work (OS/GPU driver/runtime warmup) can stall a frame
    // shortly after the process launches. Keep the opaque loading overlay up past
    // that window on the first load so gameplay starts on steady frame times.
    private const long StartupWarmupMs = 5200;

    private DeathScreen DeathMenu = null!;
    private bool _deathActive;

    // Pattern test room mode (started from the main menu): no music, no score;
    // plays a library pattern on a loop for one minute so it can be previewed.
    private const float RoomDuration = 60f;
    private bool _patternRoomMode;
    private bool _roomPaused;
    private int _framePhase;
    private PatternRoom? _patternRoom;
    private Chart? _roomChart;
    private float _roomTime;
    private float _roomBpm = 120f;
    private int _roomDrumBeat;
    private int _roomDrumCount;
    private int _roomDrumCursor;
    private int _roomDrumPlays;
    private int _roomBossMode;

    /// <summary>Test/diagnostic access to the pattern test room state.</summary>
    public string RoomPatternForTest => _roomChart?.Name ?? string.Empty;
    public int RoomNoteCountForTest => _roomChart?.Notes.Count ?? 0;
    public float RoomTimeForTest => _roomTime;
    public float RoomBpmForTest => _roomBpm;
    public int RoomDrumBeatForTest => _roomDrumBeat;
    public int RoomDrumCountForTest => _roomDrumCount;
    public int RoomDrumPlaysForTest => _roomDrumPlays;
    public int RoomEntryCountForTest => _patternRoom?.EntryCount ?? 0;
    public int RoomBossModeForTest => _roomBossMode;
    public bool RoomPausedForTest => _roomPaused;

    /// <summary>True while the Pattern Test Room is the active mode.</summary>
    public bool IsPatternRoomMode => _patternRoomMode;

    /// <summary>Where music-driven patterns are emitted from (the "conductor" fairy).</summary>
    public Cx ConductorPos
    {
        get
        {
            if (_patternRoomMode && _roomChart != null)
            {
                return BossTrack.Evaluate(_roomChart.BossCues, _roomTime);
            }

            if (Music?.Chart != null)
            {
                return BossTrack.Evaluate(Music.Chart.BossCues, Music.Player.Clock);
            }

            return BossTrack.DefaultPosition(Frame / 60.0);
        }
    }

    /// <summary>Test/diagnostic access to the conductor boss.</summary>
    public Enemy? ConductorForTest => _conductor;

    /// <summary>Player position for homing patterns, or null while the player is gone.</summary>
    public Func<Cx?> PlayerTarget { get; private set; } = null!;

    // Cached so passing the graze callback to the field every physics tick does
    // not allocate a fresh delegate.
    private Action<double, Cx, Color> _grazeCallback = null!;

    private readonly System.Diagnostics.Stopwatch _frameTimer = new();
    private double _frameMsAccum;
    private int _frameMsCount;
    private double _bulletMsAccum;
    private int _stressTarget;
    private int _stressCursor;
    private bool _stressChecked;
    private static readonly bool PerfLog = OS.GetEnvironment("SOB_PERF") == "1";
    private static readonly int StressTargetFromEnv =
        int.TryParse(OS.GetEnvironment("SOB_STRESS"), out int stress) && stress > 0 ? stress : -1;
    private static readonly string LyricTestQuery = OS.GetEnvironment("SOB_LYRICSTEST");
    private static readonly bool OpenPauseAtFrame40 = OS.GetEnvironment("SOB_OPENPAUSE") == "1";
    private static readonly string LoadingCaptureSetting = OS.GetEnvironment("SOB_LOADINGCAPTURE");

    // SOB_BENCH: per-process-frame wall times, counted from the first frame after loading.
    private long _benchLastTicks;
    private readonly List<double> _benchFrameTimes = new(16384);
    private double _benchTotalMs;
    private double _benchMaxMs;
    private int _benchDropped16;
    private int _benchDropped33;
    private double _benchMaxBulletMs;
    private int _benchPeakBullets;
    private int _benchPeakBatches;
    private bool _benchDone;
    private int _benchStartGc0;
    private long _benchStartAllocated;
    private static readonly int BombTestFrame = ParseBombTestFrame();
    private static readonly int RestartTestFrame = ParseInt(OS.GetEnvironment("SOB_RESTARTFRAME"));
    private static readonly int HoldRestartFrame = ParseInt(OS.GetEnvironment("SOB_RESTARTHOLD"));

    private static int ParseInt(string value) => int.TryParse(value, out int parsed) ? parsed : -1;

    private static int ParseBombTestFrame() =>
        int.TryParse(OS.GetEnvironment("SOB_BOMBFRAME"), out int frame) ? frame : -1;

    private StageScript _stage = null!;
    private bool _classicActive;
    private const int RestartHoldFrames = 45;
    private const int RestartHoldTicks = RestartHoldFrames * Sim.TicksPerLegacyFrame;

    private int _restartHold;

    /// <summary>Set when a hold-to-restart fires; cleared only after R is released.</summary>
    private bool _restartLocked;

    /// <summary>How many times the run restarted (diagnostics / tests).</summary>
    public int RestartCount { get; private set; }

    private bool _resultShown;
    private bool _validationRun;
    private bool _editorTestMode;
    private float _editorTestStart;
    private string? _startupEditorNotice;
    private bool _lyricTestDone;
    private bool _restartTestDone;
    private bool _holdTestDone;

    /// <summary><c>SOB_CAPTUREAT=&lt;seconds&gt;</c> - capture once the song reaches that time.</summary>
    private static readonly float CaptureAtClock =
        float.TryParse(OS.GetEnvironment("SOB_CAPTUREAT"),
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out float captureAt) ? captureAt : -1f;

    private bool _captureAtDone;
    private int _breaks;
    private bool _gameOverHandled;

    // ---------------------------------------------------------------------
    // Automated dodging test (SOB_BOT / SOB_BOTREPORT)
    // ---------------------------------------------------------------------

    private sealed class BotSection
    {
        public double Frames;
        public int Hits;
        public int Grazes;
        public double MinClear = 999.0;
        public double SumClear;
        public double SumPressure;
        public int Boxed;
        public int Near;      // frames with a bullet inside 40 px
        public int Open;      // frames with nothing inside 150 px
        public int Corner;    // frames spent in an actual playfield corner pocket
        public double SumX;
        public double SumY;
    }

    private static readonly bool BotMode = DebugFlags.BotMode;
    private static readonly bool BotReport = DebugFlags.BotReport;
    private bool _autoplayBot;
    private static readonly StringName ActionMenu = new("menu");
    private static readonly StringName ActionRestart = new("restart");
    private static readonly StringName ActionPause = new("pause");

    private readonly Dictionary<string, BotSection> _botSections = new();
    private Dictionary<string, int>? _botNotes;
    private Dictionary<string, HashSet<string>>? _botVariants;
    private int _botHitsSeen;
    private int _botGrazeSeen;
    private int _botReportFrame;

    public override void _Ready()
    {
        Bullets = GetNode<BulletField>("Playfield/World/Bullets");
        Playfield = GetNode<Control>("Playfield");
        Lasers = GetNode<LaserField>("Playfield/World/Lasers");
        Player = GetNode<PlayerController>("Playfield/World/Player");
        Enemies = GetNode<EnemyField>("Playfield/World/Enemies");
        Fx = GetNode<FxField>("Playfield/World/Fx");
        Stars = GetNode<Starfield>("Playfield/World/Stars");

        Hud = GetNode<Hud>("Hud");
        Loading = GetNode<LoadingScreen>("Loading");
        DeathMenu = GetNode<DeathScreen>("DeathMenu");

        _grazeCallback = OnBulletGraze;

        Player.Bullets = Bullets;
        Player.AcquireTarget = FindNearestEnemy;
        Player.OnGraze = AddGrazeScore;
        Player.OnBomb = OnBomb;
        Player.OnHit = OnPlayerHit;
        Bullets.OnEnemyDamaged = OnEnemyDamaged;
        PlayerTarget = () => Player.IsAlive && !Player.GameOver ? Player.Pos : null;

        Enemies.OnKilled = OnEnemyKilled;

        InputSetup.Ensure();

        Sfx.Init(this);

        _musicPlayer = new AudioStreamPlayer { Bus = GameSettings.MusicBus };
        AddChild(_musicPlayer);

        if (DebugFlags.Mute)
        {
            // Automated runs are silent: no sound while a test drives the game.
            // Decoding and analysis are unaffected; only the output device is muted.
            AudioServer.SetBusMute(0, true);
            GD.Print("audio muted for this run (SOB_SOUND=1 to hear it)");
        }

        // The menu hands over which track to load and whether to open the editor
        // or the pattern test room.
        bool startInPatternRoom = Session.PatternRoom
                                  || OS.GetEnvironment("SOB_PATTERNROOM").Length > 0;
        string? requestedChartPath = Session.ChartPath;
        _startupEditorNotice = Session.EditorNotice;
        Music = new MusicSystem(this, _musicPlayer, Session.SongPath, loadTrack: !startInPatternRoom)
        {
            RequestedChartPath = requestedChartPath,
        };
        Music.Player.Lasers = Lasers;

        bool startInEditor = Session.StartInEditor;
        _autoplayBot = OS.IsDebugBuild()
                       && (GameSettings.AutoplayBot || Session.AutoplayBot)
                       && !startInPatternRoom && !startInEditor;

        if (_autoplayBot)
        {
            Player.EnableAutoplay();
        }

        Session.Clear();

        GetWindow().FilesDropped += OnFilesDropped;

        Editor = GetNode<ChartEditor>("Editor");
        Editor.Bind(this, Music);

        Pause = GetNode<PauseMenu>("PauseMenu");
        Pause.Bind(this);

        if (OS.GetEnvironment("SOB_SETTINGSTEST") == "1")
        {
            GameSettings.SetVolume(VolumeChannel.Music, 0.42f);
            GameSettings.SetBinding("bomb", Key.C);
            GameSettings.Save();
            GD.Print($"SETTINGS written music={GameSettings.MusicVolume:0.00} " +
                     $"bomb={GameSettings.GetBinding("bomb")} file={ProjectSettings.GlobalizePath(GameSettings.Path)}");
        }

        _stage = new StageScript(this);
        Player.ResetPlayer();

        if (startInEditor || OS.GetEnvironment("SOB_EDITOR") == "1")
        {
            // Open the editor as soon as a chart is available.
            CallDeferred(nameof(OpenEditorWhenReady));
        }

        if (OS.GetEnvironment("SOB_EDITTEST") == "1")
        {
            CallDeferred(nameof(RunEditorTest));
        }

        if (OS.GetEnvironment("SOB_SEEKTEST") == "1")
        {
            CallDeferred(nameof(RunSeekTest));
        }

        if (OS.GetEnvironment("SOB_CLICKTEST") == "1")
        {
            CallDeferred(nameof(RunClickTest));
        }

        if (OS.GetEnvironment("SOB_DAWTEST") == "1")
        {
            CallDeferred(nameof(RunDawTest));
        }

        if (OS.GetEnvironment("SOB_PATTERNTEST") == "1")
        {
            CallDeferred(nameof(RunPatternTest));
        }

        if (OS.GetEnvironment("SOB_RELOADTEST") == "1")
        {
            CallDeferred(nameof(RunReloadTest));
        }

        if (OS.GetEnvironment("SOB_LOADINGTEST") == "1")
        {
            CallDeferred(nameof(RunLoadingTest));
        }

        if (OS.GetEnvironment("SOB_RESTARTHOLDTEST") == "1")
        {
            CallDeferred(nameof(RunRestartHoldTest));
        }

        if (OS.GetEnvironment("SOB_DEATHBOMBTEST") == "1")
        {
            CallDeferred(nameof(RunDeathBombTest));
        }

        if (OS.GetEnvironment("SOB_EDITFIXTEST") == "1")
        {
            CallDeferred(nameof(RunEditorFixTest));
        }

        if (OS.GetEnvironment("SOB_EDITPLAYTEST") == "1")
        {
            CallDeferred(nameof(RunEditorPlayTest));
        }

        if (OS.GetEnvironment("SOB_BULLETORDERTEST") == "1")
        {
            CallDeferred(nameof(RunBulletOrderTest));
        }

        if (OS.GetEnvironment("SOB_LIBRARYTEST") == "1")
        {
            CallDeferred(nameof(RunLibraryTest));
        }

        if (OS.GetEnvironment("SOB_GENTEST") == "1")
        {
            CallDeferred(nameof(RunGeneratorTest));
        }

        if (OS.GetEnvironment("SOB_ROOMTEST") == "1")
        {
            CallDeferred(nameof(RunRoomTest));
        }

        _patternRoomMode = startInPatternRoom;

        if (_patternRoomMode)
        {
            _patternRoom = GetNode<PatternRoom>("PatternRoom");
            _patternRoom.Bind(this);
            Hud.Visible = false;
            _patternRoom.Activate();
            return;
        }

        // A track is always loading at this point (unless there is no music at all),
        // so the loading overlay is up before the first rendered frame and the song
        // banner only appears once decoding/analysis is done.
        if (Music.IsLoading)
        {
            EnterLoading();
        }
        else
        {
            ShowSongBanner();
        }
    }

    /// <summary>H toggles the hitbox overlay in the Pattern Test Room only.</summary>
    public override void _UnhandledInput(InputEvent @event)
    {
        if (_patternRoomMode && @event is InputEventKey key && key.Pressed && !key.Echo && key.Keycode == Key.H)
        {
            HitboxOverlay.Toggle();
            _patternRoom?.SyncHitboxToggle();
            GetViewport()?.SetInputAsHandled();
        }
    }

    /// <summary>Pauses/resumes the Pattern Test Room preview without clearing bullets.</summary>
    public void TogglePatternRoomPause()
    {
        if (!_patternRoomMode)
        {
            return;
        }

        _roomPaused = !_roomPaused;
        Player.Frozen = _roomPaused;
        _patternRoom?.UpdateTimer(_roomTime, RoomDuration, _roomPaused);
    }

    /// <summary>Builds a 60-second loop of one library pattern for the test room.</summary>
    public void PreviewPattern(PatternLibraryEntry entry, Color c1, Color c2, Color c3)
    {
        PreviewPattern(entry, ColoursWithOverrides(entry, c1, c2, c3), 120f, 0, PatternRoomBossModes.Patrol);
    }

    /// <summary>
    /// Builds a 60-second loop of one library pattern for the test room with the
    /// chosen tempo, common drum beat (kick/snare/hat onsets for drum-triggered
    /// patterns) and boss movement mode (default patrol or static).
    /// </summary>
    public void PreviewPattern(PatternLibraryEntry entry, Color c1, Color c2, Color c3,
        float bpm, int drumBeat, int bossMode = PatternRoomBossModes.Patrol)
    {
        PreviewPattern(entry, ColoursWithOverrides(entry, c1, c2, c3), bpm, drumBeat, bossMode);
    }

    private static Color[] ColoursWithOverrides(PatternLibraryEntry entry,
        Color c1, Color c2, Color c3)
    {
        var colours = (Color[])entry.Colors.Clone();
        colours[0] = c1;
        colours[1] = c2;
        colours[2] = c3;
        return colours;
    }

    /// <summary>Preview overload used by the Pattern Test Room with all colour slots.</summary>
    public void PreviewPattern(PatternLibraryEntry entry, Color[] colours,
        float bpm, int drumBeat, int bossMode = PatternRoomBossModes.Patrol)
    {
        if (!_patternRoomMode)
        {
            return;
        }

        bpm = Mathf.Clamp(bpm, 40f, 300f);
        drumBeat = Math.Clamp(drumBeat, 0, PatternRoomDrums.Beats.Length - 1);
        bossMode = Mathf.Clamp(bossMode, 0, PatternRoomBossModes.Names.Length - 1);

        var chart = new Chart
        {
            Name = entry.Name,
            Generator = "pattern-library",
            Bpm = bpm,
        };
        var pattern = new ChartScript.Pattern { Name = entry.Name };
        pattern.Lines.AddRange(entry.RenderLines(colours));

        foreach ((string key, string value) in entry.Defaults)
        {
            pattern.Fields[key] = value;
        }

        chart.Patterns.Add(pattern);
        chart.Blocks.Add(new ChartBlock
        {
            Start = 0f,
            End = RoomDuration,
            Pattern = entry.Name,
            Id = "room",
        });

        List<(float Time, string Kind)> drumEvents = PatternRoomDrums.Build(bpm, drumBeat, RoomDuration);
        chart.Drums.AddRange(drumEvents);

        ChartScript.Compile(chart);

        if (bossMode == PatternRoomBossModes.Static)
        {
            // Static preview: ignore any pattern boss commands and hold the boss at
            // the default patrol anchor (top-centre, 240,96).
            chart.BossCues.Clear();
            chart.BossCues.Add(new BossCue { Time = 0f, Kind = BossCueKind.Stay });
        }

        chart.Sort();

        _roomChart = chart;
        _roomTime = 0f;
        _roomPaused = false;
        Player.Frozen = false;
        _roomBpm = bpm;
        _roomDrumBeat = drumBeat;
        _roomDrumCount = drumEvents.Count;
        _roomDrumCursor = 0;
        _roomDrumPlays = 0;
        _roomBossMode = bossMode;
        Music.Player.Load(chart, 0f);
        ResetPatternRoomField();
    }

    /// <summary>
    /// Physics runs at 120 Hz; legacy 60 Hz frame counters (Frame) advance on the
    /// first tick of each pair, while movement/spawning use every tick.
    /// </summary>
    /// <summary>
    /// Pushes the resolved background look (options baseline + chart cues at the
    /// current clock) into the Starfield. Runs every physics tick, including while
    /// paused/options are open, so colour/particle changes apply immediately.
    /// </summary>
    private void SyncBackground()
    {
        Chart? chart = _patternRoomMode ? null : Music?.Chart;
        float time = Music?.Player != null ? (float)Music.Player.Clock : 0f;
        Stars.ApplyBackground(chart, time, GameSettings.BackgroundParticles);
    }

    private void AdvanceClock()
    {
        _framePhase ^= 1;

        if (_framePhase == 1)
        {
            Frame++;
        }
    }

    private void ResetPatternRoomField()
    {
        Bullets.ClearAll();
        Lasers.Clear();
        Fx.Clear();
        Enemies.Clear();
        _conductor = null;
        _bombAge = 0;
        Bullets.ResetLogicClock();
        Player.Frame = Frame;
        Player.ResetPlayer();
        Player.Frozen = false;
        Player.Visible = true;
    }

    /// <summary>
    /// Called when the test room's "Take hits" toggle changes. Resets the player's
    /// lives/bombs and cancels any pending hit so the new mode starts clean.
    /// </summary>
    public void SetPatternRoomHits(bool enabled)
    {
        if (!_patternRoomMode)
        {
            return;
        }

        Player.ResetPlayer();
        Player.Frozen = false;
        Player.Visible = true;

        if (enabled)
        {
            // No spawn grace period in the test room: hits can register right away.
            Player.InvulnerableUntil = Frame;
        }
    }

    private void StepPatternRoom(double delta)
    {
        if (_roomChart == null)
        {
            _patternRoom?.UpdateTimer(0f, RoomDuration, _roomPaused);
            return;
        }

        if (_roomPaused)
        {
            Player.Frozen = true;
            _patternRoom?.UpdateTimer(_roomTime, RoomDuration, true);
            TryCapture();
            return;
        }

        Player.Frozen = false;
        AdvanceClock();
        Bullets.Frame = Frame;
        Player.Frame = Frame;

        _roomTime += (float)delta;

        if (_roomTime >= RoomDuration)
        {
            _roomTime = 0f;
            _roomDrumCursor = 0;
            Music.Player.Load(_roomChart, 0f);
            ResetPatternRoomField();
        }

        // Play the synthetic drum onsets through the sample player so drum
        // patterns and the chosen beat are audible without a music track.
        List<(float Time, string Kind)> drums = _roomChart.Drums;

        while (_roomDrumCursor < drums.Count && drums[_roomDrumCursor].Time <= _roomTime)
        {
            Sfx.Drum(drums[_roomDrumCursor].Kind);
            _roomDrumPlays++;
            _roomDrumCursor++;
        }

        // Watch the pattern without dying by default: the player can move around to
        // test dodging with collisions off. The room's "Take hits" toggle enables
        // real collisions (0.15 s hit delay, bombs, lives, respawn) for testing.
        bool takeHits = _patternRoom?.HitsEnabled ?? false;

        if (!takeHits)
        {
            Player.InvulnerableUntil = Frame + 5;
        }

        Player.Update();

        if (takeHits && Player.GameOver)
        {
            // In the test room, running out of lives auto-continues instead of
            // opening the death screen; the preview keeps rolling.
            Player.ContinueAfterDeath();
        }

        Music.Player.Frame = Frame;
        Music.Player.Update(_roomTime, Player.Pos);
        SyncConductor();
        Enemies.Update();

        Lasers.SetFrame(Frame);
        Lasers.Update(Player, Frame, _grazeCallback, collidePlayer: takeHits);
        Bullets.Update(Player, Enemies.Enemies, _grazeCallback, collidePlayer: takeHits);
        Fx.Update(delta);
        UpdateBomb();
        _patternRoom?.UpdateTimer(_roomTime, RoomDuration, _roomPaused);
        TryCapture();
    }

    /// <summary>Shows the track's name as the level banner (never the game title).</summary>
    private void ShowSongBanner()
    {
        string title = Music.CurrentPath != null || Music.IsDriving
            ? Music.SongName.ToUpperInvariant()
            : "SOUND OF BULLETS";
        Hud.ShowBanner(title, Palette.Teal);
    }

    private static string LoadingStage(MusicState state) =>
        state == MusicState.Decoding ? "DECODING AUDIO" : "ANALYSING TRACK";

    /// <summary>Freezes gameplay and puts the loading overlay up until the track is ready.</summary>
    private void EnterLoading()
    {
        _loadingActive = true;
        _loadingFrames = 0;
        _loadingWarmupShown = false;
        _loadingWarmupFrame = 0;
        _loadingGarbageCollected = false;
        _loadingAudioPaused = false;
        Bullets.ClearPrewarmVisuals();
        Player.Frozen = true;
        Player.Visible = false;
        _restartHold = 0;
        _restartLocked = Input.IsActionPressed(ActionRestart);
        Hud.SetRestartHold(0f);

        // Switching tracks mid-run must not leave bullets or the old boss behind.
        Bullets.ClearAll();
        Lasers.Clear();
        Enemies.Clear();
        Fx.Clear();
        Fx.Prewarm();
        _conductor = null;

        Loading.ShowTrack(Music.SongName, LoadingStage(Music.State), Music.LoadProgress);
    }

    private void FinishLoading()
    {
        _loadingActive = false;
        Loading.HideScreen();
        Player.Frozen = Editor.Active;
        Player.Visible = !Editor.Active;

        if (!Editor.Active)
        {
            ShowSongBanner();
        }

        if (DebugFlags.BenchMode)
        {
            _benchLastTicks = 0;
            _benchStartGc0 = GC.CollectionCount(0);
            _benchStartAllocated = GC.GetTotalAllocatedBytes(false);
        }
    }

    /// <summary>
    /// SOB_BENCH frame pacing recorder: measures wall-clock time between rendered
    /// process frames after loading finishes. A frame over 16.67 ms would miss a
    /// 60 Hz deadline and is counted as a dropped frame.
    /// </summary>
    public override void _Process(double delta)
    {
        if (!DebugFlags.BenchMode || _benchDone)
        {
            return;
        }

        if (Music == null || Music.IsLoading || _loadingActive || Editor.Active)
        {
            _benchLastTicks = 0;
            return;
        }

        long now = System.Diagnostics.Stopwatch.GetTimestamp();

        if (_benchLastTicks != 0)
        {
            double ms = (now - _benchLastTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            _benchFrameTimes.Add(ms);
            _benchTotalMs += ms;

            if (ms > _benchMaxMs)
            {
                _benchMaxMs = ms;
            }

            if (ms > 1000.0 / 60.0)
            {
                _benchDropped16++;

                if (_benchDropped16 <= 25)
                {
                    GD.Print($"BENCH slow song=\"{Music.SongName}\" frame={_benchFrameTimes.Count} " +
                             $"t={Music.Player.Clock:0.00}s ms={ms:0.000} bullets={Bullets.ActiveCount} " +
                             $"bulletMs={Bullets.LastUpdateMs:0.000} gc={GC.CollectionCount(0)}");
                }
            }

            if (ms > 2000.0 / 60.0)
            {
                _benchDropped33++;
            }

            if (_benchFrameTimes.Count % 1200 == 0)
            {
                double avg = _benchTotalMs / _benchFrameTimes.Count;
                GD.Print($"BENCH progress song=\"{Music.SongName}\" frames={_benchFrameTimes.Count} " +
                         $"t={Music.Player.Clock:0.0}s avgMs={avg:0.000} maxMs={_benchMaxMs:0.000} " +
                         $"dropped16={_benchDropped16} dropped33={_benchDropped33} " +
                         $"bullets={Bullets.ActiveCount} peak={_benchPeakBullets}");
            }
        }

        _benchLastTicks = now;
    }

    private static double BenchPercentile(List<double> sorted, double fraction)
    {
        if (sorted.Count == 0)
        {
            return 0.0;
        }

        int index = (int)Math.Floor((sorted.Count - 1) * fraction);
        return sorted[Math.Clamp(index, 0, sorted.Count - 1)];
    }

    private void TrackBenchPhysics()
    {
        if (!DebugFlags.BenchMode)
        {
            return;
        }

        if (Bullets.ActiveCount > _benchPeakBullets)
        {
            _benchPeakBullets = Bullets.ActiveCount;
        }

        if (Bullets.BatchCount > _benchPeakBatches)
        {
            _benchPeakBatches = Bullets.BatchCount;
        }

        if (Bullets.LastUpdateMs > _benchMaxBulletMs)
        {
            _benchMaxBulletMs = Bullets.LastUpdateMs;
        }
    }

    private void FinishBenchmark()
    {
        _benchDone = true;

        var sorted = new List<double>(_benchFrameTimes);
        sorted.Sort();

        double wall = _benchTotalMs / 1000.0;
        double avg = sorted.Count > 0 ? _benchTotalMs / sorted.Count : 0.0;
        double fps = wall > 0.0 ? sorted.Count / wall : 0.0;

        GD.Print($"BENCH song=\"{Music.SongName}\" frames={sorted.Count} sim={Music.TrackDuration:0.00}s " +
                 $"wall={wall:0.00}s fps={fps:0.00} avgMs={avg:0.000} " +
                 $"p50Ms={BenchPercentile(sorted, 0.50):0.000} " +
                 $"p99Ms={BenchPercentile(sorted, 0.99):0.000} " +
                 $"p999Ms={BenchPercentile(sorted, 0.999):0.000} maxMs={_benchMaxMs:0.000} " +
                 $"dropped16={_benchDropped16} dropped33={_benchDropped33} " +
                 $"peakBullets={_benchPeakBullets} peakBatches={_benchPeakBatches} " +
                 $"maxBulletMs={_benchMaxBulletMs:0.000} fired={Music.Player.FiredNotes} " +
                 $"gcs={GC.CollectionCount(0) - _benchStartGc0} " +
                 $"allocKB={(GC.GetTotalAllocatedBytes(false) - _benchStartAllocated) / 1024.0:0}");
        GetTree().Quit();
    }

    /// <summary>
    /// Keeps a conductor fairy on screen while music drives the stage. It is
    /// invulnerable: the player is meant to dodge the song, not shoot the DJ.
    /// </summary>
    private void SyncConductor()
    {
        bool roomChartActive = _patternRoomMode && _roomChart != null;

        if (!Music.IsDriving && !roomChartActive)
        {
            if (_conductor != null)
            {
                _conductor.Alive = false;
                _conductor = null;
            }

            return;
        }

        Chart? activeChart = roomChartActive ? _roomChart : Music.Chart;

        if (_conductor == null || !_conductor.Alive)
        {
            // The conductor is the boss: it can be shot for score, and its bar uses
            // the chart's fixed boss_hp (1,000,000 by default, not scaled by length).
            // Emptying it refills the bar and pays a bonus instead of ending the song.
            double hp = activeChart?.BossHp ?? Chart.DefaultBossHp;

            _conductor = Enemies.Spawn(
                ConductorPos,
                MoveParams.Linear(Cx.Zero),
                hp,
                30.0,
                EnemyStyle.HugeFairy,
                null,
                isBoss: true,
                name: Music.SongName);

            if (_conductor != null)
            {
                _conductor.BossVisual = ResolveBossVisual(activeChart);
                _conductor.RefillOnBreak = true;
                _conductor.OnBroken = OnConductorBroken;
            }
        }

        if (_conductor == null)
        {
            return;
        }

        // Chart boss_sprite can be changed live (editor dropdown, undo, live reload).
        BossSpriteSet wantedBoss = ResolveBossVisual(activeChart);

        if (_conductor.BossVisual != wantedBoss)
        {
            _conductor.BossVisual = wantedBoss;
        }

        _conductor.Name = roomChartActive ? (activeChart?.Name ?? "pattern") : Music.SongName;
        _conductor.Pos = ConductorPos;

        // Pulse on the beat: the body scale breathes with the track's intensity.
        float pulse = roomChartActive || Music.Analysis == null
            ? 0f
            : Music.Analysis.LoudnessAt(Music.SongProgress * (Music.Analysis.Duration));
        _conductor.Pulse = 1f + 0.12f * pulse;
    }

    private string? _bossVisualSprite;
    private float _bossVisualFps = float.NaN;
    private float _bossVisualScale = float.NaN;
    private string _bossVisualSong = string.Empty;
    private BossSpriteSet? _bossVisual;

    private BossSpriteSet ResolveBossVisual(Chart? chart)
    {
        string sprite = chart?.BossSprite ?? string.Empty;
        float fps = chart?.BossSpriteFps ?? Chart.DefaultBossSpriteFps;
        float scale = chart?.BossSpriteScale ?? 0f;
        string song = Music.SongName;

        if (_bossVisual != null
            && fps == _bossVisualFps
            && scale == _bossVisualScale
            && string.Equals(song, _bossVisualSong, StringComparison.Ordinal)
            && string.Equals(sprite, _bossVisualSprite, StringComparison.Ordinal))
        {
            return _bossVisual;
        }

        _bossVisualSprite = sprite;
        _bossVisualFps = fps;
        _bossVisualScale = scale;
        _bossVisualSong = song;
        _bossVisual = BossSprites.ResolveSet(sprite, fps, scale, song);
        return _bossVisual;
    }

    public override void _ExitTree()
    {
        Music?.Shutdown();
    }

    /// <summary>True while playing an editor test started from the chart play head.</summary>
    public bool EditorTestModeForTest => _editorTestMode;

    /// <summary>Chart time the current editor test restarts from.</summary>
    public float EditorTestStartForTest => _editorTestStart;

    private bool _pauseOpenedFromEditor;

    /// <summary>
    /// Esc from the chart editor: close the editor and open the normal pause menu
    /// (suppressing the same key press so it does not immediately toggle the menu shut).
    /// </summary>
    public void OpenPauseFromEditor()
    {
        if (Editor.Active)
        {
            Editor.Close();
        }

        Pause.Open();
        _pauseOpenedFromEditor = true;
    }

    /// <summary>
    /// Closes the editor and starts a playable test from <paramref name="startTime"/>.
    /// Test runs get a fresh 3 lives and reset back to the same play head; they never
    /// record a score or open the results screen.
    /// </summary>
    public void StartEditorTest(float startTime)
    {
        if (!Music.HasChart)
        {
            return;
        }

        if (Pause.IsOpen)
        {
            Pause.Close();
        }

        if (Editor.Active)
        {
            Editor.Close();
        }

        float duration = Music.TrackDuration;

        if (duration > 0.01f)
        {
            startTime = Math.Clamp(startTime, 0f, duration);
        }
        else
        {
            startTime = Math.Max(0f, startTime);
        }

        _editorTestMode = true;
        _editorTestStart = startTime;
        _validationRun = false;
        Restart(validation: false);
    }

    /// <summary>Starts a real playthrough from the top to validate the current chart.</summary>
    public void StartValidationRun()
    {
        if (!Music.HasChart)
        {
            return;
        }

        _editorTestMode = false;
        _editorTestStart = 0f;

        if (_autoplayBot)
        {
            _autoplayBot = false;
            Player.DisableMenuAutoplay();
        }

        if (Editor.Active)
        {
            Editor.Close();
        }

        Restart(validation: true);
        Hud.ShowBanner("VALIDATION RUN", Palette.Teal);
    }

    /// <summary>
    /// A test run has reached the end of the song or the player pressed Esc: return
    /// to the chart editor at the position it was started from instead of showing
    /// the results screen or pause menu.
    /// </summary>
    private void ReturnToEditorFromTest(string notice = "test finished - back in the editor")
    {
        float returnTime = _editorTestStart;
        _editorTestMode = false;
        _editorTestStart = 0f;
        _validationRun = false;
        _resultShown = false;
        _deathActive = false;
        _gameOverHandled = false;
        DeathMenu.HideScreen();

        _restartHold = 0;
        Hud.SetRestartHold(0f);

        Bullets.ClearAll();
        Lasers.Clear();
        Enemies.Clear();
        Fx.Clear();
        _conductor = null;

        // Put the editor's paused clock back at the test start. Seek also clears the
        // audio's finished state so the editor's Play button can start again.
        Music.SetPaused(false);
        Music.PlaybackSpeed = 1f;
        Music.EditorPaused = true;
        Music.EditorClock = returnTime;
        Music.Seek(returnTime);

        Player.Frozen = true;
        Player.Visible = false;
        Editor.Open();
        Editor.ShowNotice(notice);
    }

    /// <summary>Hands the run's numbers to the results screen and switches to it.</summary>
    private void ShowResults()
    {
        if (_editorTestMode)
        {
            ReturnToEditorFromTest();
            return;
        }

        _resultShown = true;

        int perfectionBonus = BombsUsed == 0 && HitsTaken == 0 ? PerfectionBonusPoints : 0;
        int authorCandidate = Math.Max(0, EarnedPoints - ContinuePenaltyTotal) + perfectionBonus;

        Session.LastResult = new RunResult
        {
            Song = Music.SongName,
            SongPath = Music.CurrentPath ?? string.Empty,
            Score = Score,
            DamagePoints = DamagePoints,
            Bonus = BonusScore,
            Graze = GrazeScore,
            GrazeCount = GrazeCount,
            Hits = HitsTaken,
            HitPenalty = HitPenaltyTotal,
            Breaks = _breaks,
            Duration = Music.TrackDuration > 0.5f ? Music.TrackDuration : (float)Music.Player.Clock,
            Continues = ContinueCount,
            ContinuePenalty = ContinuePenaltyTotal,
            BombsUsed = BombsUsed,
            PerfectionBonus = perfectionBonus,
            AuthorScore = Music.Chart?.AuthorScore ?? 0,
            AuthorScoreCandidate = authorCandidate,
            IsValidation = _validationRun,
            IsAutoplay = _autoplayBot,
            ChartPath = Music.ChartPath ?? string.Empty,
        };

        // The no-bomb / no-hit bonus is awarded on the results screen at the end.
        Session.LastResult.Score += Session.LastResult.PerfectionBonus;

        if (!_validationRun && !DebugFlags.Automated && !_autoplayBot)
        {
            HighScores.Record(Music.SongName, Session.LastResult.Score);
        }

        Fx.Clear();
        Bullets.ClearAll();
        Lasers.Clear();
        Sfx.Unload();

        Error error = GetTree().ChangeSceneToFile("res://Scenes/Result.tscn");

        if (error != Error.Ok)
        {
            GD.PrintErr($"GameRoot: cannot load the results scene: {error}");
            _resultShown = false;
        }
    }

    private void ReturnToMenu()
    {
        Session.Clear();
        GetTree().ChangeSceneToFile("res://Scenes/Menu.tscn");
    }

    /// <summary>Waits for the first chart, then opens the editor (<c>SOB_EDITOR=1</c>).</summary>
    private async void OpenEditorWhenReady()
    {
        for (int i = 0; i < 3600 && !Music.HasChart; i++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }

        if (Music.HasChart && !Editor.Active)
        {
            Editor.Open();
            Player.Frozen = true;
            Player.Visible = false;

            if (!string.IsNullOrEmpty(_startupEditorNotice))
            {
                Editor.ShowNotice(_startupEditorNotice);
                _startupEditorNotice = null;
            }

            if (OS.GetEnvironment("SOB_EDITORPATTERN") == "1")
            {
                Editor.PressForTest("PatternButton");
            }

            if (OS.GetEnvironment("SOB_EDITORLIBRARY") == "1")
            {
                Editor.PressForTest("LibraryButton");
            }

            string seek = OS.GetEnvironment("SOB_EDITSEEK");

            if (float.TryParse(seek, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out float at) && at > 0f)
            {
                Editor.SeekForTest(at);
            }
        }
    }

    /// <summary>
    /// Scripted editor check (<c>SOB_EDITTEST=1</c>): injects the real key events the
    /// editor listens for and reports what changed, so the input wiring is covered
    /// without a human at the keyboard.
    /// </summary>
    private async void RunEditorTest()
    {
        for (int i = 0; i < 600 && !Music.HasChart; i++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }

        if (!Music.HasChart)
        {
            GD.Print("EDITTEST no chart");
            return;
        }

        // The editor is opened from the pause menu, exactly like a player would.
        Pause.Open();
        await Frames(2);
        Pause.GetNode<Button>("Root/Buttons/EditChart").EmitSignal(BaseButton.SignalName.Pressed);
        await Frames(4);

        if (!Editor.Active)
        {
            GD.Print("EDITTEST FAILED: Edit chart did not open the editor");
            return;
        }

        Chart chart = Music.Chart!;
        int before = chart.Notes.Count;

        // Keep the original file: a hand-authored chart must survive the test, and it
        // would otherwise be rewritten in expanded form by the editor's Save.
        string? chartPath = Music.ChartPath;
        string? backup = chartPath != null && System.IO.File.Exists(chartPath)
            ? System.IO.File.ReadAllText(chartPath)
            : null;

        int index = Math.Min(1, before - 1);
        Editor.SelectForTest(index);
        await Frames(2);

        ChartNote probe = chart.Notes[Editor.SelectedIndex];
        int countBefore = probe.Count;
        float timeBefore = probe.Time;

        // Duplicate, then delete: the note count must return to where it was.
        Editor.PressForTest("CopyButton");
        await Frames(3);
        int afterCopy = Music.Chart!.Notes.Count;
        Editor.PressForTest("DeleteButton");
        await Frames(3);

        Editor.PressForTest("SaveButton");
        await Frames(4);

        // Block UI: add a block from the pattern dropdown, check its notes, delete it.
        int blocksBefore = chart.Blocks.Count;
        Editor.PressForTest("AddBlock");
        await Frames(4);
        bool addedBlock = chart.Blocks.Count == blocksBefore + 1;
        int blockNotes = 0;

        if (addedBlock)
        {
            string id = chart.Blocks[^1].Id;
            blockNotes = chart.Notes.FindAll(note => note.Block == id).Count;
            Editor.PressForTest("DeleteButton");
            await Frames(4);
        }

        // Multi-edit: shift-picked notes change together; Ctrl+Z / Ctrl+Shift+Z undo.
        Editor.SelectForTest(0);
        Editor.PickForTest(0);
        Editor.PickForTest(1);
        float speed0 = chart.Notes[0].Speed;
        float speed1 = chart.Notes[1].Speed;
        Editor.SetSpeedForTest(4.2f);
        await Frames(3);
        bool multi = Math.Abs(chart.Notes[0].Speed - 4.2f) < 0.01f
                     && Math.Abs(chart.Notes[1].Speed - 4.2f) < 0.01f;
        InjectChord(Key.Z, false);
        await Frames(3);
        bool undo = Math.Abs(Music.Chart!.Notes[0].Speed - speed0) < 0.01f
                    && Math.Abs(Music.Chart!.Notes[1].Speed - speed1) < 0.01f;
        InjectChord(Key.Z, true);
        await Frames(3);
        bool redo = Math.Abs(Music.Chart!.Notes[0].Speed - 4.2f) < 0.01f
                    && Math.Abs(Music.Chart!.Notes[1].Speed - 4.2f) < 0.01f;

        GD.Print($"EDITTEST notes {before}->{chart.Notes.Count} copy={afterCopy} " +
                 $"dirty={Music.ChartDirty} selected={Editor.SelectedIndex}/{chart.Notes.Count} " +
                 $"blockAdded={addedBlock} blockNotes={blockNotes} " +
                 $"blocksNow={chart.Blocks.Count}/{blocksBefore} " +
                 $"multi={multi} undo={undo} redo={redo}");

        Editor.Close();
        await Frames(2);

        if (backup != null && chartPath != null)
        {
            System.IO.File.WriteAllText(chartPath, backup);
            Music.ReloadChart();
            GD.Print("EDITTEST restored the original chart file");
        }
        else
        {
            // Nothing was on disk: leave a clean generated chart behind.
            Music.RegenerateChart();
            Music.SaveChart();
        }

        GD.Print("EDITTEST done");
    }

    /// <summary>
    /// Scripted editor test-play check (<c>SOB_EDITPLAYTEST=1</c>): Test from Playhead
    /// gives 3 lives, Reset returns to the test start, and the end of the song returns
    /// to the editor without a results screen or score record.
    /// </summary>
    private async void RunEditorPlayTest()
    {
        for (int i = 0; i < 1200 && (Music.IsLoading || !Music.HasChart); i++)
        {
            await Frames(1);
        }

        if (!Music.HasChart)
        {
            GD.Print("EDITPLAYTEST no chart");
            return;
        }

        Pause.Open();
        await Frames(2);
        Pause.GetNode<Button>("Root/Buttons/EditChart").EmitSignal(BaseButton.SignalName.Pressed);
        await Frames(4);

        if (!Editor.Active)
        {
            GD.Print("EDITPLAYTEST FAILED: editor did not open");
            return;
        }

        Button close = Editor.GetNode<Button>("CloseButton");
        bool labelOk = close.Text == "Test from Playhead";

        Editor.SeekForTest(12.345f);
        await Frames(3);
        Player.Lives = 1;
        Player.Bombs = 1;

        close.EmitSignal(BaseButton.SignalName.Pressed);
        float startedClock = (float)Music.Player.Clock;
        float recordedStart = EditorTestStartForTest;
        bool started = labelOk && !Editor.Active && EditorTestModeForTest
                       && Math.Abs(recordedStart - 12.345f) < 0.02f
                       && Math.Abs(startedClock - 12.345f) < 0.02f
                       && Player.Lives == Constants.PlayerStartLives
                       && Player.Bombs == Constants.PlayerStartBombs
                       && Hud.Visible && !Pause.IsOpen;

        await Frames(6);
        bool running = !Editor.Active && EditorTestModeForTest && !Music.SongFinished;

        // Reset during a test must restart at the play head that started it.
        RestartRun();
        float resetClock = (float)Music.Player.Clock;
        bool resetOk = EditorTestModeForTest
                       && !Editor.Active
                       && Math.Abs(resetClock - 12.345f) < 0.02f
                       && Player.Lives == Constants.PlayerStartLives;

        await Frames(4);

        // Esc during the test returns to the editor at the same play head, not pause.
        Input.ActionPress("pause");
        await Frames(2);
        Input.ActionRelease("pause");
        await Frames(3);
        bool escBack = Editor.Active && !EditorTestModeForTest
                       && Math.Abs(Editor.ChartClockForTest - 12.345f) < 0.05f;

        // Start a second test and simulate the song ending: it must reopen the editor
        // and leave no result.
        Editor.GetNode<Button>("CloseButton").EmitSignal(BaseButton.SignalName.Pressed);
        await Frames(3);
        string? resultBefore = Session.LastResult?.Song;
        var finish = typeof(MusicSystem).GetMethod("OnPlaybackFinished",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        finish?.Invoke(Music, null);
        await Frames(4);

        bool backToEditor = Editor.Active && !EditorTestModeForTest
                            && !Music.SongFinished
                            && Music.State == MusicState.Playing
                            && Math.Abs(Editor.ChartClockForTest - 12.345f) < 0.05f
                            && Session.LastResult?.Song == resultBefore;

        // Esc inside the chart editor must open the pause menu and keep it open.
        InjectKey(Key.Escape);
        await Frames(6);
        bool editorEscPause = !Editor.Active && Pause.IsOpen;

        GD.Print($"EDITPLAYTEST label={labelOk} started={started} running={running} " +
                 $"reset={resetOk} escBack={escBack} backToEditor={backToEditor} " +
                 $"editorEscPause={editorEscPause} " +
                 $"clock={startedClock:0.000} resetClock={resetClock:0.000}");
        GD.Print("EDITPLAYTEST done");
    }

    /// <summary>
    /// Scripted render-order check (<c>SOB_BULLETORDERTEST=1</c>): animated bullets
    /// share one batch per sprite/colour, keep a persistent instance slot while they
    /// live, and keep that slot when other bullets are removed or added.
    /// </summary>
    private async void RunBulletOrderTest()
    {
        await Frames(2);
        var field = new BulletField();
        AddChild(field);
        await Frames(2);

        field.Frame = 0;
        Color color = new("#5e0447");
        var survivors = new List<Bullet>();

        for (int i = 0; i < 4; i++)
        {
            Bullet? b = field.Spawn(BulletProto.Fire,
                new Cx(180 + i * 36, 220),
                MoveParams.Linear(Cx.Zero),
                color,
                flags: BulletFlags.NoCollision | BulletFlags.NoMove,
                timeout: i == 0 ? 4 : 1000);

            if (b != null && i > 0)
            {
                survivors.Add(b);
            }
        }

        field.Update(Player, Enemies.Enemies, (_, _, _) => { }, collidePlayer: false);
        bool singleBatch = field.BatchCount == 1;
        var savedBatch = new int[survivors.Count];
        var savedSlot = new int[survivors.Count];

        for (int i = 0; i < survivors.Count; i++)
        {
            savedBatch[i] = survivors[i].Batch;
            savedSlot[i] = survivors[i].BatchSlot;
        }

        var uniqueSlots = new HashSet<int>(savedSlot);
        bool unique = uniqueSlots.Count == survivors.Count;

        bool stable = true;
        bool animated = false;

        for (int step = 1; step <= 24; step++)
        {
            field.Frame = step;

            if (step % 3 == 0)
            {
                field.Spawn(BulletProto.Fire,
                    new Cx(120 + step * 3, 300),
                    MoveParams.Linear(Cx.Zero),
                    color,
                    flags: BulletFlags.NoCollision | BulletFlags.NoMove,
                    timeout: 1000);
            }

            field.Update(Player, Enemies.Enemies, (_, _, _) => { }, collidePlayer: false);

            for (int i = 0; i < survivors.Count; i++)
            {
                Bullet b = survivors[i];
                stable &= b.Batch == savedBatch[i] && b.BatchSlot == savedSlot[i];
                animated |= b.AnimationFrame > 0;
            }
        }

        bool countsOk = field.WrittenInstances == field.ActiveCount
                        && field.ActiveCount == 3 + 8;

        GD.Print($"BULLETORDERTEST batches={field.BatchCount} single={singleBatch} " +
                 $"slotsUnique={unique} animated={animated} stable={stable} counts={countsOk} " +
                 $"active={field.ActiveCount} written={field.WrittenInstances}");

        field.QueueFree();
        await Frames(1);
        GD.Print("BULLETORDERTEST done");
    }

    /// <summary>
    /// Scripted transport check (<c>SOB_SEEKTEST=1</c>): scrubs, resumes, and proves
    /// that the audio, the chart clock and the spawned bullets all move from the new
    /// position instead of from wherever playback had been.
    /// </summary>
    private async void RunSeekTest()
    {
        for (int i = 0; i < 900 && !Music.HasChart; i++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }

        if (!Music.HasChart)
        {
            GD.Print("SEEKTEST no chart");
            return;
        }

        Pause.Open();
        await Frames(2);
        Pause.GetNode<Button>("Root/Buttons/EditChart").EmitSignal(BaseButton.SignalName.Pressed);
        await Frames(4);

        if (!Editor.Active)
        {
            GD.Print("SEEKTEST FAILED: editor did not open");
            return;
        }

        Editor.SeekForTest(45f);
        await Frames(3);
        CaptureNamed("seek_a_paused45");

        // Scrubbing while paused must not start the music.
        float holdA = Editor.AudioClockForTest;
        await Frames(30);
        float holdB = Editor.AudioClockForTest;
        GD.Print($"SEEKTEST paused seek: audio {holdA:0.000}->{holdB:0.000} " +
                 $"{(Math.Abs(holdB - holdA) < 0.05f ? "OK (stays paused)" : "FAILED: audio resumed")}");
        GD.Print($"SEEKTEST paused at 45: chart={Editor.ChartClockForTest:0.000} " +
                 $"audio={Editor.AudioClockForTest:0.000} bullets={Editor.LiveBulletsForTest}");

        Editor.TogglePlayForTest();
        await Frames(6);
        float startChart = Editor.ChartClockForTest;
        float startAudio = Editor.AudioClockForTest;
        int firedAtStart = Music.Player.FiredNotes;

        await Frames(60);
        float endChart = Editor.ChartClockForTest;
        float endAudio = Editor.AudioClockForTest;
        CaptureNamed("seek_b_playing45");

        GD.Print($"SEEKTEST play: chart {startChart:0.000}->{endChart:0.000} " +
                 $"audio {startAudio:0.000}->{endAudio:0.000} " +
                 $"fired {firedAtStart}->{Music.Player.FiredNotes} " +
                 $"bullets={Editor.LiveBulletsForTest} paused={Editor.PausedForTest}");

        // Scrub while playing: the song should jump and keep running.
        Editor.SeekForTest(20f);
        await Frames(2);
        GD.Print($"SEEKTEST scrub-while-playing: chart={Editor.ChartClockForTest:0.000} " +
                 $"audio={Editor.AudioClockForTest:0.000} paused={Editor.PausedForTest}");

        // Pause, seek somewhere else, resume again.
        Editor.TogglePlayForTest();
        await Frames(2);
        Editor.SeekForTest(75f);
        await Frames(2);
        Editor.TogglePlayForTest();
        await Frames(30);
        GD.Print($"SEEKTEST second resume at 75: chart={Editor.ChartClockForTest:0.000} " +
                 $"audio={Editor.AudioClockForTest:0.000} bullets={Editor.LiveBulletsForTest}");

        Editor.Close();
        await Frames(2);
        GD.Print("SEEKTEST done");
    }

    /// <summary>
    /// Scripted mouse check (<c>SOB_CLICKTEST=1</c>): clicks the seek ruler and the note
    /// ticks with real viewport mouse events, so the timeline's hit areas are tested
    /// the way a player hits them.
    /// </summary>
    private async void RunClickTest()
    {
        for (int i = 0; i < 900 && !Music.HasChart; i++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }

        if (!Music.HasChart)
        {
            GD.Print("CLICKTEST no chart");
            return;
        }

        Pause.Open();
        await Frames(2);
        Pause.GetNode<Button>("Root/Buttons/EditChart").EmitSignal(BaseButton.SignalName.Pressed);
        await Frames(4);

        Chart chart = Music.Chart!;

        // Keep the original file: this test edits notes and must not rewrite a
        // hand-authored chart.
        string? chartPath = Music.ChartPath;
        string? backup = chartPath != null && System.IO.File.Exists(chartPath)
            ? System.IO.File.ReadAllText(chartPath)
            : null;

        Editor.SeekForTest(45f);
        await Frames(3);
        float at = 45f;

        // A click in the seek ruler moves the play head, even where notes are dense.
        Click(Editor.RulerPointForTest(at));
        await Frames(3);
        GD.Print($"CLICKTEST ruler centre: {Editor.ChartClockForTest:0.000} (want {at:0.000})");

        Click(Editor.RulerPointForTest(at - 4f));
        await Frames(3);
        GD.Print($"CLICKTEST ruler -4s: {Editor.ChartClockForTest:0.000} (want {at - 4f:0.000})");

        // The user's exact flow: click the timeline, then press Space.
        InjectKey(Key.Space);
        await Frames(3);
        float playedFrom = Editor.ChartClockForTest;
        await Frames(45);
        GD.Print($"CLICKTEST space after seek: {playedFrom:0.000}->{Editor.ChartClockForTest:0.000} " +
                 $"paused={Editor.PausedForTest} bullets={Editor.LiveBulletsForTest}");
        InjectKey(Key.Space);
        await Frames(3);

        // A click on a tick selects exactly that note and parks the play head on it.
        int index = chart.NearestIndex(Editor.ChartClockForTest);
        string kind = Editor.KindAtForTest(index);
        float noteTime = chart.Notes[index].Time;
        Click(Editor.TickPointForTest(index));
        await Frames(3);
        GD.Print($"CLICKTEST tick {index} ({kind}): selected={Editor.SelectedIndex} " +
                 $"kind={Editor.KindAtForTest(Editor.SelectedIndex)} " +
                 $"clock={Editor.ChartClockForTest:0.000} (want {noteTime:0.000})");

        // Dragging the tick moves that note in time.
        ChartNote dragged = chart.Notes[Editor.SelectedIndex];
        float before = dragged.Time;
        Vector2 from = Editor.TickPointForTest(Editor.SelectedIndex);
        Drag(from, from + new Vector2(24f, 0f));
        await Frames(3);
        GD.Print($"CLICKTEST drag tick: {before:0.000}->{dragged.Time:0.000} " +
                 $"selected={Editor.SelectedIndex}");

        // A click in the note lane still scrubs, so the timeline is never a dead zone.
        float laneTarget = Editor.ChartClockForTest + 1.5f;
        Click(new Vector2(Editor.RulerPointForTest(laneTarget).X, from.Y));
        await Frames(3);
        GD.Print($"CLICKTEST lane click: playhead={Editor.ChartClockForTest:0.000} " +
                 $"(want {laneTarget:0.000}) selected={Editor.SelectedIndex}");

        // Shift-click two ticks and duplicate them as a group.
        int baseIndex = chart.NearestIndex(Editor.ChartClockForTest);
        int secondIndex = Math.Min(chart.Notes.Count - 1, baseIndex + 2);
        int beforeDup = chart.Notes.Count;
        ShiftClick(Editor.TickPointForTest(baseIndex));
        ShiftClick(Editor.TickPointForTest(secondIndex));
        Editor.PressForTest("CopyButton");
        await Frames(3);
        GD.Print($"CLICKTEST shift duplicate: notes {beforeDup}->{chart.Notes.Count} " +
                 $"(want +2) pickedNote={Editor.KindAtForTest(Editor.SelectedIndex)}");

        // Two blocks added at the same play head must land on different lanes.
        int blocksBefore = chart.Blocks.Count;
        Editor.PressForTest("AddBlock");
        await Frames(2);
        Editor.PressForTest("AddBlock");
        await Frames(2);
        int laneA = chart.Blocks.Count > blocksBefore ? chart.Blocks[^2].Lane : -1;
        int laneB = chart.Blocks.Count > blocksBefore + 1 ? chart.Blocks[^1].Lane : -1;
        GD.Print($"CLICKTEST add blocks: {blocksBefore}->{chart.Blocks.Count} " +
                 $"lanes {laneA}/{laneB} distinct={laneA != laneB}");

        Editor.Close();
        await Frames(2);

        if (backup != null && chartPath != null)
        {
            System.IO.File.WriteAllText(chartPath, backup);
            Music.ReloadChart();
            GD.Print("CLICKTEST restored the original chart file");
        }
        else
        {
            Music.RegenerateChart();
            Music.SaveChart();
        }

        GD.Print("CLICKTEST done");
    }

    /// <summary>
    /// Scripted pattern test-room check (<c>SOB_ROOMTEST=1</c>): the room starts on
    /// a library pattern, runs it, switches pattern, and recolours live.
    /// </summary>
    private async void RunRoomTest()
    {
        for (int i = 0; i < 600 && string.IsNullOrEmpty(RoomPatternForTest); i++)
        {
            await Frames(1);
        }

        string first = RoomPatternForTest;
        int firstNotes = RoomNoteCountForTest;
        await Frames(24);
        float time1 = RoomTimeForTest;
        bool running = firstNotes > 0 && time1 > 0.05f;
        PatternRoom? room = GetNodeOrNull<PatternRoom>("PatternRoom");

        if (room == null)
        {
            GD.Print($"ROOMTEST first={first} notes={firstNotes} running={running} room=null");
            return;
        }

        room.SelectPatternForTest("void_phase07_top_rain_and_walls");
        await Frames(4);
        string second = RoomPatternForTest;
        int secondNotes = RoomNoteCountForTest;
        float time2 = RoomTimeForTest;
        room.SetColoursForTest(new Color("#ff0000"), new Color("#00ff00"), new Color("#0000ff"));
        await Frames(4);
        string secondAfter = RoomPatternForTest;
        int beforeArrow = room.SelectedIndex;
        bool noFocus = GetViewport().GuiGetFocusOwner() == null;
        Input.ParseInputEvent(new InputEventKey { Keycode = Key.Up, PhysicalKeycode = Key.Up, Pressed = true });
        await Frames(2);
        Input.ParseInputEvent(new InputEventKey { Keycode = Key.Up, PhysicalKeycode = Key.Up, Pressed = false });
        await Frames(2);
        bool arrowStays = room.SelectedIndex == beforeArrow && RoomPatternForTest == secondAfter;
        bool defaultNoDrums = RoomDrumBeatForTest == PatternRoomDrums.DefaultBeatIndex
                              && RoomDrumCountForTest == 0;
        int drumsBefore = RoomDrumCountForTest;
        float bpmBefore = RoomBpmForTest;
        room.SetTimingForTest(180f, 4);
        await Frames(4);
        bool timingChanged = Math.Abs(RoomBpmForTest - 180f) < 0.1f && RoomDrumBeatForTest == 4
                             && RoomDrumCountForTest > drumsBefore && RoomDrumCountForTest > 0
                             && RoomPatternForTest == secondAfter && RoomTimeForTest >= 0f
                             && RoomDrumPlaysForTest > 0;

        // Editing a pattern library file while the room is open reloads the list and
        // recompiles the selected pattern automatically (keeping colour tweaks).
        string tempPatternPath = ProjectSettings.GlobalizePath("user://Patterns/zz_room_reload_test.sob");
        bool reloadOk = false;

        try
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(tempPatternPath)!);
            System.IO.File.WriteAllText(tempPatternPath,
                "pattern zz_room_reload_test\n" +
                "colors:#ff0000,#00ff00,#0000ff\n" +
                "tags:test,reload\n" +
                "desc:\"test pattern for live reload\"\n" +
                "default:\n" +
                "  shot(boss, 0, form=fan, count=1, spread=0, speed=2, color={color1})\n" +
                "  sleep 1\n" +
                "end\n");
            await Frames(24);
            room.SelectPatternForTest("zz_room_reload_test");
            await Frames(3);
            string loadedName = RoomPatternForTest;
            int beforeEditNotes = RoomNoteCountForTest;
            room.SetColoursForTest(new Color("#112233"), new Color("#445566"), new Color("#778899"));
            await Frames(2);
            System.IO.File.WriteAllText(tempPatternPath,
                "pattern zz_room_reload_test\n" +
                "colors:#ff0000,#00ff00,#0000ff\n" +
                "tags:test,reload\n" +
                "desc:\"test pattern for live reload (edited)\"\n" +
                "default:\n" +
                "  shot(boss, 0, form=fan, count=4, spread=24, speed=2, color={color1})\n" +
                "  sleep 0.5\n" +
                "end\n");
            await Frames(24);
            int afterEditNotes = RoomNoteCountForTest;
            Color keptColour = room.Colour1ForTest;
            reloadOk = loadedName == "zz_room_reload_test"
                       && afterEditNotes > beforeEditNotes
                       && RoomPatternForTest == "zz_room_reload_test"
                       && Math.Abs(keptColour.R - new Color("#112233").R) < 0.001f;
        }
        finally
        {
            if (System.IO.File.Exists(tempPatternPath))
            {
                System.IO.File.Delete(tempPatternPath);
            }

            await Frames(24);
        }

        // File picker: the pattern list is grouped per .sob file and switching file
        // shows only that file's patterns; selecting by name switches file too.
        bool filePickerOk = false;

        if (room != null)
        {
            int common2Count = 0;

            foreach (PatternLibraryEntry entry in PatternLibrary.LoadAll())
            {
                if (entry.File.EndsWith("common2.sob", StringComparison.OrdinalIgnoreCase))
                {
                    common2Count++;
                }
            }

            room.SelectFileForTest("common2.sob");
            await Frames(2);
            bool inCommon2 = room.SelectedFileForTest.Contains("common2.sob", StringComparison.OrdinalIgnoreCase)
                             && room.EntryCount == common2Count && common2Count > 0;
            room.SelectPatternForTest("sakuya_time_stop");
            await Frames(2);
            bool pickedCommon2 = RoomPatternForTest == "sakuya_time_stop"
                                 && room.SelectedFileForTest.Contains("common2.sob", StringComparison.OrdinalIgnoreCase);
            room.SelectPatternForTest("full_width_slow_rain");
            await Frames(2);
            bool pickedCommon = RoomPatternForTest == "full_width_slow_rain"
                                && room.SelectedFileForTest.Contains("common.sob", StringComparison.OrdinalIgnoreCase);
            filePickerOk = room.FileCountForTest >= 3 && inCommon2 && pickedCommon2 && pickedCommon;
        }

        // Boss movement mode: default sine patrol vs static at the top-centre anchor.
        bool bossModesOk = false;

        if (room != null)
        {
            Cx patrolA = ConductorPos;
            await Frames(20);
            Cx patrolB = ConductorPos;
            bool patrolMoves = (patrolB - patrolA).Abs > 1.0;
            room.SetBossModeForTest(PatternRoomBossModes.Static);
            await Frames(3);
            Cx staticA = ConductorPos;
            await Frames(20);
            Cx staticB = ConductorPos;
            bool staticStays = (staticB - staticA).Abs < 0.01
                               && Math.Abs(staticA.X - 240.0) < 0.5
                               && Math.Abs(staticA.Y - 96.0) < 0.5;
            bossModesOk = room.BossModeForTest == PatternRoomBossModes.Static
                          && RoomBossModeForTest == PatternRoomBossModes.Static
                          && patrolMoves && staticStays;
            room.SetBossModeForTest(PatternRoomBossModes.Patrol);
            await Frames(2);
        }

        // "Take hits" toggle: off by default (invulnerable); when enabled, hits go
        // through the normal 0.15 s delay and consume a life.
        bool hitsOk = false;

        if (room != null)
        {
            bool offByDefault = !room.HitsEnabled;
            await Frames(2);
            bool invulnerableByDefault = Player.InvulnerableUntil > Frame;
            int livesBeforeHits = Player.Lives;
            int hitsBefore = HitsTaken;
            room.SetHitsEnabledForTest(true);
            await Frames(2);
            Player.InvulnerableUntil = 0;
            Player.Hit();
            await Frames(4);
            bool pendingWhenOn = Player.HitPending && room.HitsEnabled;
            await Frames(12);
            bool tookHit = (Player.Lives < livesBeforeHits || HitsTaken > hitsBefore)
                           && Player.Lives == livesBeforeHits - 1;
            room.SetHitsEnabledForTest(false);
            await Frames(2);
            bool offAgain = !room.HitsEnabled && Player.Lives == Constants.PlayerStartLives;
            hitsOk = offByDefault && invulnerableByDefault && pendingWhenOn && tookHit && offAgain;
        }

        // Hitbox overlay toggle: off by default; toggling shows/hides the debug node.
        bool hitboxesOk = false;

        if (room != null)
        {
            bool offByDefault = !room.HitboxesEnabled;
            room.SetHitboxesForTest(true);
            await Frames(2);
            bool shown = room.HitboxesEnabled && HitboxOverlay.Enabled
                         && HitboxOverlay.Instance != null && HitboxOverlay.Instance.Visible;
            room.SetHitboxesForTest(false);
            await Frames(2);
            bool hidden = !room.HitboxesEnabled && !HitboxOverlay.Enabled
                          && (HitboxOverlay.Instance == null || !HitboxOverlay.Instance.Visible);
            hitboxesOk = offByDefault && shown && hidden;
        }

        // Pattern Test Room pause: freezing must hold the room clock and resume cleanly.
        bool pauseOk = false;

        if (room != null)
        {
            room.TogglePauseForTest();
            await Frames(2);
            float pausedA = RoomTimeForTest;
            await Frames(12);
            float pausedB = RoomTimeForTest;
            bool holds = RoomPausedForTest && Math.Abs(pausedB - pausedA) < 0.001f;
            room.TogglePauseForTest();
            await Frames(12);
            bool resumes = !RoomPausedForTest && RoomTimeForTest > pausedB + 0.05f;
            pauseOk = holds && resumes;
        }

        GD.Print($"ROOMTEST first={first} notes={firstNotes} running={running} time={time1:0.00} " +
                 $"entries={RoomEntryCountForTest} second={second} secondNotes={secondNotes} " +
                 $"afterColour={secondAfter} time2={time2:0.00} noFocus={noFocus} arrowStays={arrowStays} " +
                 $"bpm={bpmBefore}->{RoomBpmForTest} drums={drumsBefore}->{RoomDrumCountForTest} " +
                 $"noDrumsDefault={defaultNoDrums} hits={hitsOk} hitboxes={hitboxesOk} pause={pauseOk} bossModes={bossModesOk} filePicker={filePickerOk} " +
                 $"drumPlays={RoomDrumPlaysForTest} timing={timingChanged} reload={reloadOk} " +
                 $"ok={second == "void_phase07_top_rain_and_walls" && secondNotes > 0 && timingChanged && reloadOk && defaultNoDrums && hitsOk && hitboxesOk && pauseOk && bossModesOk && filePickerOk}");
        GD.Print("ROOMTEST done");
    }

    /// <summary>
    /// Scripted generator check (<c>SOB_GENTEST=1</c>): builds a synthetic song with
    /// every section mood, lyrics and accents, generates a pattern-driven chart,
    /// round-trips it through chart text, and checks every note is owned by a block.
    /// </summary>
    private async void RunGeneratorTest()
    {
        await Frames(2);

        const float duration = 120f;
        const float bpm = 120f;
        var beatTimes = new List<float>();
        var rms = new float[7200];
        var centroid = new float[7200];
        var barIntensity = new float[260];
        var events = new List<MusicEvent>();

        for (int i = 0; i < rms.Length; i++)
        {
            rms[i] = 0.45f + 0.25f * MathF.Sin(i * 0.013f);
            centroid[i] = 900f + 300f * MathF.Sin(i * 0.007f);
        }

        for (int i = 0; i < barIntensity.Length; i++)
        {
            barIntensity[i] = 0.35f + 0.55f * MathF.Abs(MathF.Sin(i * 0.17f));
        }

        for (float t = 0.5f; t < duration; t += 0.5f)
        {
            beatTimes.Add(t);
            float cycle = t % 2f;
            DrumKind kind = cycle < 0.5f ? DrumKind.Kick : cycle < 1.5f ? DrumKind.Snare : DrumKind.Hat;
            events.Add(new MusicEvent(t, 0.65f + 0.25f * MathF.Sin(t), kind, (int)(t / 0.5f) % 4, 60f));
            if ((int)(t * 2) % 4 == 1)
            {
                events.Add(new MusicEvent(t + 0.23f, 0.55f, DrumKind.Other, -1, 64f));
            }
        }

        var moods = new[] { "pulse", "spiral", "weave", "wall", "needle", "pulse", "spiral" };
        var sections = new SongSection[moods.Length];

        for (int i = 0; i < sections.Length; i++)
        {
            float start = i * (duration / sections.Length);
            float end = (i + 1) * (duration / sections.Length);
            sections[i] = new SongSection
            {
                Start = start,
                End = end,
                Mood = moods[i],
                Energy = 0.25f + 0.65f * (i / (float)(sections.Length - 1)),
                Index = i,
            };
        }

        var chroma = new float[12];
        chroma[1] = 0.8f;
        chroma[8] = 0.5f;

        var song = new SongAnalysis
        {
            SongName = "gentest",
            FrameRate = 60,
            Duration = duration,
            Bpm = bpm,
            BeatsPerBar = 4,
            BeatTimes = beatTimes.ToArray(),
            Rms = rms,
            Centroid = centroid,
            BarIntensity = barIntensity,
            Events = events.ToArray(),
            Chroma = chroma,
            KeyName = "C",
            KickCount = events.FindAll(e => e.Kind == DrumKind.Kick).Count,
            SnareCount = events.FindAll(e => e.Kind == DrumKind.Snare).Count,
            HatCount = events.FindAll(e => e.Kind == DrumKind.Hat).Count,
            Sections = sections,
            Entrances = new[]
            {
                new InstrumentEntrance(12f, 2),
                new InstrumentEntrance(53f, 4),
            },
            LayerChanges = new[]
            {
                new LayerChange(31f, 2200f, 2.4f),
                new LayerChange(74f, 180f, 1.6f),
            },
            Genre = "test",
        };

        var lyrics = new List<LyricLine>
        {
            new() { Time = 2.5f, Text = "first line", Sentiment = 0.6f },
            new() { Time = 18.0f, Text = "a much longer colder line with a sour mood", Sentiment = -0.7f },
            new() { Time = 40.0f, Text = "third line", Sentiment = 0.1f },
            new() { Time = 80.0f, Text = "fourth line over the wall section", Sentiment = -0.2f },
        };

        Chart chart = ChartGenerator.Generate(song, "TestData/gentest.mp3", lyrics);
        string text = chart.Serialise();
        Chart reloaded = Chart.Parse(text, chart.Name);

        int same = 0;

        for (int i = 0; i < Math.Min(chart.Notes.Count, reloaded.Notes.Count); i++)
        {
            ChartNote a = chart.Notes[i];
            ChartNote b = reloaded.Notes[i];

            if (Math.Abs(a.Time - b.Time) < 0.0005f && a.Kind == b.Kind
                && a.Count == b.Count && Math.Abs(a.Speed - b.Speed) < 0.002f
                && a.Proto == b.Proto)
            {
                same++;
            }
        }

        bool allOwned = chart.Notes.Count > 0 && chart.Notes.TrueForAll(n => n.Block.Length > 0);
        bool hasPatterns = chart.Patterns.Count >= sections.Length * 2;
        bool hasBlocks = chart.Blocks.Count >= sections.Length * 2;
        bool textPatterns = text.Contains("pattern auto_s0_", StringComparison.Ordinal)
                            && text.Contains("block ", StringComparison.Ordinal);
        bool ok = allOwned && hasPatterns && hasBlocks && textPatterns
                  && reloaded.Notes.Count == chart.Notes.Count && same == chart.Notes.Count;

        GD.Print($"GENTEST patterns={chart.Patterns.Count} blocks={chart.Blocks.Count} " +
                 $"notes={chart.Notes.Count} reloaded={reloaded.Notes.Count} same={same} " +
                 $"owned={allOwned} chars={text.Length} ok={ok}");
        GD.Print("GENTEST done");
    }

    /// <summary>
    /// Scripted pattern-library check (<c>SOB_LIBRARYTEST=1</c>): every library entry
    /// loads, renders with custom colours, and compiles to a chart with notes.
    /// </summary>
    private async void RunLibraryTest()
    {
        await Frames(2);
        List<PatternLibraryEntry> entries = PatternLibrary.LoadAll();
        var failed = new List<string>();
        int totalNotes = 0;
        bool coloursOk = true;
        bool phase9Ok = false;
        int phase9Notes = 0;
        var custom1 = new Color("#112233");
        var custom2 = new Color("#445566");
        var custom3 = new Color("#778899");

        foreach (PatternLibraryEntry entry in entries)
        {
            List<string> rendered = entry.RenderLines(custom1, custom2, custom3);

            if (entry.Lines.Exists(l => l.Contains("{color1}", StringComparison.Ordinal)))
            {
                bool unresolved = rendered.Exists(l =>
                    System.Text.RegularExpressions.Regex.IsMatch(l, @"\{color\d+\}"));
                coloursOk &= rendered.Exists(l => l.Contains("#112233", StringComparison.OrdinalIgnoreCase))
                             && !unresolved;
            }

            var chart = new Chart { Name = entry.Name };
            var pattern = new ChartScript.Pattern { Name = entry.Name };
            pattern.Lines.AddRange(rendered);
            chart.Patterns.Add(pattern);
            var block = new ChartBlock { Start = 0f, End = 60f, Pattern = entry.Name, Id = "lib" };
            chart.Blocks.Add(block);

            // Synthetic drum loop so kick/snare/hat-triggered patterns fire too.
            string[] kinds = { "K", "S", "H", "O" };

            for (int i = 0; i < 120; i++)
            {
                chart.Drums.Add((0.25f + i * 0.5f, kinds[i % kinds.Length]));
            }

            try
            {
                ChartScript.CompileBlock(chart, block);
                int notes = chart.Notes.Count;

                if (notes == 0)
                {
                    failed.Add(entry.Name + "(0 notes)");
                }
                else
                {
                    totalNotes += notes;
                }

                if (entry.Name == "void_phase09_player_ring_pulses")
                {
                    phase9Notes = notes;

                    int CountAt(float t)
                    {
                        int count = 0;

                        foreach (ChartNote note in chart.Notes)
                        {
                            if (Math.Abs(note.Time - t) < 0.02f)
                            {
                                count++;
                            }
                        }

                        return count;
                    }

                    phase9Ok = notes > 0
                               && chart.Notes.TrueForAll(n => n.FromPlayer)
                               && CountAt(0.5f) == 15 && CountAt(2.25f) == 18
                               && CountAt(4.0f) == 23 && CountAt(12.75f) == 27
                               && CountAt(32.5f) == 4
                               && chart.Notes.FindAll(n => Math.Abs(n.Time - 0.5f) < 0.02f)
                                   .TrueForAll(n => !n.AimPlayer && Math.Abs(n.Speed - 0.95f) < 0.001f)
                               && chart.Notes.FindAll(n => Math.Abs(n.Time - 12.75f) < 0.02f
                                                           && n.CullMargin > 0f)
                                   .TrueForAll(n => n.AimPlayer && Math.Abs(n.Speed - 1.45f) < 0.001f)
                               && chart.Notes.Exists(n => Math.Abs(n.Time - 32.5f) < 0.02f
                                                          && n.CullMargin > 300f);
                }
            }
            catch (Exception ex)
            {
                failed.Add(entry.Name + "(" + ex.Message + ")");
            }
        }

        PatternLibraryEntry? first = entries.Find(e => e.Name == "full_width_slow_rain");
        bool metaOk = first != null
                      && first.Description.Contains("Slow full-width rain", StringComparison.Ordinal)
                      && first.Tags.Contains("calm", StringComparison.Ordinal)
                      && Math.Abs(first.Colors[0].R - new Color("#9fd0ff").R) < 0.001f
                      && Math.Abs(first.Colors[2].B - new Color("#ff7fd2").B) < 0.001f
                      && first.Defaults.Count == 0;
        GD.Print($"LIBRARYTEST entries={entries.Count} totalNotes={totalNotes} colours={coloursOk} " +
                 $"meta={metaOk} phase9={phase9Ok}({phase9Notes}) failed=[{string.Join(", ", failed)}]");
        GD.Print("LIBRARYTEST done");
    }

    /// <summary>
    /// Scripted editor check (<c>SOB_EDITFIXTEST=1</c>): Add block lands exactly at
    /// the play head, blocks can live on 8 lanes, shift-click keeps the previous
    /// block selected, and the selected block wins when resizing near another block.
    /// </summary>
    private async void RunEditorFixTest()
    {
        for (int i = 0; i < 3600 && (Music.IsLoading || !Music.HasChart); i++)
        {
            await Frames(1);
        }

        Pause.Open();
        await Frames(2);
        Pause.GetNode<Button>("Root/Buttons/EditChart").EmitSignal(BaseButton.SignalName.Pressed);
        await Frames(4);

        if (!Editor.Active)
        {
            GD.Print("EDITFIXTEST editor did not open");
            return;
        }

        Chart chart = Music.Chart!;
        string? chartPath = Music.ChartPath;
        string? backup = chartPath != null && System.IO.File.Exists(chartPath)
            ? System.IO.File.ReadAllText(chartPath)
            : null;
        int originalBlocks = chart.Blocks.Count;
        int lanesAtOpen = Editor.VisibleBlockLanesForTest;

        // 0. The editor preview shows the boss moving with the chart clock, and
        // boss cues can be added from the panel and dragged with the playfield gizmo.
        await Frames(4);
        Enemy? cond = ConductorForTest;
        bool bossSpawned = cond != null && cond.Alive;
        Editor.SeekForTest(10f);
        await Frames(4);
        Cx bossA = cond != null ? cond.Pos : Cx.Zero;
        Editor.SeekForTest(10.7f);
        await Frames(4);
        Cx bossB = cond != null ? cond.Pos : Cx.Zero;
        bool bossPreview = bossSpawned && (bossB - bossA).Abs > 1.0
                           && (bossB - BossTrack.Evaluate(chart.BossCues, 10.7)).Abs < 2.0;

        Editor.SeekForTest(200f);
        await Frames(3);
        int bossCuesBefore = chart.BossCues.Count;
        Editor.PressForTest("BossButton");
        await Frames(2);
        OptionButton spritePick = Editor.GetNode<OptionButton>("BossPanel/BossSpritePick");
        spritePick.Select(3);
        spritePick.EmitSignal(OptionButton.SignalName.ItemSelected, 3L);
        await Frames(2);
        bool bossSpriteSet = chart.BossSprite == "kurumi"
                             && BossSprites.Resolve(chart.BossSprite, "unrelated") == BossStyle.Kurumi
                             && BossSprites.Resolve(string.Empty, "unrelated") == BossSprites.ForSong("unrelated");
        LineEdit spritePath = Editor.GetNode<LineEdit>("BossPanel/BossSpritePath");
        SpinBox spriteFps = Editor.GetNode<SpinBox>("BossPanel/BossSpriteFps");
        SpinBox spriteScale = Editor.GetNode<SpinBox>("BossPanel/BossSpriteScale");
        spritePath.Text = "user://edit_boss_1.png, user://edit_boss_2.png";
        spritePath.EmitSignal(LineEdit.SignalName.TextSubmitted, spritePath.Text);
        await Frames(2);
        spriteFps.Value = 8.0;
        spriteScale.Value = 1.5;
        await Frames(2);
        bool bossSpriteCustom = chart.BossSprite == "user://edit_boss_1.png, user://edit_boss_2.png"
                                && Math.Abs(chart.BossSpriteFps - 8f) < 0.001f
                                && Math.Abs(chart.BossSpriteScale - 1.5f) < 0.001f;
        Editor.GetNode<Button>("BossPanel/BossAddMove").EmitSignal(BaseButton.SignalName.Pressed);
        await Frames(3);
        BossCue? newCue = chart.BossCues.Find(c => c.Kind == BossCueKind.Move
                                                   && c.Block.Length == 0
                                                   && Math.Abs(c.Time - 200f) < 0.05f);
        bool bossCueAdded = chart.BossCues.Count == bossCuesBefore + 1 && newCue != null;
        bool bossTimeSpin = false;
        bool bossTimeDrag = false;
        bool bossGizmo = false;

        if (newCue != null)
        {
            SpinBox bossTime = Editor.GetNode<SpinBox>("BossPanel/BossTime");
            bossTime.Value = 201.25;
            await Frames(2);
            bossTimeSpin = Math.Abs(newCue.Time - 201.25f) < 0.02f;

            Drag(Editor.BossLanePointForTest(newCue.Time), Editor.BossLanePointForTest(203.75f));
            await Frames(3);
            bossTimeDrag = Math.Abs(newCue.Time - 203.75f) < 0.15f;

            Vector2 fromPoint = Editor.BossGizmoPointForTest(newCue);
            var targetPoint = new Vector2(18f + 60f, 12f + 112f);
            Drag(fromPoint, targetPoint);
            await Frames(3);
            bossGizmo = Math.Abs(newCue.X - 0.25f) < 0.02f && Math.Abs(newCue.Y - 0.4f) < 0.02f;
        }

        Editor.GetNode<Button>("BossPanel/BossDelete").EmitSignal(BaseButton.SignalName.Pressed);
        await Frames(2);
        bool bossCueDeleted = chart.BossCues.Count == bossCuesBefore;
        Editor.GetNode<Button>("BossPanel/BossCloseButton").EmitSignal(BaseButton.SignalName.Pressed);
        await Frames(1);

        // 1. Add block: exact start at the play head, and lane 7 is usable.
        Editor.SeekForTest(12.345f);
        await Frames(3);
        Editor.PressForTest("AddBlock");
        await Frames(3);
        bool added = chart.Blocks.Count == originalBlocks + 1;
        ChartBlock addedBlock = chart.Blocks[^1];
        bool exactStart = added && Math.Abs(addedBlock.Start - 12.345f) < 0.002f;
        int startLane = addedBlock.Lane;
        int lanesAfterAdd = Editor.VisibleBlockLanesForTest;
        float addedMid = (addedBlock.Start + addedBlock.End) * 0.5f;
        Drag(Editor.BlockPointForTest(startLane, addedMid), Editor.BlockPointForTest(7, addedMid));
        await Frames(3);
        bool laneSeven = addedBlock.Lane == 7;
        int lanesWhileHigh = Editor.VisibleBlockLanesForTest;
        Editor.PressForTest("DeleteButton");
        await Frames(4);
        bool deletedAdded = chart.Blocks.Count == originalBlocks;
        int lanesAfterDelete = Editor.VisibleBlockLanesForTest;
        bool laneExpandOk = lanesAtOpen >= 4 && lanesAtOpen <= 12
                            && lanesWhileHigh == Math.Min(12, Math.Max(8, lanesAtOpen))
                            && lanesAfterDelete == lanesAtOpen
                            && lanesAfterAdd >= 4 && lanesAfterAdd <= 12;

        // 2. Shift-clicking a second block keeps the first one selected.
        var blockA = new ChartBlock { Start = 265f, End = 267f, Pattern = "riff", Lane = 5, Id = "tmpA" };
        var blockB = new ChartBlock { Start = 268f, End = 270f, Pattern = "riff", Lane = 6, Id = "tmpB" };
        chart.Blocks.Add(blockA);
        chart.Blocks.Add(blockB);
        int idxA = chart.Blocks.Count - 2;
        int idxB = chart.Blocks.Count - 1;
        Editor.SeekForTest(266f);
        await Frames(3);
        Click(Editor.BlockPointForTest(5, 266f));
        await Frames(3);
        bool selectedA = Editor.SelectedBlockIndexForTest == idxA;
        ShiftClick(Editor.BlockPointForTest(6, 269f));
        await Frames(3);
        bool shiftKeeps = Editor.IsBlockHighlightedForTest(idxA) && Editor.IsBlockHighlightedForTest(idxB)
                          && Editor.PickedBlockCountForTest >= 2;
        ShiftClick(Editor.BlockPointForTest(6, 269f));
        await Frames(3);
        bool shiftToggleOff = Editor.IsBlockHighlightedForTest(idxA) && !Editor.IsBlockHighlightedForTest(idxB);
        chart.Blocks.Remove(blockA);
        chart.Blocks.Remove(blockB);
        Editor.SelectBlockForTest(-1);

        // 3. Resizing near a later overlapping block resizes the selected one.
        var under = new ChartBlock { Start = 280f, End = 284f, Pattern = "riff", Lane = 4, Id = "tmpU" };
        var over = new ChartBlock { Start = 280.05f, End = 284f, Pattern = "riff", Lane = 4, Id = "tmpO" };
        chart.Blocks.Add(under);
        chart.Blocks.Add(over);
        int idxUnder = chart.Blocks.Count - 2;
        Editor.SeekForTest(282f);
        await Frames(3);
        Editor.SelectBlockForTest(idxUnder);
        await Frames(2);
        float underStart = under.Start;
        float overStart = over.Start;
        Vector2 edge = Editor.BlockPointForTest(4, under.Start);
        Drag(edge, edge + new Vector2(20f, 0f));
        await Frames(3);
        bool priority = Math.Abs(over.Start - overStart) < 0.001f && under.Start > underStart + 0.05f;

        // 3b. Box selection: drag on empty note-lane space selects notes inside the
        // box; drag on empty block-lane space selects blocks it overlaps.
        Editor.SeekForTest(282f);
        await Frames(3);
        var boxNoteA = new ChartNote
        {
            Time = 280.5f, Kind = NoteKind.Stream, Count = 1, Speed = 2f, Proto = "rice", Block = "",
        };
        var boxNoteB = new ChartNote
        {
            Time = 281.5f, Kind = NoteKind.Stream, Count = 1, Speed = 2f, Proto = "ball", Block = "",
        };
        chart.Notes.Add(boxNoteA);
        chart.Notes.Add(boxNoteB);
        chart.Sort();
        await Frames(2);
        float boxStart = -1f;

        for (float candidate = 278.0f; candidate < 279.9f; candidate += 0.05f)
        {
            int nearIndex = chart.NoteIndexAfter(candidate - 0.2f);
            bool blockedNote = false;

            while (nearIndex < chart.Notes.Count && chart.Notes[nearIndex].Time <= candidate + 0.2f)
            {
                if (chart.Notes[nearIndex].Block.Length == 0
                    && Math.Abs(chart.Notes[nearIndex].Time - candidate) < 0.14f)
                {
                    blockedNote = true;
                    break;
                }

                nearIndex++;
            }

            if (!blockedNote)
            {
                boxStart = candidate;
                break;
            }
        }

        bool noteBoxOk = false;

        if (boxStart > 0f)
        {
            Drag(Editor.NoteLanePointForTest(boxStart), Editor.NoteLanePointForTest(281.9f));
            await Frames(2);
            int boxNoteIndexA = chart.Notes.IndexOf(boxNoteA);
            int boxNoteIndexB = chart.Notes.IndexOf(boxNoteB);
            noteBoxOk = Editor.PickedNoteCountForTest >= 2
                        && Editor.IsNoteHighlightedForTest(boxNoteIndexA)
                        && Editor.IsNoteHighlightedForTest(boxNoteIndexB)
                        && Editor.PickedBlockCountForTest == 0;
        }

        var boxBlock = new ChartBlock { Start = 280.4f, End = 281.4f, Pattern = "riff", Lane = 3, Id = "tmpBox" };
        chart.Blocks.Add(boxBlock);
        await Frames(2);
        Vector2 timelineOrigin = Editor.TimelinePointForTest(0f, 0f);
        float blockLaneY = Editor.BlockPointForTest(3, boxBlock.Start).Y;
        float boxBlockStartX = Editor.BlockPointForTest(3, boxBlock.Start).X - timelineOrigin.X;
        float boxBlockEndX = Editor.BlockPointForTest(3, boxBlock.End).X - timelineOrigin.X;
        float blockDragStartX = -1f;
        float blockDragEndX = boxBlockEndX + 6f;

        for (float x = boxBlockStartX - 10f; x > 4f; x -= 4f)
        {
            if (!Editor.BlockHitAtLocalForTest(3, x))
            {
                blockDragStartX = x;
                break;
            }
        }

        bool blockBoxOk = false;

        if (blockDragStartX < 0f)
        {
            blockDragStartX = boxBlockEndX + 10f;
            blockDragEndX = boxBlockStartX - 6f;

            for (float x = blockDragStartX; x < 500f; x += 4f)
            {
                if (!Editor.BlockHitAtLocalForTest(3, x))
                {
                    blockDragStartX = x;
                    break;
                }
            }
        }

        if (blockDragStartX > 0f)
        {
            Drag(Editor.TimelinePointForTest(blockDragStartX, blockLaneY - timelineOrigin.Y),
                Editor.TimelinePointForTest(blockDragEndX, blockLaneY - timelineOrigin.Y));
            await Frames(2);
            int boxBlockIndex = chart.Blocks.IndexOf(boxBlock);
            blockBoxOk = Editor.PickedBlockCountForTest >= 1
                         && Editor.IsBlockHighlightedForTest(boxBlockIndex)
                         && Editor.PickedNoteCountForTest == 0;
        }

        Editor.SelectBlockForTest(-1);
        chart.Notes.Remove(boxNoteA);
        chart.Notes.Remove(boxNoteB);
        chart.Blocks.Remove(boxBlock);
        chart.Sort();
        Editor.SeekForTest(282f);
        await Frames(2);
        bool boxSelectOk = noteBoxOk && blockBoxOk;

        // 4. Adding a library pattern copies it (with chosen colours) into the chart
        // as an independent pattern definition + block. The library panel has a
        // searchable visible list instead of a cramped dropdown.
        Editor.PressForTest("LibraryButton");
        await Frames(2);
        Editor.SetLibrarySearchForTest("full_width");
        await Frames(2);
        bool libSearchOk = Editor.LibraryVisibleCountForTest >= 1
                           && Editor.LibrarySelectedNameForTest.Contains("full_width", StringComparison.OrdinalIgnoreCase);
        Editor.SetLibrarySearchForTest("no_such_pattern_zz");
        await Frames(2);
        bool libFilterEmptyOk = Editor.LibraryVisibleCountForTest == 0;
        Editor.SetLibrarySearchForTest("");
        await Frames(2);
        bool libListOk = Editor.LibraryVisibleCountForTest == Editor.LibraryCountForTest
                         && Editor.LibraryCountForTest >= 1;
        Editor.GetNode<Button>("LibraryPanel/LibCloseButton").EmitSignal(BaseButton.SignalName.Pressed);
        await Frames(1);

        int libPatternsBefore = chart.Patterns.Count;
        int libBlocksBefore = chart.Blocks.Count;
        int libNotesBefore = chart.Notes.Count;
        bool libAdded = Editor.AddLibraryPatternForTest("full_width_slow_rain",
            new Color("#ff0000"), new Color("#00ff00"), new Color("#0000ff"));
        await Frames(3);
        ChartScript.Pattern? libPattern = chart.Patterns.Find(p =>
            p.Name.StartsWith("full_width_slow_rain", StringComparison.OrdinalIgnoreCase));
        bool libOk = libAdded && chart.Patterns.Count == libPatternsBefore + 1
                     && chart.Blocks.Count == libBlocksBefore + 1
                     && libPattern != null && libPattern.IsModern
                     && libPattern.Lines.Exists(l => l.Contains("#ff0000", StringComparison.OrdinalIgnoreCase))
                     && !libPattern.Lines.Exists(l => l.Contains("{color", StringComparison.Ordinal))
                     && chart.Notes.Count > libNotesBefore;

        // A second copy gets its own name and colours, and both survive a save/load
        // round trip as ordinary chart patterns (independent of the library).
        bool libAdded2 = Editor.AddLibraryPatternForTest("full_width_slow_rain",
            new Color("#00ffff"), new Color("#ffff00"), new Color("#ff00ff"));
        await Frames(3);
        ChartScript.Pattern? libPattern2 = chart.Patterns.Find(p =>
            p.Name.StartsWith("full_width_slow_rain", StringComparison.OrdinalIgnoreCase) && p != libPattern);
        bool libIndependent = libAdded2 && libPattern2 != null && libPattern2.Name != libPattern?.Name
                              && libPattern != null
                              && libPattern.Lines.Exists(l => l.Contains("#ff0000", StringComparison.OrdinalIgnoreCase))
                              && !libPattern.Lines.Exists(l => l.Contains("#00ffff", StringComparison.OrdinalIgnoreCase))
                              && libPattern2.Lines.Exists(l => l.Contains("#00ffff", StringComparison.OrdinalIgnoreCase));
        var reloaded = new Chart { Name = chart.Name };
        ChartText.Parse(ChartText.Write(chart), reloaded);
        bool libRoundtrip = reloaded.Patterns.Exists(p => p.Name == libPattern?.Name && p.IsModern
                                                           && p.Lines.Exists(l => l.Contains("#ff0000", StringComparison.OrdinalIgnoreCase)))
                            && reloaded.Blocks.Exists(b => b.Pattern == libPattern?.Name);
        GD.Print($"EDITFIXTEST add={added} exactStart={exactStart} lane7={laneSeven} deleted={deletedAdded} " +
                 $"lanes={lanesAtOpen}->{lanesAfterAdd}->{lanesWhileHigh}->{lanesAfterDelete} laneOk={laneExpandOk} " +
                 $"bossPreview={bossPreview} bossCue={bossCueAdded} bossTimeSpin={bossTimeSpin} bossTimeDrag={bossTimeDrag} bossGizmo={bossGizmo} bossDel={bossCueDeleted} " +
                 $"bossSprite={bossSpriteSet} bossSpriteCustom={bossSpriteCustom} " +
                 $"selectedA={selectedA} shiftKeeps={shiftKeeps} shiftToggleOff={shiftToggleOff} " +
                 $"priority={priority} under={underStart:0.000}->{under.Start:0.000} over={overStart:0.000}->{over.Start:0.000} " +
                 $"box={boxSelectOk}({noteBoxOk}/{blockBoxOk}) " +
                 $"libAdd={libOk} libIndependent={libIndependent} libRoundtrip={libRoundtrip} " +
                 $"libUi={libSearchOk && libFilterEmptyOk && libListOk}");

        Editor.Close();
        await Frames(2);

        if (backup != null && chartPath != null)
        {
            System.IO.File.WriteAllText(chartPath, backup);
            Music.ReloadChart();
        }

        GD.Print("EDITFIXTEST done");
    }

    /// <summary>
    /// Scripted hit-delay check (<c>SOB_DEATHBOMBTEST=1</c>): every hit starts a 0.15 s
    /// countdown before resolving; bombing during it cancels the hit (no life lost,
    /// no penalty), while waiting it out costs a life and respawns - or dies at 0 lives.
    /// </summary>
    private async void RunDeathBombTest()
    {
        for (int i = 0; i < 3600 && (Music.IsLoading || !Music.HasChart); i++)
        {
            await Frames(1);
        }

        await Frames(10);
        Bullets.ClearAll();
        Lasers.Clear();
        Enemies.Clear();

        // Non-lethal hit cancelled by a bomb: no life lost, no hit counter/penalty.
        int livesBefore = Player.Lives;
        int bombsBefore = Player.Bombs;
        int hitsBefore = HitsTaken;
        Player.InvulnerableUntil = 0;
        Player.Hit();
        await Frames(4);
        bool pending = Player.HitPending && !Player.GameOver && Player.IsAlive && Player.Lives == livesBefore;
        InjectKey(Key.X);
        await Frames(4);
        bool saved = !Player.HitPending && !Player.GameOver && Player.IsAlive
                     && Player.Lives == livesBefore && Player.Bombs == bombsBefore - 1
                     && HitsTaken == hitsBefore;
        GD.Print($"DEATHBOMBTEST saved: pending={pending} saved={saved} " +
                 $"lives={Player.Lives} bombs {bombsBefore}->{Player.Bombs} hits={HitsTaken - hitsBefore}");

        // Non-lethal hit with no bomb: resolves after the delay, loses one life.
        Bullets.ClearAll();
        Player.InvulnerableUntil = 0;
        int livesNow = Player.Lives;
        Player.Hit();
        await Frames(4);
        bool pending2 = Player.HitPending && !Player.GameOver && Player.Lives == livesNow;
        await Frames(12);
        bool resolved = !Player.HitPending && Player.IsAlive && !Player.GameOver
                        && Player.Lives == livesNow - 1
                        && Player.Bombs == Constants.PlayerStartBombs;
        int bombsAfterResolve = Player.Bombs;
        InjectKey(Key.X);
        await Frames(2);
        bool bombBlocked = Player.Bombs == bombsAfterResolve;
        await Frames(30);
        InjectKey(Key.X);
        await Frames(2);
        bool bombUnlocked = Player.Bombs == bombsAfterResolve - 1;
        GD.Print($"DEATHBOMBTEST resolve: pending={pending2} resolved={resolved} " +
                 $"lives {livesNow}->{Player.Lives} bombs={Player.Bombs} " +
                 $"locked={bombBlocked} unlockedAfter={bombUnlocked}");

        // Lethal hit at 0 lives: pending for the delay, then game over + death screen.
        Enemy scoreTarget = Enemies.Spawn(new Cx(240, 100), MoveParams.Linear(Cx.Zero), 100000, 20,
            EnemyStyle.BigFairy);
        DealDamage(scoreTarget, 1000);
        Player.InvulnerableUntil = 0;
        Player.Lives = 0;
        Bullets.ClearAll();
        Player.Hit();
        await Frames(4);
        bool stillPending = Player.HitPending && !Player.GameOver && Player.IsAlive && Player.Lives == 0;
        await Frames(12);
        bool died = Player.GameOver && !Player.IsAlive && !Player.HitPending && Player.Lives == 0;
        bool bombsReset = Player.Bombs == Constants.PlayerStartBombs;
        bool deathScreen = IsDeathScreenOpen;
        int scoreAtDeath = Score;
        double clockAtDeath = Music.Player.Clock;
        await Frames(8);
        bool pausedOnDeath = Music.Player.Clock == clockAtDeath && IsDeathScreenOpen;
        CaptureNamed("death_screen");

        // Enter = continue: back to 3 lives, lose 50% of the score at death.
        InjectKey(Key.Enter);
        await Frames(4);
        int expectedPenalty = scoreAtDeath / 2;
        bool continued = !IsDeathScreenOpen && Player.IsAlive && !Player.GameOver
                         && Player.Lives == Constants.PlayerStartLives
                         && ContinueCount == 1 && ContinuePenaltyTotal == expectedPenalty
                         && Score == Math.Max(0, EarnedPoints - HitPenaltyTotal - ContinuePenaltyTotal)
                         && Score == scoreAtDeath - expectedPenalty;
        GD.Print($"DEATHBOMBTEST lethal: stillPending={stillPending} diedAfterDelay={died} " +
                 $"bombsReset={bombsReset} ({Player.Bombs}) deathScreen={deathScreen} " +
                 $"paused={pausedOnDeath} continuePenalty={expectedPenalty} continued={continued} " +
                 $"score {scoreAtDeath}->{Score}");
        GD.Print("DEATHBOMBTEST done");
    }

    /// <summary>
    /// Scripted hold-to-restart check (<c>SOB_RESTARTHOLDTEST=1</c>): holding R through a
    /// reset must not trigger another one until R is released and pressed again.
    /// </summary>
    private async void RunRestartHoldTest()
    {
        for (int i = 0; i < 3600 && (Music.IsLoading || !Music.HasChart); i++)
        {
            await Frames(1);
        }

        await Frames(20);
        int before = RestartCount;
        Input.ActionPress("restart");
        await Frames(180);
        bool singleWhileHeld = RestartCount == before + 1
                               && !Hud.GetNode<Control>("RestartHold").Visible;
        Input.ActionRelease("restart");
        await Frames(4);
        Input.ActionPress("restart");
        await Frames(70);
        Input.ActionRelease("restart");
        await Frames(4);
        bool secondPress = RestartCount == before + 2;

        GD.Print($"RESTARTHOLDTEST before={before} afterHold={singleWhileHeld} " +
                 $"afterSecondPress={secondPress} count={RestartCount}");
        GD.Print("RESTARTHOLDTEST done");
    }

    /// <summary>
    /// Scripted loading-screen check (<c>SOB_LOADINGTEST=1</c>): the overlay is up while
    /// decoding/analysis runs, the player cannot move, and once ready the overlay hides
    /// and the song name is shown as the banner. Also checks a mid-run song switch.
    /// </summary>
    private async void RunLoadingTest()
    {
        bool startedLoading = Music.IsLoading;
        bool shown = Loading.Visible;
        string loadingSong = Loading.Visible ? Loading.GetNode<Label>("SongName").Text : string.Empty;
        double posBefore = Player.Pos.X;
        Input.ActionPress("move_right");
        await Frames(10);
        bool frozenWhileLoading = Music.IsLoading && Loading.Visible && Player.Frozen && !Player.Visible
                                  && Math.Abs(Player.Pos.X - posBefore) < 0.01;
        string statusMid = Loading.GetNode<Label>("Status").Text;
        float progressMid = Music.IsLoading ? Music.LoadProgress : 1f;

        for (int i = 0; i < 6000 && (Music.IsLoading || _loadingActive || Loading.Visible); i++)
        {
            await Frames(1);
        }

        await Frames(2);
        Input.ActionRelease("move_right");

        Label banner = Hud.GetNode<Label>("Banner");
        string song = Music.SongName;
        bool readyOk = !Loading.Visible && !Music.IsLoading && !Player.Frozen && Player.Visible
                       && banner.Visible && banner.Text == song.ToUpperInvariant();

        double xBefore = Player.Pos.X;
        Input.ActionPress("move_right");
        await Frames(10);
        Input.ActionRelease("move_right");
        bool movedAfter = Player.Pos.X > xBefore + 0.5;

        bool switchLoading = false;
        bool switchReady = false;
        string switchedSong = "";

        if (Music.Songs.Count > 1)
        {
            Music.Next();
            await Frames(4);
            switchLoading = Music.IsLoading && Loading.Visible && Player.Frozen && !Player.Visible;

            for (int i = 0; i < 6000 && (Music.IsLoading || _loadingActive || Loading.Visible); i++)
            {
                await Frames(1);
            }

            await Frames(2);
            switchedSong = Music.SongName;
            switchReady = !Loading.Visible && !Music.IsLoading && !Player.Frozen && Player.Visible
                          && banner.Visible && banner.Text == switchedSong.ToUpperInvariant();
        }

        GD.Print($"LOADINGTEST started={startedLoading} shown={shown} song='{loadingSong}' " +
                 $"frozen={frozenWhileLoading} status='{statusMid}' progress={progressMid:0.00} " +
                 $"ready={readyOk} moved={movedAfter} switchLoading={switchLoading} " +
                 $"switchReady={switchReady} switched='{switchedSong}'");
        GD.Print("LOADINGTEST done");
    }

    /// <summary>
    /// Scripted live-reload check (<c>SOB_RELOADTEST=1</c>): writes to the chart file
    /// while the editor is open, as an external editor would, and verifies the preview
    /// picks it up without losing the play head or the paused/playing state.
    /// </summary>
    private async void RunReloadTest()
    {
        for (int i = 0; i < 900 && !Music.HasChart; i++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }

        if (!Music.HasChart || Music.ChartPath == null)
        {
            GD.Print("RELOADTEST no saved chart to watch");
            return;
        }

        Pause.Open();
        await Frames(2);
        Pause.GetNode<Button>("Root/Buttons/EditChart").EmitSignal(BaseButton.SignalName.Pressed);
        await Frames(4);

        Chart chart = Music.Chart!;
        string chartPath = Music.ChartPath!;
        string? backup = System.IO.File.Exists(chartPath)
            ? System.IO.File.ReadAllText(chartPath)
            : null;

        if (backup == null)
        {
            GD.Print("RELOADTEST no chart file");
            return;
        }

        int originalNotes = chart.Notes.Count;
        Editor.SeekForTest(10f);
        await Frames(3);

        string extraNote = "\nnote at=12.345 form=stream from=boss aim=player count=1 speed=2.5 " +
                           "color=#ff0000 sprite=rice\n";
        System.IO.File.WriteAllText(chartPath, backup + extraNote);
        await Frames(40);
        bool pausedReload = Music.Chart!.Notes.Count == originalNotes + 1
                            && Music.Chart!.Notes.Exists(n => Math.Abs(n.Time - 12.345f) < 0.001f)
                            && MathF.Abs(Editor.ChartClockForTest - 10f) < 0.15f
                            && Editor.PausedForTest
                            && Editor.SelectedIndex == -1;
        GD.Print($"RELOADTEST paused: notes {originalNotes}->{Music.Chart!.Notes.Count} " +
                 $"clock={Editor.ChartClockForTest:0.000} paused={Editor.PausedForTest} ok={pausedReload}");

        // Restoring the file externally must also reload, back to the old chart.
        System.IO.File.WriteAllText(chartPath, backup);
        await Frames(40);
        bool restored = Music.Chart!.Notes.Count == originalNotes
                        && MathF.Abs(Editor.ChartClockForTest - 10f) < 0.15f
                        && Editor.PausedForTest;
        GD.Print($"RELOADTEST restore: notes={Music.Chart!.Notes.Count} " +
                 $"clock={Editor.ChartClockForTest:0.000} ok={restored}");

        // While playing, an external edit keeps the audio and the preview running.
        Editor.TogglePlayForTest();
        await Frames(12);
        float clockBefore = Editor.ChartClockForTest;
        int playingNotes = Music.Chart!.Notes.Count;
        System.IO.File.WriteAllText(chartPath, backup + extraNote +
            "\nnote at=12.500 form=stream from=boss aim=player count=1 speed=2.5 " +
            "color=#00ff00 sprite=rice\n");
        await Frames(40);
        float clockAfter = Editor.ChartClockForTest;
        bool playingReload = Music.Chart!.Notes.Count == playingNotes + 2
                             && !Editor.PausedForTest
                             && clockAfter > clockBefore + 0.1f;
        GD.Print($"RELOADTEST playing: notes {playingNotes}->{Music.Chart!.Notes.Count} " +
                 $"clock {clockBefore:0.000}->{clockAfter:0.000} " +
                 $"paused={Editor.PausedForTest} ok={playingReload}");

        Editor.TogglePlayForTest();
        await Frames(2);
        Editor.Close();
        await Frames(2);

        System.IO.File.WriteAllText(chartPath, backup);
        Music.ReloadChart();
        GD.Print("RELOADTEST restored the original chart file");
        GD.Print($"RELOADTEST done paused={pausedReload} restore={restored} playing={playingReload}");
    }

    /// <summary>
    /// Scripted check of the C#-like pattern language (<c>SOB_PATTERNTEST=1</c>):
    /// start/default/drum labels, concurrent sleeps, variables, if/else, for, while,
    /// semicolons, colours, sizes and pattern-level defaults.
    /// </summary>
    private async void RunPatternTest()
    {
        await Frames(2);

        var chart = new Chart { Name = "pattern_test", Bpm = 120f };
        chart.Drums.Add((0.2f, "K"));
        chart.Drums.Add((0.35f, "S"));
        chart.Drums.Add((0.5f, "K"));

        var spec = new ChartScript.Pattern { Name = "spec" };
        spec.Lines.AddRange(new[]
        {
            "start:",
            "a = 69;", "b = 169;", "",
            "default:",
            "shot(boss, 0+a, color=red)",
            "shot(boss, 90+a, color=black)",
            "a += 7.7;",
            "sleep 0.3;",
            "default2:",
            "shot_aimed(boss, player)",
            "sleep 0.1",
            "kick:",
            "b += 37;",
            "shot(boss, 0+b, size=small)",
            "shot(boss, 45+b, size=small)",
        });
        chart.Patterns.Add(spec);
        var b1 = new ChartBlock { Start = 0f, End = 1f, Pattern = "spec", Id = "b0" };
        chart.Blocks.Add(b1);
        bool modernDetected = spec.IsScript && spec.IsModern;
        ChartScript.CompileBlock(chart, b1);
        List<ChartNote> n1 = chart.Notes.FindAll(n => n.Block == "b0");
        int defaultShots = n1.FindAll(n => !n.AimPlayer && n.Proto == "ball").Count;
        int aimedShots = n1.FindAll(n => n.AimPlayer && n.Proto == "ball").Count;
        int kickShots = n1.FindAll(n => n.Proto == "rice").Count;
        ChartNote first = n1.Find(n => !n.AimPlayer && n.Proto == "ball" && Math.Abs(n.Time) < 0.001f)!;
        ChartNote second = n1.Find(n => !n.AimPlayer && n.Proto == "ball"
                                         && Math.Abs(n.Time) < 0.001f && n != first)!;
        float wantFirst = MathF.PI * 0.5f + 69f * MathF.PI / 180f;
        float wantSecond = MathF.PI * 0.5f + 159f * MathF.PI / 180f;
        bool angleOk = MathF.Abs(first.Angle - wantFirst) < 0.001f
                       && MathF.Abs(second.Angle - wantSecond) < 0.001f
                       && MathF.Abs(first.Spread) < 0.001f
                       && MathF.Abs(second.Spread) < 0.001f;
        bool colorOk = first.ColorValue.R > 0.85f && first.ColorValue.G < 0.4f
                       && second.ColorValue.R < 0.35f;
        ChartNote? kickFirst = n1.Find(n => n.Proto == "rice" && Math.Abs(n.Time - 0.2f) < 0.001f);
        ChartNote? kickSecond = n1.Find(n => n.Proto == "rice" && Math.Abs(n.Time - 0.5f) < 0.001f
                                              && MathF.Abs(n.Angle - (MathF.PI * 0.5f + 206f * MathF.PI / 180f)) > 0.001f);
        bool drumsOk = kickFirst != null
                       && MathF.Abs(kickFirst.Angle - (MathF.PI * 0.5f + 206f * MathF.PI / 180f)) < 0.001f
                       && kickSecond != null
                       && MathF.Abs(kickSecond.Angle - (MathF.PI * 0.5f + 243f * MathF.PI / 180f)) < 0.001f
                       && n1.Find(n => n.Proto == "rice" && Math.Abs(n.Time - 0.35f) < 0.001f) == null;
        float lastDefault = 0f;

        foreach (ChartNote candidate in n1)
        {
            if (!candidate.AimPlayer && candidate.Proto == "ball")
            {
                lastDefault = MathF.Max(lastDefault, candidate.Time);
            }
        }

        // Control flow: for/if/else/while, continue, semicolons, inherited colours.
        var flow = new ChartScript.Pattern { Name = "flow" };
        flow.Lines.AddRange(new[]
        {
            "start:",
            "n = 0",
            "for (i = 0; i < 5; i++) {",
            "  if (i == 2) { continue }",
            "  n += i",
            "}",
            "if (n == 8) { color = teal } else { color = red }",
            "shot(boss, 0)",
            "for (j = 0; j < 2; j++) { shot(boss, 0); shot(boss, 180) }",
            "default:",
            "c = 0",
            "while (c < 3) { shot(boss, 270, size=small); c += 1 }",
            "if (n < 9) { n += 1; color = violet } else { color = white }",
            "sleep 0.25",
        });
        chart.Patterns.Add(flow);
        var b2 = new ChartBlock { Start = 2f, End = 2.6f, Pattern = "flow", Id = "b1" };
        chart.Blocks.Add(b2);
        ChartScript.CompileBlock(chart, b2);
        List<ChartNote> n2 = chart.Notes.FindAll(n => n.Block == "b1");
        List<ChartNote> startNotes = n2.FindAll(n => Math.Abs(n.Time - 2f) < 0.001f && n.Proto == "ball");
        List<ChartNote> loopNotes = n2.FindAll(n => n.Proto == "rice");
        ChartNote? violet = loopNotes.Find(n => Math.Abs(n.Time - 2.25f) < 0.001f);
        ChartNote? white = loopNotes.Find(n => Math.Abs(n.Time - 2.5f) < 0.001f);
        bool controlFlow = n2.Count == 14 && startNotes.Count == 5
                           && startNotes.TrueForAll(n => MathF.Abs(n.ColorValue.G - 0.94f) < 0.05f)
                           && loopNotes.Count == 9
                           && violet != null && violet.ColorValue.B > 0.9f && violet.ColorValue.R > 0.5f
                           && white != null && white.ColorValue.R > 0.95f && white.ColorValue.G > 0.95f
                           && MathF.Abs(MathF.Cos(loopNotes[0].Angle) - 1f) < 0.001f
                           && MathF.Abs(MathF.Sin(loopNotes[0].Angle)) < 0.001f;

        // No labels: the statements are the default loop.
        var implicitDefault = new ChartScript.Pattern { Name = "implicit" };
        implicitDefault.Lines.AddRange(new[]
        {
            "shot(boss, 0, color=green)",
            "sleep 0.4",
        });
        chart.Patterns.Add(implicitDefault);
        var b3 = new ChartBlock { Start = 3f, End = 4f, Pattern = "implicit", Id = "b2" };
        chart.Blocks.Add(b3);
        ChartScript.CompileBlock(chart, b3);
        List<ChartNote> n3 = chart.Notes.FindAll(n => n.Block == "b2");
        bool implicitOk = n3.Count == 3;

        // Pattern header default colour: shot() inherits it when color= is omitted.
        var inherited = new ChartScript.Pattern { Name = "inherited" };
        inherited.Fields["color"] = "blue";
        inherited.Lines.AddRange(new[]
        {
            "default:",
            "shot(boss, 0)",
            "sleep 0.5",
        });
        chart.Patterns.Add(inherited);
        var b4 = new ChartBlock { Start = 5f, End = 6f, Pattern = "inherited", Id = "b3" };
        chart.Blocks.Add(b4);
        ChartScript.CompileBlock(chart, b4);
        List<ChartNote> n4 = chart.Notes.FindAll(n => n.Block == "b3");
        bool inheritedOk = n4.Count == 3
                           && n4.TrueForAll(n => MathF.Abs(n.ColorValue.G - 0.61f) < 0.05f
                                                 && MathF.Abs(n.ColorValue.B - 1f) < 0.05f);

        // Vector sources: shot({random_x(0,100), 0}, 0) is a shot from a random x at
        // the top of the screen; a vector variable can be reused too.
        var vector = new ChartScript.Pattern { Name = "vector" };
        vector.Lines.AddRange(new[]
        {
            "start:",
            "  p = {50, 25}",
            "  shot(p, 90)",
            "default:",
            "  shot({random_x(0, 100), 0}, 0, speed=random(1, 2))",
            "  sleep 0.2",
        });
        chart.Patterns.Add(vector);
        var b5 = new ChartBlock { Start = 7f, End = 8f, Pattern = "vector", Id = "b4" };
        chart.Blocks.Add(b5);
        ChartScript.CompileBlock(chart, b5);
        List<ChartNote> n5 = chart.Notes.FindAll(n => n.Block == "b4");
        List<ChartNote> rainNotes = n5.FindAll(n => Math.Abs(n.Y) < 0.0001f);
        float minX = 2f;
        float maxX = -1f;
        float minSpeed = 99f;
        float maxSpeed = -1f;

        foreach (ChartNote rn in rainNotes)
        {
            minX = MathF.Min(minX, rn.X);
            maxX = MathF.Max(maxX, rn.X);
            minSpeed = MathF.Min(minSpeed, rn.Speed);
            maxSpeed = MathF.Max(maxSpeed, rn.Speed);
        }

        bool vectorOk = n5.Count == 7
                        && rainNotes.Count == 6
                        && rainNotes.TrueForAll(rn => !rn.FromBoss && rn.X >= 0f && rn.X <= 1f
                                                      && MathF.Abs(MathF.Sin(rn.Angle) - 1f) < 0.001f)
                        && maxX - minX > 0.05f && maxSpeed - minSpeed > 0.05f
                        && n5.Exists(n => MathF.Abs(n.X - 0.5f) < 0.001f && MathF.Abs(n.Y - 0.25f) < 0.001f
                                          && MathF.Abs(MathF.Cos(n.Angle) + 1f) < 0.001f);

        // Random `speed=` on a multi-bullet shot is rolled per bullet, and bullet
        // counts are no longer capped at 96/128 during compilation or playback.
        var perBullet = new ChartScript.Pattern { Name = "per_bullet_speed" };
        perBullet.Lines.AddRange(new[]
        {
            "start:",
            "  shot(boss, 0, form=ring, count=160, speed=rand(1.5, 2.3), sprite=plainball, color=#f18585)",
        });
        chart.Patterns.Add(perBullet);
        var bPerBullet = new ChartBlock { Start = 10f, End = 11f, Pattern = "per_bullet_speed", Id = "bPerBullet" };
        chart.Blocks.Add(bPerBullet);
        ChartScript.CompileBlock(chart, bPerBullet);
        List<ChartNote> nPerBullet = chart.Notes.FindAll(n => n.Block == "bPerBullet");
        ChartNote? ringNote = nPerBullet.Count == 1 ? nPerBullet[0] : null;
        bool perBulletSpeedOk = ringNote != null
                                 && ringNote.Count == 160
                                 && ringNote.SpeedVariants != null
                                 && ringNote.SpeedVariants.Count == 160
                                 && ringNote.SpeedVariants.TrueForAll(s => s >= 1.5f && s <= 2.3f)
                                 && ringNote.SpeedVariants.Exists(s => MathF.Abs(s - ringNote.SpeedVariants[0]) > 0.001f)
                                 && ringNote.Speed == ringNote.SpeedVariants[0];

        // randi(min, maxExclusive) returns deterministic per-bullet integers.
        var randiPattern = new ChartScript.Pattern { Name = "randi_test" };
        randiPattern.Lines.AddRange(new[]
        {
            "start:",
            "  shot(boss, 0, form=ring, count=64, speed=randi(1, 4), color=red)",
        });
        chart.Patterns.Add(randiPattern);
        var bRandi = new ChartBlock { Start = 10.5f, End = 11f, Pattern = "randi_test", Id = "bRandi" };
        chart.Blocks.Add(bRandi);
        ChartScript.CompileBlock(chart, bRandi);
        ChartNote? randiNote = chart.Notes.Find(n => n.Block == "bRandi");
        bool randiOk = randiNote != null && randiNote.SpeedVariants != null
                       && randiNote.SpeedVariants.Count == 64
                       && randiNote.SpeedVariants.TrueForAll(s =>
                           s >= 1f && s < 4f && MathF.Abs(s - MathF.Round(s)) < 0.0001f)
                       && randiNote.SpeedVariants.Exists(s => MathF.Abs(s - 1f) < 0.001f)
                       && randiNote.SpeedVariants.Exists(s => MathF.Abs(s - 2f) < 0.001f)
                       && randiNote.SpeedVariants.Exists(s => MathF.Abs(s - 3f) < 0.001f)
                       && !randiNote.SpeedVariants.Exists(s => MathF.Abs(s - 4f) < 0.001f);

        // Pixel offsets from the boss: boss + <5, -3>, vector variables and absolute
        // pixel vectors (<x, y> from the top-left of the 480x560 playfield).
        var offsets = new ChartScript.Pattern { Name = "offsets" };
        offsets.Lines.AddRange(new[]
        {
            "default:",
            "  shot(boss + <5, -3>, 0, color=red)",
            "  p = <10, 20>",
            "  shot(boss + p, 90, color=teal)",
            "  shot(<240, 0>, 0, speed=2)",
            "  shot(player + <10, -20>, 0, color=blue, cull_margin=170)",
            "  sleep 0.5",
        });
        chart.Patterns.Add(offsets);
        var b6 = new ChartBlock { Start = 9f, End = 9.2f, Pattern = "offsets", Id = "b5" };
        chart.Blocks.Add(b6);
        ChartScript.CompileBlock(chart, b6);
        List<ChartNote> n6 = chart.Notes.FindAll(n => n.Block == "b5");
        ChartNote? offA = n6.Find(n => n.FromBoss && MathF.Abs(n.BossOffsetX - 5f) < 0.001f
                                        && MathF.Abs(n.BossOffsetY + 3f) < 0.001f);
        ChartNote? offB = n6.Find(n => n.FromBoss && MathF.Abs(n.BossOffsetX - 10f) < 0.001f
                                        && MathF.Abs(n.BossOffsetY - 20f) < 0.001f);
        ChartNote? absPx = n6.Find(n => !n.FromBoss && MathF.Abs(n.X - 0.5f) < 0.001f
                                        && MathF.Abs(n.Y) < 0.001f);
        ChartNote? offP = n6.Find(n => n.FromPlayer && MathF.Abs(n.PlayerOffsetX - 10f) < 0.001f
                                        && MathF.Abs(n.PlayerOffsetY + 20f) < 0.001f
                                        && MathF.Abs(n.CullMargin - 170f) < 0.001f);
        var roundTripChart = new Chart { Name = "offset_roundtrip" };
        roundTripChart.Notes.Add(new ChartNote
        {
            Time = 1f, Kind = NoteKind.Stream, Count = 1, Speed = 2f, Proto = "rice",
            FromBoss = true, BossOffsetX = 5f, BossOffsetY = -3f,
        });
        roundTripChart.Notes.Add(new ChartNote
        {
            Time = 2f, Kind = NoteKind.Stream, Count = 1, Speed = 2f, Proto = "ball",
            FromPlayer = true, PlayerOffsetX = 62f, PlayerOffsetY = -18f, CullMargin = 170f,
        });
        Chart reparsedOffset = Chart.Parse(roundTripChart.Serialise(), "offset_roundtrip");
        bool offsetRoundTrip = reparsedOffset.Notes.Count == 2
                               && reparsedOffset.Notes[0].FromBoss
                               && MathF.Abs(reparsedOffset.Notes[0].BossOffsetX - 5f) < 0.001f
                               && MathF.Abs(reparsedOffset.Notes[0].BossOffsetY + 3f) < 0.001f
                               && reparsedOffset.Notes[1].FromPlayer
                               && MathF.Abs(reparsedOffset.Notes[1].PlayerOffsetX - 62f) < 0.001f
                               && MathF.Abs(reparsedOffset.Notes[1].PlayerOffsetY + 18f) < 0.001f
                               && MathF.Abs(reparsedOffset.Notes[1].CullMargin - 170f) < 0.001f;
        bool offsetsOk = n6.Count == 4 && offA != null && offB != null && absPx != null && offP != null
                         && MathF.Abs(MathF.Cos(offB.Angle) + 1f) < 0.001f && offsetRoundTrip;

        // `time` is seconds since the chart/song started (absolute chart time, not
        // relative to the block), and can be used inside `+=` expressions.
        var timed = new ChartScript.Pattern { Name = "timed" };
        timed.Lines.AddRange(new[]
        {
            "start:",
            "  a = 0",
            "default:",
            "  a += 10.6+sin(time/6)*6",
            "  shot(boss, a, spread=0, speed=2, color=red)",
            "  sleep 0.5",
        });
        chart.Patterns.Add(timed);
        var bTime = new ChartBlock { Start = 60f, End = 62f, Pattern = "timed", Id = "bTime" };
        chart.Blocks.Add(bTime);
        ChartScript.CompileBlock(chart, bTime);
        List<ChartNote> nTime = chart.Notes.FindAll(n => n.Block == "bTime");
        double expectedA0 = 10.6 + Math.Sin(60.0 / 6.0) * 6.0;
        double expectedA1 = expectedA0 + 10.6 + Math.Sin(60.5 / 6.0) * 6.0;
        double expectedAngle0 = Math.PI * 0.5 + expectedA0 * Math.PI / 180.0;
        double expectedAngle1 = Math.PI * 0.5 + expectedA1 * Math.PI / 180.0;
        bool timeOk = nTime.Count == 5
                      && MathF.Abs(nTime[0].Time - 60f) < 0.001f
                      && MathF.Abs(nTime[1].Time - 60.5f) < 0.001f
                      && MathF.Abs(nTime[4].Time - 62f) < 0.001f
                      && Math.Cos(nTime[0].Angle - expectedAngle0) > 0.9999
                      && Math.Cos(nTime[1].Angle - expectedAngle1) > 0.9999;

        // Sub-frame spawn smoothing: a note due half a frame into the tick is
        // spawned so that after the tick's normal movement it sits at fractional
        // age 0.5 instead of a full frame ahead, removing 1/2-frame kinks.
        var linearBullet = new Bullet
        {
            Pos = new Cx(100, 100),
            Move = MoveParams.Linear(new Cx(3, 4)),
        };
        BulletField.AdjustSpawnTime(linearBullet, 0.5);
        linearBullet.Move.Update(ref linearBullet.Pos);
        bool linearSubframe = (linearBullet.Pos - new Cx(101.5, 102)).Abs < 0.0001;

        var burstBullet = new Bullet
        {
            Pos = Cx.Zero,
            Move = MoveParams.AsymptoticSimple(new Cx(2, 0), 1.8),
        };
        BulletField.AdjustSpawnTime(burstBullet, 0.5);
        burstBullet.Move.Update(ref burstBullet.Pos);
        bool burstSubframe = Math.Abs(burstBullet.Pos.X - 2.900311) < 0.001
                             && Math.Abs(burstBullet.Move.Velocity.X - 5.219938) < 0.001;
        bool subframeOk = linearSubframe && burstSubframe;

        // Two 120 Hz ticks must cover the same trajectory as one legacy 60 Hz frame.
        var twoTickBullet = new Bullet
        {
            Pos = Cx.Zero,
            Move = MoveParams.AsymptoticSimple(new Cx(2, 0), 1.8),
        };
        twoTickBullet.Move.Update(ref twoTickBullet.Pos);
        twoTickBullet.Move.Update(ref twoTickBullet.Pos);
        bool physics120 = Engine.PhysicsTicksPerSecond == Sim.TicksPerSecond;
        bool twoTickOk = physics120
                         && Math.Abs(twoTickBullet.Pos.X - 5.6) < 0.001
                         && Math.Abs(twoTickBullet.Move.Velocity.X - 4.88) < 0.001;

        // Bullet motion timelines: timed speed changes, group hold/release, turns and curves.
        var motionPattern = new ChartScript.Pattern { Name = "motiontest" };
        motionPattern.Lines.AddRange(new[]
        {
            "start:",
            "  a = 0",
            "default:",
            "  shot(boss, a, form=fan, count=2, spread=30, speed=2, motion=motion(move(0.25), speed(0.1, 1.0), move()))",
            "  shot(boss, a + 90, speed=2, group=wave1, motion=motion(move(rand(0.4, 0.6)), hold(), move()))",
            "  shot(boss, a + 180, speed=2, motion=motion(move(0.5), turn(18), move(0.5), turn(-36), move()))",
            "  shot(boss, a + 270, speed=2, motion=motion(move(0.3), curve(-120, 1.5, 0.7), move()))",
            "  shot(boss, a + 45, form=fan, count=12, spread=360, speed=2, motion=motion(move(rand(0.4, 0.6)), turn(rand(5, 10)), move()))",
            "  sleep 1.0",
            "default2:",
            "  sleep 1.5",
            "  release(wave1)",
        });
        chart.Patterns.Add(motionPattern);
        var bMotion = new ChartBlock { Start = 14f, End = 17f, Pattern = "motiontest", Id = "bMotion" };
        chart.Blocks.Add(bMotion);
        ChartScript.CompileBlock(chart, bMotion);
        List<ChartNote> motionNotes = chart.Notes.FindAll(n => n.Block == "bMotion");
        ChartNote? slowNote = motionNotes.Find(n => n.Motion != null && n.Motion.Segments.Count == 3
                                                    && n.Motion.Segments[0].Kind == BulletMotionKind.Move
                                                    && n.Motion.Segments[1].Kind == BulletMotionKind.Speed
                                                    && n.Motion.Segments[1].Value == 0.1
                                                    && n.Group.Length == 0);
        ChartNote? holdNote = motionNotes.Find(n => n.Group == "wave1" && n.Motion != null
                                                    && n.Motion.Segments.Exists(s => s.Kind == BulletMotionKind.Hold));
        ChartNote? turnNote = motionNotes.Find(n => n.Motion != null && n.Motion.Segments.Count == 5
                                                    && n.Motion.Segments[1].Kind == BulletMotionKind.Turn
                                                    && n.Motion.Segments[1].Duration == 0.0);
        ChartNote? curveNote = motionNotes.Find(n => n.Motion != null && n.Motion.Segments.Count == 3
                                                     && n.Motion.Segments[1].Kind == BulletMotionKind.Turn
                                                     && n.Motion.Segments[1].Duration > 1.0
                                                     && Math.Abs(n.Motion.Segments[1].Factor - 0.7) < 0.001);
        ChartNote? randomMotionNote = motionNotes.Find(n => n.MotionVariants != null && n.MotionVariants.Count == 12);
        bool randomPerBulletOk = false;

        if (randomMotionNote?.MotionVariants != null)
        {
            var durations = new HashSet<double>();
            var angles = new HashSet<double>();

            foreach (BulletMotion variant in randomMotionNote.MotionVariants)
            {
                if (variant.Segments.Count >= 3)
                {
                    durations.Add(Math.Round(variant.Segments[0].Duration, 4));
                    angles.Add(Math.Round(variant.Segments[1].Value, 4));
                }
            }

            randomPerBulletOk = durations.Count >= 2 && angles.Count >= 2;
        }

        var waveRelease = chart.Releases.Find(r => r.Block == "bMotion" && r.Group == "wave1");
        bool motionParseOk = slowNote != null && holdNote != null && turnNote != null && curveNote != null
                             && randomPerBulletOk
                             && waveRelease != null && Math.Abs(waveRelease.Time - 15.5f) < 0.001f
                             && motionNotes.FindAll(n => n.Group == "wave1").Count >= 3;

        // Simulate the slow segment timeline: base speed -> 0.1x for 1 s -> base speed.
        var slowState = new BulletMotionState
        {
            Program = slowNote!.Motion!,
            BaseSpeed = 2.0,
            Direction = 0.0,
        };
        double motionClock = 0.0;
        double slowFactorEarly = 0.0;
        double slowFactorMid = 0.0;
        double slowFactorLate = 0.0;

        for (int tick = 1; tick <= 200; tick++)
        {
            motionClock = tick / 120.0;
            BulletMotionRunner.Advance(slowState, 1.0 / 120.0, motionClock, (_, _) => false);

            if (tick == 12)
            {
                slowFactorEarly = slowState.SpeedFactor;
            }
            else if (tick == 60)
            {
                slowFactorMid = slowState.SpeedFactor;
            }
            else if (tick == 180)
            {
                slowFactorLate = slowState.SpeedFactor;
            }
        }

        bool slowMotionOk = Math.Abs(slowFactorEarly - 1.0) < 1e-6
                            && Math.Abs(slowFactorMid - 0.1) < 1e-6
                            && Math.Abs(slowFactorLate - 1.0) < 1e-6
                            && Math.Abs(slowState.Direction) < 1e-9;

        // Group hold: enters hold after its 0.4-0.6 s move, stops there, then resumes on release.
        var holdState = new BulletMotionState
        {
            Program = holdNote!.Motion!,
            BaseSpeed = 2.0,
            Direction = 0.0,
            GroupKey = "bMotion\u0001wave1",
        };
        bool released = false;
        double holdClock = 0.0;
        bool reachedHold = false;
        bool heldStill = false;
        bool resumed = false;

        for (int tick = 1; tick <= 300; tick++)
        {
            holdClock = tick / 120.0;
            BulletMotionRunner.Advance(holdState, 1.0 / 120.0, holdClock,
                (key, start) => released && key == "bMotion\u0001wave1" && holdClock >= 1.8 && start <= 1.8);

            if (tick == 80)
            {
                reachedHold = holdState.Holding && Math.Abs(holdState.SpeedFactor) < 1e-9;
            }

            if (tick == 160)
            {
                heldStill = holdState.Holding && Math.Abs(holdState.SpeedFactor) < 1e-9;
                released = true;
            }

            if (tick == 220)
            {
                resumed = !holdState.Holding && Math.Abs(holdState.SpeedFactor - 1.0) < 1e-6;
            }
        }

        bool groupMotionOk = reachedHold && heldStill && resumed;

        // Timed turns: +18 degrees at 0.5 s, then -36 at 1.0 s.
        var turnState = new BulletMotionState
        {
            Program = turnNote!.Motion!,
            BaseSpeed = 2.0,
            Direction = 0.0,
        };

        for (int tick = 1; tick <= 72; tick++)
        {
            BulletMotionRunner.Advance(turnState, 1.0 / 120.0, tick / 120.0, (_, _) => false);
        }

        double directionAfterFirstTurn = turnState.Direction;

        for (int tick = 73; tick <= 145; tick++)
        {
            BulletMotionRunner.Advance(turnState, 1.0 / 120.0, tick / 120.0, (_, _) => false);
        }

        bool turnMotionOk = Math.Abs(directionAfterFirstTurn - 18.0 * Math.PI / 180.0) < 0.01
                            && Math.Abs(turnState.Direction + 18.0 * Math.PI / 180.0) < 0.01;

        // Curve: -120 degrees over 1.5 s at 0.7x speed; halfway should be -60 degrees.
        var curveState = new BulletMotionState
        {
            Program = curveNote!.Motion!,
            BaseSpeed = 2.0,
            Direction = 0.0,
        };

        for (int tick = 1; tick <= 126; tick++)
        {
            BulletMotionRunner.Advance(curveState, 1.0 / 120.0, tick / 120.0, (_, _) => false);
        }

        bool curveMotionOk = Math.Abs(curveState.Direction + 60.0 * Math.PI / 180.0) < 0.05
                             && Math.Abs(curveState.SpeedFactor - 0.7) < 1e-6;
        bool motionOk = motionParseOk && slowMotionOk && groupMotionOk && turnMotionOk && curveMotionOk;

        // Concurrent defaults get independent local loop variables (start/top-level
        // variables stay shared), so two for-loops using `i` don't corrupt each other.
        var scopePattern = new ChartScript.Pattern { Name = "loopscope" };
        scopePattern.Lines.AddRange(new[]
        {
            "default:",
            "  for (i = 0; i < 3; i++) {",
            "    shot(boss, 0, speed=2)",
            "    sleep 0.1",
            "  }",
            "  sleep 0.5",
            "  release(first)",
            "  sleep 2.0",
            "default2:",
            "  for (i = 0; i < 2; i++) {",
            "    shot(boss, 90, speed=2)",
            "    sleep 0.1",
            "  }",
            "  sleep 0.3",
            "  release(second)",
            "  sleep 2.0",
        });
        chart.Patterns.Add(scopePattern);
        var bScope = new ChartBlock { Start = 20f, End = 23f, Pattern = "loopscope", Id = "bScope" };
        chart.Blocks.Add(bScope);
        ChartScript.CompileBlock(chart, bScope);
        ChartRelease? relFirst = chart.Releases.Find(r => r.Block == "bScope" && r.Group == "first");
        ChartRelease? relSecond = chart.Releases.Find(r => r.Block == "bScope" && r.Group == "second");
        int scopeNotes = chart.Notes.FindAll(n => n.Block == "bScope" && Math.Abs(n.Time - 20f) < 1.1f).Count;
        bool loopScopeOk = scopeNotes == 5
                           && relFirst != null && Math.Abs(relFirst.Time - 20.8f) < 0.01f
                           && relSecond != null && Math.Abs(relSecond.Time - 20.5f) < 0.01f;

        // Boss movement: pattern commands produce cues, and BossTrack evaluates
        // patrol / stay / move-to positions at any time.
        var bossPattern = new ChartScript.Pattern { Name = "bosscmd" };
        bossPattern.Lines.AddRange(new[]
        {
            "start:",
            "  boss_move({50, 20}, speed=4)",
            "  sleep 0.5",
            "  boss_stay()",
            "  sleep 0.5",
            "  boss_patrol(amp_x=84, amp_y=16, freq_x=0.55, freq_y=0.9, speed=2)",
        });
        chart.Patterns.Add(bossPattern);
        var bBoss = new ChartBlock { Start = 10f, End = 11.4f, Pattern = "bosscmd", Id = "bBoss" };
        chart.Blocks.Add(bBoss);
        ChartScript.CompileBlock(chart, bBoss);
        List<BossCue> bossCues = chart.BossCues.FindAll(c => c.Block == "bBoss");
        var bossRoundTripChart = new Chart { Name = "boss_rt" };
        bossRoundTripChart.BossCues.Add(new BossCue { Time = 2f, Kind = BossCueKind.Move, X = 0.25f, Y = 0.4f, Speed = 3f });
        bossRoundTripChart.BossCues.Add(new BossCue
        {
            Time = 4f, Kind = BossCueKind.Patrol, X = 0.3f, Y = 0.25f, Speed = 0f,
            PatrolAmpX = 50f, PatrolAmpY = 10f, PatrolFreqX = 1f, PatrolFreqY = 2f,
        });
        Chart bossReparsed = Chart.Parse(bossRoundTripChart.Serialise(), "boss_rt");
        bool bossSerialise = bossReparsed.BossCues.Count == 2
                             && bossReparsed.BossCues[0].Kind == BossCueKind.Move
                             && MathF.Abs(bossReparsed.BossCues[0].X - 0.25f) < 0.001f
                             && MathF.Abs(bossReparsed.BossCues[0].Y - 0.4f) < 0.001f
                             && MathF.Abs(bossReparsed.BossCues[0].Speed - 3f) < 0.001f
                             && bossReparsed.BossCues[1].Kind == BossCueKind.Patrol
                             && MathF.Abs(bossReparsed.BossCues[1].X - 0.3f) < 0.001f
                             && MathF.Abs(bossReparsed.BossCues[1].Y - 0.25f) < 0.001f
                             && MathF.Abs(bossReparsed.BossCues[1].PatrolAmpX - 50f) < 0.001f
                             && MathF.Abs(bossReparsed.BossCues[1].PatrolAmpY - 10f) < 0.001f
                             && MathF.Abs(bossReparsed.BossCues[1].PatrolFreqX - 1f) < 0.001f
                             && MathF.Abs(bossReparsed.BossCues[1].PatrolFreqY - 2f) < 0.001f;
        Cx bossStart = BossTrack.Evaluate(bossCues, 10f);
        Cx bossMid = BossTrack.Evaluate(bossCues, 10.1f);
        Cx bossTarget = BossTrack.Evaluate(bossCues, 10.45f);
        Cx bossStay = BossTrack.Evaluate(bossCues, 10.8f);
        Cx bossPatrolBase = BossTrack.Evaluate(bossCues, 11f);
        Cx bossPatrolEarly = BossTrack.Evaluate(bossCues, 11.02f);
        Cx bossPatrolLater = BossTrack.Evaluate(bossCues, 11.3f);
        Cx bossPatrolSettled = BossTrack.Evaluate(bossCues, 12f);
        Cx defaultSettled = BossTrack.DefaultPosition(12.0);
        var customPatrol = new List<BossCue>
        {
            new()
            {
                Time = 0f, Kind = BossCueKind.Patrol, X = 0.3f, Y = 0.25f, Speed = 0f,
                PatrolAmpX = 50f, PatrolAmpY = 10f, PatrolFreqX = 1f, PatrolFreqY = 2f,
            },
        };
        Cx customStart = BossTrack.Evaluate(customPatrol, 0.0);
        Cx customQuarter = BossTrack.Evaluate(customPatrol, Math.PI / 2.0);
        bool bossOk = bossCues.Count == 3
                      && MathF.Abs(bossCues[0].Time - 10f) < 0.001f && bossCues[0].Kind == BossCueKind.Move
                      && MathF.Abs(bossCues[1].Time - 10.5f) < 0.001f && bossCues[1].Kind == BossCueKind.Stay
                      && MathF.Abs(bossCues[2].Time - 11f) < 0.001f && bossCues[2].Kind == BossCueKind.Patrol
                      && MathF.Abs(bossCues[2].PatrolAmpX - 84f) < 0.001f
                      && MathF.Abs(bossCues[2].PatrolAmpY - 16f) < 0.001f
                      && MathF.Abs(bossCues[2].PatrolFreqX - 0.55f) < 0.001f
                      && MathF.Abs(bossCues[2].PatrolFreqY - 0.9f) < 0.001f
                      && MathF.Abs(bossCues[2].Speed - 2f) < 0.001f
                      && Math.Abs(bossStart.X - BossTrack.DefaultPosition(10.0).X) < 0.01
                      && bossMid.X > bossStart.X + 10.0 && bossMid.X < 240.0
                      && MathF.Abs((float)bossTarget.X - 240f) < 0.5f
                      && MathF.Abs((float)bossTarget.Y - 112f) < 0.5f
                      && MathF.Abs((float)bossStay.X - 240f) < 0.5f
                      && MathF.Abs((float)bossPatrolBase.X - 240f) < 0.5f
                      && (bossPatrolEarly - bossPatrolBase).Abs < 2.0
                      && (bossPatrolLater - bossPatrolBase).Abs > 1.0
                      && (bossPatrolSettled - defaultSettled).Abs < 0.01
                      && Math.Abs(customStart.X - 144.0) < 0.01
                      && Math.Abs(customStart.Y - 140.0) < 0.01
                      && Math.Abs(customQuarter.X - 194.0) < 0.01
                      && Math.Abs(customQuarter.Y - 140.0) < 0.01;

        string patternDump = chart.Serialise();
        bool noBlankAfterHeader = patternDump.Contains("pattern spec\n    start:")
                                  && !patternDump.Contains("pattern spec\n\n")
                                  && !patternDump.Contains("pattern flow\n\n");

        // Author score header round-trips and edits in place; grades follow the
        // closeness thresholds (S+ above author, S within 2%, A down to 90%), and
        // charts can select their boss sprite.
        var authorChart = new Chart { Name = "author_test", AuthorScore = 1234567, BossSprite = "kurumi" };
        string authorText = authorChart.Serialise();
        Chart authorParsed = Chart.Parse(authorText, "author_test");
        string authorUpdated = ChartText.SetAuthorScore(
            "title author_test\nbpm 120\n\npattern p\nend\n", 2222333);
        Chart authorUpdatedParsed = Chart.Parse(authorUpdated, "author_test");
        Chart authorAgain = Chart.Parse(ChartText.SetAuthorScore(authorText, 7654321), "author_test");
        var customBossChart = new Chart
        {
            Name = "custom_boss_test",
            BossSprite = "user://boss_a.png, user://boss_b.png",
            BossSpriteFps = 8f,
            BossSpriteScale = 1.5f,
        };
        Chart customBossParsed = Chart.Parse(customBossChart.Serialise(), "custom_boss_test");
        bool authorHeaderOk = authorText.Contains("author_score 1234567")
                              && authorText.Contains("boss_sprite kurumi")
                              && authorParsed.AuthorScore == 1234567
                              && authorParsed.BossSprite == "kurumi"
                              && BossSprites.TryParse(authorParsed.BossSprite, out BossStyle parsedBoss)
                              && parsedBoss == BossStyle.Kurumi
                              && authorUpdated.Contains("author_score 2222333")
                              && authorUpdatedParsed.AuthorScore == 2222333
                              && authorAgain.AuthorScore == 7654321
                              && authorAgain.BossSprite == "kurumi"
                              && customBossParsed.BossSprite == "user://boss_a.png, user://boss_b.png"
                              && Math.Abs(customBossParsed.BossSpriteFps - 8f) < 0.001f
                              && Math.Abs(customBossParsed.BossSpriteScale - 1.5f) < 0.001f;

        // Custom boss sprites: one image is static; a comma-separated list is an
        // animation set; missing files fall back to the built-in auto choice.
        string customA = ProjectSettings.GlobalizePath("user://boss_custom_a.png");
        string customB = ProjectSettings.GlobalizePath("user://boss_custom_b.png");
        Image imageA = Image.CreateEmpty(4, 4, false, Image.Format.Rgba8);
        imageA.Fill(new Color(1f, 0.2f, 0.2f, 1f));
        imageA.SavePng(customA);
        Image imageB = Image.CreateEmpty(4, 4, false, Image.Format.Rgba8);
        imageB.Fill(new Color(0.2f, 0.2f, 1f, 1f));
        imageB.SavePng(customB);
        BossSpriteSet staticBoss = BossSprites.ResolveSet("user://boss_custom_a.png", 0f, 0f, "song");
        BossSpriteSet animBoss = BossSprites.ResolveSet(
            "user://boss_custom_a.png, user://boss_custom_b.png", 8f, 1.5f, "song");
        bool customBossOk = staticBoss.IsCustom && staticBoss.Frames.Length == 1
                            && Math.Abs(staticBoss.Fps) < 0.001f
                            && Math.Abs(staticBoss.DrawScale - BossSprites.CustomDrawScale) < 0.001f
                            && animBoss.IsCustom && animBoss.Frames.Length == 2
                            && Math.Abs(animBoss.Fps - 8f) < 0.001f
                            && Math.Abs(animBoss.DrawScale - 1.5f) < 0.001f
                            && !BossSprites.ResolveSet("user://missing_boss.png", 5.5f, 0f, "song").IsCustom;
        System.IO.File.Delete(customA);
        System.IO.File.Delete(customB);
        bool gradesOk = RunResult.GradeForScore(1001, 1000) == "S+"
                        && RunResult.GradeForScore(1000, 1000) == "S"
                        && RunResult.GradeForScore(980, 1000) == "S"
                        && RunResult.GradeForScore(979, 1000) == "A"
                        && RunResult.GradeForScore(900, 1000) == "A"
                        && RunResult.GradeForScore(899, 1000) == "B"
                        && RunResult.GradeForScore(800, 1000) == "B"
                        && RunResult.GradeForScore(700, 1000) == "C"
                        && RunResult.GradeForScore(600, 1000) == "D"
                        && RunResult.GradeForScore(500, 1000) == "E"
                        && RunResult.GradeForScore(499, 1000) == "F"
                        && RunResult.GradeForScore(100, 0) == string.Empty
                        && RunResult.PercentOfAuthor(850, 1000) == 85
                        && RunResult.PercentOfAuthor(100, 0) == 0;

        // High scores persist separately from charts: keep the best score per song.
        string previousScorePath = HighScores.StoragePath;
        const string testScorePath = "user://highscores_test.cfg";
        string testScoreFile = ProjectSettings.GlobalizePath(testScorePath);

        if (System.IO.File.Exists(testScoreFile))
        {
            System.IO.File.Delete(testScoreFile);
        }

        HighScores.StoragePath = testScorePath;
        HighScores.Reload();
        bool scoreRecorded = HighScores.Record("song_a", 1200)
                             && !HighScores.Record("song_a", 900)
                             && HighScores.Record("song_a", 1500);
        HighScores.Reload();
        bool highScoresOk = scoreRecorded && HighScores.GetBest("song_a") == 1500
                            && HighScores.GetBest("song_missing") == 0;

        if (System.IO.File.Exists(testScoreFile))
        {
            System.IO.File.Delete(testScoreFile);
        }

        HighScores.StoragePath = previousScorePath;
        HighScores.Reload();

        // Saving orders blocks and hand-placed notes by start time in the text file.
        var orderChart = new Chart { Name = "order_test" };
        orderChart.Blocks.Add(new ChartBlock { Start = 5f, End = 6f, Pattern = "x", Id = "b0" });
        orderChart.Blocks.Add(new ChartBlock { Start = 1f, End = 2f, Pattern = "x", Id = "b1" });
        orderChart.Blocks.Add(new ChartBlock { Start = 3f, End = 4f, Pattern = "x", Id = "b2" });
        orderChart.Notes.Add(new ChartNote { Time = 5f, Proto = "rice" });
        orderChart.Notes.Add(new ChartNote { Time = 1f, Proto = "rice" });
        orderChart.Notes.Add(new ChartNote { Time = 3f, Proto = "rice" });
        string orderText = orderChart.Serialise();
        var blockStarts = new List<float>();
        var noteStarts = new List<float>();

        foreach (string line in orderText.Split('\n'))
        {
            string trimmed = line.Trim();
            string[] parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);

            if (parts.Length >= 2 && parts[0] == "block"
                && float.TryParse(parts[1], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out float blockStart))
            {
                blockStarts.Add(blockStart);
            }
            else if (parts.Length >= 2 && parts[0] == "note" && parts[1].StartsWith("at=")
                     && float.TryParse(parts[1][3..], System.Globalization.NumberStyles.Float,
                         System.Globalization.CultureInfo.InvariantCulture, out float noteStart))
            {
                noteStarts.Add(noteStart);
            }
        }

        bool orderOk = blockStarts.Count == 3 && noteStarts.Count == 3;

        for (int i = 1; i < blockStarts.Count; i++)
        {
            orderOk &= blockStarts[i] >= blockStarts[i - 1];
        }

        for (int i = 1; i < noteStarts.Count; i++)
        {
            orderOk &= noteStarts[i] >= noteStarts[i - 1];
        }

        GD.Print($"PATTERNTEST modern={modernDetected} spec={n1.Count} default={defaultShots} " +
                 $"aimed={aimedShots} kick={kickShots} last={lastDefault:0.00} " +
                 $"angle={angleOk} color={colorOk} drums={drumsOk} " +
                 $"flow={controlFlow} (notes={n2.Count} start={startNotes.Count} loop={loopNotes.Count}) " +
                 $"implicit={implicitOk} ({n3.Count}) inherited={inheritedOk} ({n4.Count}) " +
                 $"vector={vectorOk} (notes={n5.Count} x={minX:0.00}-{maxX:0.00} speed={minSpeed:0.00}-{maxSpeed:0.00}) " +
                 $"perBulletSpeed={perBulletSpeedOk} (count={ringNote?.Count} variants={ringNote?.SpeedVariants?.Count}) randi={randiOk} " +
                 $"offsets={offsetsOk} (notes={n6.Count} roundtrip={offsetRoundTrip}) time={timeOk} " +
                 $"subframe={subframeOk} twoTick={twoTickOk} hz={Engine.PhysicsTicksPerSecond} motion={motionOk} loopScope={loopScopeOk} " +
                 $"noBlank={noBlankAfterHeader} ordered={orderOk} " +
                 $"authorHeader={authorHeaderOk} customBoss={customBossOk} grades={gradesOk} highScores={highScoresOk} " +
                 $"blocks=[{string.Join(",", blockStarts)}] notes=[{string.Join(",", noteStarts)}] " +
                 $"boss={bossOk} bossSerialise={bossSerialise}");
        GD.Print("PATTERNTEST done");
    }

    /// <summary>
    /// Scripted DAW check (<c>SOB_DAWTEST=1</c>): clipboard copy/paste of notes and
    /// blocks, dragging blocks between lanes, the pattern text editor with undo, saving
    /// and loading chart versions, and importing a rhythm-game beatmap.
    /// </summary>
    private async void RunDawTest()
    {
        for (int i = 0; i < 600 && !Music.HasChart; i++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }

        if (!Music.HasChart)
        {
            GD.Print("DAWTEST no chart");
            return;
        }

        Pause.Open();
        await Frames(2);
        Pause.GetNode<Button>("Root/Buttons/EditChart").EmitSignal(BaseButton.SignalName.Pressed);
        await Frames(4);

        Chart chart = Music.Chart!;
        int originalNotes = chart.Notes.Count;
        int originalBlocks = chart.Blocks.Count;
        string? chartPath = Music.ChartPath;
        string? backup = chartPath != null && System.IO.File.Exists(chartPath)
            ? System.IO.File.ReadAllText(chartPath)
            : null;

        // --- clipboard: note copy + paste at the play head -------------------------
        Editor.SelectForTest(0);
        await Frames(2);
        InjectChord(Key.C, false);
        await Frames(2);
        Editor.SeekForTest(3.01f);
        await Frames(2);
        InjectChord(Key.V, false);
        await Frames(3);
        bool pastedNote = chart.Notes.Count == originalNotes + 1
                          && Editor.SelectedIndex >= 0
                          && Math.Abs(chart.Notes[Editor.SelectedIndex].Time - 3.0f) < 0.2f;
        Editor.SeekForTest(4.0f);
        InjectChord(Key.V, false);
        await Frames(3);
        bool pastedAgain = chart.Notes.Count == originalNotes + 2;

        // --- clipboard: block copy + paste (recompiles its notes) ------------------
        ChartBlock sourceBlock = chart.Blocks[0];
        float mid = (sourceBlock.Start + sourceBlock.End) * 0.5f;
        Click(Editor.BlockPointForTest(sourceBlock.Lane, mid));
        await Frames(3);
        int notesBeforeBlockPaste = chart.Notes.Count;
        InjectChord(Key.C, false);
        Editor.SeekForTest(285f);
        await Frames(2);
        InjectChord(Key.V, false);
        await Frames(4);
        bool pastedBlock = chart.Blocks.Count == originalBlocks + 1
                           && chart.Notes.Count > notesBeforeBlockPaste;
        ChartBlock pasted = chart.Blocks[^1];
        int pastedBlockNotes = chart.Notes.FindAll(n => n.Block == pasted.Id).Count;

        // --- clipboard: boss cue copy + paste (keeps its movement parameters) ------
        bool pastedCueOk = false;
        bool pastedCueSelected = false;
        bool cutCueOk = false;
        Editor.PressForTest("BossButton");
        await Frames(2);
        Editor.SeekForTest(7.25f);
        await Frames(2);
        Editor.GetNode<Button>("BossPanel/BossAddPatrol").EmitSignal(BaseButton.SignalName.Pressed);
        await Frames(3);
        BossCue? sourceCue = chart.BossCues.Find(c => c.Kind == BossCueKind.Patrol
                                                      && Math.Abs(c.Time - 7.25f) < 0.05f
                                                      && c.Block.Length == 0);

        if (sourceCue != null)
        {
            sourceCue.Speed = 3.25f;
            sourceCue.PatrolAmpX = 61f;
            sourceCue.PatrolFreqX = 1.4f;
            var cuesBeforeCopy = new List<BossCue>(chart.BossCues);
            InjectChord(Key.C, false);
            await Frames(2);
            Editor.SeekForTest(30f);
            await Frames(2);
            InjectChord(Key.V, false);
            await Frames(4);
            BossCue? pastedCue = chart.BossCues.Find(c => !cuesBeforeCopy.Contains(c));
            pastedCueOk = pastedCue != null
                          && Math.Abs(pastedCue.Time - 30f) < 0.3f
                          && pastedCue.Kind == BossCueKind.Patrol
                          && pastedCue.Block.Length == 0
                          && Math.Abs(pastedCue.Speed - 3.25f) < 0.001f
                          && Math.Abs(pastedCue.PatrolAmpX - 61f) < 0.001f
                          && Math.Abs(pastedCue.PatrolFreqX - 1.4f) < 0.001f;
            pastedCueSelected = pastedCue != null
                                && Editor.GetNode<OptionButton>("BossPanel/BossCuePick").Selected
                                == chart.BossCues.IndexOf(pastedCue);
            InjectKey(Key.Delete);
            await Frames(3);
            cutCueOk = pastedCue != null && !chart.BossCues.Contains(pastedCue);
        }

        Editor.GetNode<Button>("BossPanel/BossCloseButton").EmitSignal(BaseButton.SignalName.Pressed);
        await Frames(1);
        Editor.SeekForTest(285f);
        await Frames(2);

        // --- drag a block up/down to another lane ----------------------------------
        int laneFrom = pasted.Lane;
        int laneTo = (laneFrom + 2) % 4;
        float pastedMid = (pasted.Start + pasted.End) * 0.5f;
        Vector2 fromPoint = Editor.BlockPointForTest(laneFrom, pastedMid);
        Vector2 toPoint = Editor.BlockPointForTest(laneTo, pastedMid);
        Drag(fromPoint, toPoint);
        await Frames(3);
        bool laneMoved = pasted.Lane == laneTo && laneFrom != laneTo;

        // --- pattern text editor: edit, apply, undo --------------------------------
        Editor.PressForTest("PatternButton");
        await Frames(3);
        bool panelOpen = Editor.PatternPanelVisibleForTest;
        Editor.PatternCodeForTest.GrabFocus();
        Editor.PatternCodeForTest.SetCaretLine(0);
        Editor.PatternCodeForTest.SetCaretColumn(0);
        Editor.PatternCodeForTest.InsertTextAtCaret("wh");
        Editor.PatternCodeForTest.RequestCodeCompletion(true);
        await Frames(2);
        var completionOptions = Editor.PatternCodeForTest.GetCodeCompletionOptions();
        int completionSelected = Editor.PatternCodeForTest.GetCodeCompletionSelectedIndex();
        string completionText = completionSelected >= 0 && completionSelected < completionOptions.Count
            ? completionOptions[completionSelected]["display_text"].AsString()
            : "none";
        bool completionOpen = completionOptions.Count > 0 && completionText == "while";
        Editor.PatternCodeForTest.CancelCodeCompletion();
        Editor.PatternCodeForTest.Text = string.Empty;
        string firstName = chart.Patterns[0].Name;
        int patternNotesBefore = chart.Notes.Count;
        int patternLinesBefore = chart.Patterns[0].Lines.Count;
        Editor.ApplyPatternTextForTest(
            "repeat step=0.37 for=len\n" +
            "shoot form=fan from=boss aim=player count=2 spread=12deg speed=2.2 sprite=rice\n" +
            "end");
        await Frames(3);
        int patternNotesAfter = chart.Notes.Count;
        bool patternApplied = patternNotesAfter != patternNotesBefore
                              && chart.Notes.Exists(n => n.Block.Length > 0);
        Editor.PatternCodeForTest.GrabFocus();
        await Frames(1);
        InjectKey(Key.Escape);
        await Frames(2);
        InjectChord(Key.Z, false);
        await Frames(3);
        bool patternUndo = chart.Notes.Count == patternNotesBefore
                           && chart.Patterns[0].Lines.Count == patternLinesBefore
                           && chart.Patterns[0].Name == firstName;
        int notesNow = chart.Notes.Count;

        // --- versions: save a version, load main, load version ---------------------
        string versionPath = Editor.SaveVersionForTest();
        await Frames(2);
        bool versionSaved = System.IO.File.Exists(versionPath)
                            && System.IO.Path.GetFileName(versionPath).Contains(".v");
        int versionCount = ChartStore.ListVersions(Music.SongName).Count;
        OptionButton pick = Editor.GetNode<OptionButton>("VersionPick");
        pick.Selected = 0;
        Editor.PressForTest("LoadVerButton");
        await Frames(3);
        bool loadedMain = Music.Chart!.Notes.Count == originalNotes
                          && Music.Chart!.Blocks.Count == originalBlocks;
        pick.Selected = pick.ItemCount - 1;
        Editor.PressForTest("LoadVerButton");
        await Frames(3);
        bool loadedVersion = Music.Chart!.Notes.Count == notesNow;
        pick.Selected = 0;
        Editor.PressForTest("LoadVerButton");
        await Frames(3);
        bool loadedMainAgain = Music.Chart!.Notes.Count == originalNotes;

        // --- import an osu! beatmap ------------------------------------------------
        string osuPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sob_dawtest.osu");
        System.IO.File.WriteAllText(osuPath,
            "osu file format v14\n\n[General]\nMode: 3\n\n[Difficulty]\nCircleSize:4\n\n" +
            "[TimingPoints]\n0,500,4,1,0,100,1,0\n\n[HitObjects]\n" +
            "64,192,1000,1,0,0:0:0:0:\n192,192,1250,1,0,0:0:0:0:\n" +
            "320,192,1500,128,0,1750:0:0:0:0:\n448,192,2000,1,0,0:0:0:0:\n");
        bool imported = Editor.ImportForTest(osuPath);
        await Frames(2);
        Chart? importedChart = Music.Chart;
        bool importOk = imported && importedChart != null
                        && importedChart.Notes.Count == 4
                        && importedChart.Generator.StartsWith("imported-osu")
                        && Math.Abs(importedChart.Bpm - 120f) < 0.01f
                        && Math.Abs(importedChart.Notes[0].Time - 1f) < 0.001f
                        && Math.Abs(importedChart.Notes[3].Time - 2f) < 0.001f;
        System.IO.File.Delete(osuPath);

        GD.Print($"DAWTEST clipNote={pastedNote} clipNote2={pastedAgain} " +
                 $"clipBlock={pastedBlock} pastedBlockNotes={pastedBlockNotes} " +
                 $"clipBossCue={pastedCueOk} bossCueSelected={pastedCueSelected} bossCueDelete={cutCueOk} " +
                 $"lane {laneFrom}->{laneTo} moved={laneMoved} " +
                 $"panelOpen={panelOpen} completion={completionOpen} match={completionText} " +
                 $"options={completionOptions.Count} " +
                 $"patternApplied={patternApplied} " +
                 $"patternNotes {patternNotesBefore}->{patternNotesAfter} undo={patternUndo} " +
                 $"versionSaved={versionSaved} versions={versionCount} " +
                 $"loadedMain={loadedMain} loadedVersion={loadedVersion} loadedMainAgain={loadedMainAgain} " +
                 $"import={importOk}");

        Editor.Close();
        await Frames(2);

        if (backup != null && chartPath != null)
        {
            if (versionSaved && System.IO.File.Exists(versionPath))
            {
                System.IO.File.Delete(versionPath);
            }

            System.IO.File.WriteAllText(chartPath, backup);
            Music.ReloadChart();
            GD.Print("DAWTEST restored the original chart file");
        }
        else
        {
            Music.RegenerateChart();
            Music.SaveChart();
        }

        GD.Print("DAWTEST done");
    }

    /// <summary>One synthetic left click, in viewport (800x600) coordinates.</summary>
    private void Click(Vector2 point) => Click(point, true);

    private void Click(Vector2 point, bool pressed)
    {
        GetViewport().PushInput(new InputEventMouseButton
        {
            Position = point,
            GlobalPosition = point,
            ButtonIndex = MouseButton.Left,
            ButtonMask = pressed ? MouseButtonMask.Left : 0,
            Pressed = pressed,
        }, true);
    }

    /// <summary>Shift-click: toggles an item in the editor's multi-selection.</summary>
    private void ShiftClick(Vector2 point)
    {
        foreach (bool pressed in new[] { true, false })
        {
            GetViewport().PushInput(new InputEventMouseButton
            {
                Position = point,
                GlobalPosition = point,
                ButtonIndex = MouseButton.Left,
                ButtonMask = pressed ? MouseButtonMask.Left : 0,
                Pressed = pressed,
                ShiftPressed = true,
            }, true);
        }
    }

    private void Drag(Vector2 from, Vector2 to)
    {
        Click(from, true);

        GetViewport().PushInput(new InputEventMouseMotion
        {
            Position = to,
            GlobalPosition = to,
            ButtonMask = MouseButtonMask.Left,
        }, true);

        Click(to, false);
    }

    private static void InjectChord(Key key, bool shift)
    {
        Input.ParseInputEvent(new InputEventKey
        {
            Keycode = key, PhysicalKeycode = key, Pressed = true,
            CtrlPressed = true, ShiftPressed = shift,
        });
        Input.ParseInputEvent(new InputEventKey
        {
            Keycode = key, PhysicalKeycode = key, Pressed = false,
            CtrlPressed = true, ShiftPressed = shift,
        });
    }

    /// <summary>Saves the viewport under a fixed name (seek-test screenshots).</summary>
    private void CaptureNamed(string name)    {
        if (DisplayServer.GetName() == "headless")
        {
            return;
        }

        Image image = GetViewport().GetTexture().GetImage();

        if (image == null || image.IsEmpty())
        {
            return;
        }

        string path = $"user://{name}.png";
        image.SavePng(path);
        GD.Print($"SEEKTEST capture {name} -> {ProjectSettings.GlobalizePath(path)}");
    }

    private async System.Threading.Tasks.Task Frames(int count)
    {
        for (int i = 0; i < count; i++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }

    private static void InjectKey(Key key)
    {
        Input.ParseInputEvent(new InputEventKey
        {
            Keycode = key,
            PhysicalKeycode = key,
            Pressed = true,
        });

        Input.ParseInputEvent(new InputEventKey
        {
            Keycode = key,
            PhysicalKeycode = key,
            Pressed = false,
        });
    }

    /// <summary>
    /// Drag and drop: dropping audio files onto the window copies them into the
    /// user's music folder and starts playing the last one.
    /// </summary>
    private void OnFilesDropped(string[] files)
    {
        int imported = Music.ImportFiles(files);

        if (imported > 0)
        {
            Hud.ShowBanner($"ADDED {imported} TRACK(S)", Palette.Teal);
        }
        else
        {
            Hud.ShowBanner("UNSUPPORTED FILE", Palette.Amber);
        }
    }

    private void TryCapture()
    {
        // Engine frames rather than the game clock: the game clock stops while paused,
        // and a paused frame is exactly what we may want to capture.
        int frame = (int)Engine.GetProcessFrames();

        // SOB_CAPTUREAT=<seconds> captures at a point in the song instead of a frame.
        if (CaptureAtClock >= 0f && !_captureAtDone && Music.Player.Clock >= CaptureAtClock)
        {
            _captureAtDone = true;
            ScreenCapture.Save(this, $"capture_at_{CaptureAtClock:0.0}");
            GD.Print($"capture diag: t={Music.Player.Clock:0.00}s bullets={Bullets.ActiveCount}");
        }

        if (!DebugFlags.CaptureFrames.Contains(frame))
        {
            return;
        }

        ScreenCapture.Try(this, frame, "game");
        GD.Print($"capture diag: enemies={Enemies.Enemies.Count} bullets={Bullets.ActiveCount} " +
                 $"lasers={Lasers.ActiveCount} player={Player.Pos}");
        GD.Print($"capture batches: {Bullets.BatchDump()}");
    }

    public override void _PhysicsProcess(double delta)
    {
        _frameTimer.Restart();
        SyncBackground();

        if (_patternRoomMode)
        {
            StepPatternRoom(delta);
            return;
        }

        // Decoding and analysing a track happen behind an opaque loading screen: the
        // player cannot move, shoot, bomb, pause or restart until the chart is ready.
        if (Music.IsLoading && !Editor.Active)
        {
            if (!_loadingActive)
            {
                EnterLoading();
            }

            _loadingFrames++;
            Loading.ShowTrack(Music.SongName, LoadingStage(Music.State), Music.LoadProgress);
            Music.Player.Frame = Frame;
            Music.Update();

            if (LoadingCaptureSetting.Length > 0 && _loadingFrames == ParseInt(LoadingCaptureSetting))
            {
                ScreenCapture.Save(this, "loading_capture");
                GD.Print($"LOADINGCAPTURE frame={_loadingFrames} song={Music.SongName} " +
                         $"state={Music.State} progress={Music.LoadProgress:0.00}");
            }

            Hud.Sync(this, delta);
            return;
        }

        if (_loadingActive)
        {
            // Draw one warmup frame of every bullet prototype behind the opaque loading
            // screen so shader compilation and texture uploads never hitch gameplay.
            if (!_loadingWarmupShown && !Music.IsLoading && Music.HasChart)
            {
                Bullets.PrewarmVisuals(Music.Chart);
                _loadingWarmupShown = true;
                // Record the render frame so at least one presented frame draws the
                // warmup instances before they are cleared. Physics can tick twice
                // per rendered frame, which would otherwise clear them unseen.
                _loadingWarmupFrame = Engine.GetProcessFrames();
                Music.Player.Frame = Frame;
                Hud.Sync(this, delta);
                return;
            }

            if (_loadingWarmupShown && Engine.GetProcessFrames() <= _loadingWarmupFrame + 2)
            {
                return;
            }

            if (!_loadingStartupSettled && !Editor.Active && Time.GetTicksMsec() < StartupWarmupMs)
            {
                if (!_loadingAudioPaused)
                {
                    // The track may already be "playing" beneath the overlay; hold it
                    // at the start so the settle wait does not skip the opening bars.
                    _loadingAudioPaused = true;
                    Music.SetPaused(true);
                }

                return;
            }

            if (_loadingAudioPaused)
            {
                _loadingAudioPaused = false;
                Music.SetPaused(false);
            }

            _loadingStartupSettled = true;
            Bullets.ClearPrewarmVisuals();

            if (!_loadingGarbageCollected)
            {
                // Decoding, analysis, chart parsing and the warmup batches leave
                // one-time garbage behind. Collect it behind the loading overlay so
                // gameplay starts with a clean generation budget.
                _loadingGarbageCollected = true;
                GC.Collect();
            }

            FinishLoading();
        }

        // Esc during an editor test goes straight back to the chart editor at the
        // play head that started the test (no pause menu).
        if (_editorTestMode && !Editor.Active && Input.IsActionJustPressed(ActionPause))
        {
            ReturnToEditorFromTest("test ended - back in the editor");
            return;
        }

        // Dying pauses everything like the pause menu does; only R (hold) and
        // Enter (continue) are read until the player picks one.
        if (_deathActive)
        {
            HandleDeathInput();
            Hud.Sync(this, delta);
            TryCapture();
            return;
        }

        if (LyricTestQuery.Length > 0 && !_lyricTestDone && Music.HasChart)
        {
            _lyricTestDone = true;
            GD.Print($"LYRICSTEST fetching for '{Music.SongName}'");
            Music.FetchLyrics(LyricTestQuery == "1" ? null : LyricTestQuery,
                status => GD.Print($"LYRICSTEST result: {status}"));
        }

        if (Input.IsActionJustPressed(ActionMenu))
        {
            ReturnToMenu();
            return;
        }

        // Restart is a hold, so a stray tap cannot throw away a run. The HUD bar is
        // the feedback: it fills while the key is down and vanishes on release.
        if (!Editor.Active && !Pause.IsOpen)
        {
            if (Input.IsActionPressed(ActionRestart))
            {
                // The press that fired a restart stays locked until R is released, so
                // holding R never resets the run again immediately after the reset.
                if (!_restartLocked)
                {
                    _restartHold++;

                    if (_restartHold >= RestartHoldTicks)
                    {
                        _restartHold = 0;
                        _restartLocked = true;
                        Hud.SetRestartHold(0f);
                        Restart();
                        return;
                    }

                    Hud.SetRestartHold((float)_restartHold / RestartHoldTicks);
                }
            }
            else
            {
                _restartLocked = false;

                if (_restartHold > 0)
                {
                    _restartHold = 0;
                    Hud.SetRestartHold(0f);
                }
            }
        }

        if (Input.IsActionJustPressed(ActionPause) && !Editor.Active)
        {
            if (_pauseOpenedFromEditor)
            {
                // The editor already opened this menu from its own Esc handler.
                _pauseOpenedFromEditor = false;
            }
            else if (Pause.IsOpen)
            {
                Pause.Close();
            }
            else if (!Player.GameOver)
            {
                Pause.Open();
            }
        }
        else if (_pauseOpenedFromEditor && !Pause.IsOpen)
        {
            _pauseOpenedFromEditor = false;
        }

        if (IsPaused || Pause.IsOpen || Editor.Active)
        {
            Player.Frozen = Editor.Active;
            Player.Visible = !Editor.Active;

            if (_restartHold > 0)
            {
                _restartHold = 0;
                Hud.SetRestartHold(0f);
            }

            if (!Input.IsActionPressed(ActionRestart))
            {
                _restartLocked = false;
            }

            if (Editor.Active)
            {
                // The editor previews the chart: audio and notes keep running even
                // though the player is not in the way.
                StepEditorPreview(delta);
            }

            Hud.Sync(this, delta);
            TryCapture();
            return;
        }

        Player.Frozen = false;
        Player.Visible = true;

        AdvanceClock();
        Bullets.Frame = Frame;
        Player.Frame = Frame;

        if (OpenPauseAtFrame40 && Frame == 40 && !Pause.IsOpen)
        {
            Pause.Open();
        }

        if (HoldRestartFrame > 0 && !_holdTestDone)
        {
            // Test hook: hold R for 60 frames, which should trigger the restart.
            if (Frame == HoldRestartFrame)
            {
                Input.ActionPress("restart");
            }
            else if (Frame == HoldRestartFrame + 60)
            {
                Input.ActionRelease("restart");
                _holdTestDone = true;
            }
        }

        if (Frame == RestartTestFrame && !_restartTestDone)
        {
            // Test hook: restart through the real key path. It only fires once, since
            // a restart resets the frame clock itself.
            _restartTestDone = true;
            InjectKey(Key.R);
        }

        if (Frame == BombTestFrame)
        {
            // Test hook: fire a bomb at a fixed frame so the wave can be captured.
            InjectKey(Key.X);
        }

        Music.Player.Frame = Frame;
        Music.Update();
        SyncConductor();

        if (Music.SongFinished && !_resultShown)
        {
            if (DebugFlags.BenchMode)
            {
                FinishBenchmark();
                return;
            }

            if (_editorTestMode)
            {
                ReturnToEditorFromTest();
                return;
            }

            ShowResults();
            return;
        }

        Player.Update();
        Enemies.Update();
        CheckEnemyCollisions();
        Lasers.SetFrame(Frame);
        bool collide = !DebugFlags.BenchMode;
        Lasers.Update(Player, Frame, _grazeCallback, collidePlayer: collide);
        Bullets.Update(Player, Enemies.Enemies, _grazeCallback, collidePlayer: collide);
        TrackBenchPhysics();
        Fx.Update(delta);
        UpdateBomb();

        if (Music.WantsClassicStage && !Editor.Active)
        {
            if (!_classicActive)
            {
                // Music stopped being available: restart the stage clock so its
                // queued waves do not all fire at once.
                _stage = new StageScript(this);
                _classicActive = true;
            }

            _stage.Update();
        }
        else
        {
            _classicActive = false;
        }

        Hud.Sync(this, delta);
        TryCapture();
        RunStress();
        TrackPerformance();
        TrackBot();
        ReportBot();

        CheckPlayerState();
    }

    /// <summary>
    /// One frame of chart preview while the editor is open: the audio clock and the
    /// chart both keep running, notes spawn and the bullets fly, but the player is
    /// out of the way, so nothing can hit or graze them.
    /// </summary>
    private void StepEditorPreview(double delta)
    {
        AdvanceClock();
        Bullets.Frame = Frame;
        Player.Frame = Frame;

        Music.Player.Frame = Frame;
        Music.Update();

        // Show the boss moving in the editor preview too (it follows the chart
        // clock and boss-movement cues just like in gameplay).
        SyncConductor();
        Enemies.Update();

        Lasers.SetFrame(Frame);
        Lasers.Update(Player, Frame, _grazeCallback, collidePlayer: false);
        Bullets.Update(Player, Enemies.Enemies, _grazeCallback, collidePlayer: false);
        Fx.Update(delta);
    }

    /// <summary>
    /// Records how the bot is doing per pattern family. A section that catches the
    /// dodger often, or leaves it almost no room, is a candidate for softening; one
    /// that never threatens it is too easy.
    /// </summary>
    private void TrackBot()
    {
        if (!BotMode)
        {
            return;
        }

        SongSection? section = Music.Analysis?.SectionAt((float)Music.Player.Clock);
        string mood = section?.Mood ?? "pulse";

        if (!_botSections.TryGetValue(mood, out BotSection? stats))
        {
            stats = new BotSection();
            _botSections[mood] = stats;
        }

        stats.Frames++;
        stats.SumX += Player.Pos.X;
        stats.SumY += Player.Pos.Y;

        double clear = Bullets.NearestEnemyDistance(Player.Pos);
        stats.SumClear += clear;

        if (clear < stats.MinClear)
        {
            stats.MinClear = clear;
        }

        stats.SumPressure += Bullets.Pressure(Player.Pos, 120.0);

        if (clear < 40.0)
        {
            stats.Near++;
        }
        else if (clear > 150.0)
        {
            stats.Open++;
        }

        if (Player.BotBoxed)
        {
            stats.Boxed++;
        }

        if ((Player.Pos.X < 100.0 || Player.Pos.X > 380.0)
            && (Player.Pos.Y < 150.0 || Player.Pos.Y > 470.0))
        {
            stats.Corner++;
        }

        if (HitsTaken > _botHitsSeen)
        {
            stats.Hits += HitsTaken - _botHitsSeen;
            _botHitsSeen = HitsTaken;
        }

        if (GrazeCount > _botGrazeSeen)
        {
            stats.Grazes += GrazeCount - _botGrazeSeen;
            _botGrazeSeen = GrazeCount;
        }
    }

    private void ReportBot()
    {
        if (!BotMode || !BotReport || Frame - _botReportFrame < 1200)
        {
            return;
        }

        _botReportFrame = Frame;
        Dictionary<string, int> notes = BotNotes();
        Dictionary<string, HashSet<string>> variants = BotVariants();

        GD.Print($"BOT song={Music.SongName} t={Music.Player.Clock:0.0}s " +
                 $"hits={HitsTaken} graze={GrazeCount} lives={Player.Lives} bombs={BombsUsed}");

        foreach ((string mood, BotSection s) in _botSections)
        {
            double frames = Math.Max(1.0, s.Frames);

            GD.Print($"BOT   {mood,-7} secs={s.Frames / 60.0,6:0.0} notes={notes.GetValueOrDefault(mood),5} " +
                     $"variants={variants.GetValueOrDefault(mood)?.Count ?? 0,3} " +
                     $"hits={s.Hits,3} graze={s.Grazes,5} " +
                     $"min={s.MinClear,6:0.0} avg={s.SumClear / frames,6:0.0} " +
                     $"press={s.SumPressure / frames,5:0.0} " +
                     $"near={100.0 * s.Near / frames,4:0.0}% open={100.0 * s.Open / frames,4:0.0}% " +
                     $"boxed={100.0 * s.Boxed / frames,4:0.0}% " +
                     $"corner={100.0 * s.Corner / frames,4:0.0}% " +
                     $"avgpos={s.SumX / frames,3:0},{s.SumY / frames,3:0}");
        }
    }

    /// <summary>Chart notes per pattern family, so difficulty can be read per note, not per second.</summary>
    private Dictionary<string, int> BotNotes()
    {
        if (_botNotes != null)
        {
            return _botNotes;
        }

        var map = new Dictionary<string, int>();

        if (Music.Chart != null && Music.Analysis != null)
        {
            foreach (ChartNote note in Music.Chart.Notes)
            {
                string mood = Music.Analysis.SectionAt(note.Time)?.Mood ?? "pulse";
                map[mood] = map.GetValueOrDefault(mood) + 1;
            }
        }

        _botNotes = map;
        return map;
    }

    /// <summary>
    /// Distinct note signatures per family: how varied the shapes actually are. A
    /// family with a handful of signatures is the "everything feels the same" case.
    /// </summary>
    private Dictionary<string, HashSet<string>> BotVariants()
    {
        if (_botVariants != null)
        {
            return _botVariants;
        }

        var map = new Dictionary<string, HashSet<string>>();

        if (Music.Chart != null && Music.Analysis != null)
        {
            foreach (ChartNote note in Music.Chart.Notes)
            {
                string mood = Music.Analysis.SectionAt(note.Time)?.Mood ?? "pulse";

                if (!map.TryGetValue(mood, out HashSet<string>? set))
                {
                    set = new HashSet<string>();
                    map[mood] = set;
                }

                set.Add($"{note.KindName}/{note.Proto}/{note.Count}/{(int)MathF.Round(note.Speed)}");
            }
        }

        _botVariants = map;
        return map;
    }

    /// <summary>
    /// <c>SOB_STRESS=&lt;n&gt;</c> keeps about <c>n</c> bullets alive so the projectile
    /// pipeline can be measured with thousands of objects in flight.
    /// </summary>
    private void RunStress()
    {
        if (!_stressChecked)
        {
            _stressChecked = true;
            _stressTarget = StressTargetFromEnv;
        }

        if (_stressTarget < 0)
        {
            return;
        }

        int deficit = _stressTarget - Bullets.ActiveCount;

        if (deficit <= 0)
        {
            return;
        }

        // Spawn gradually so the population is spread out in space and age
        // instead of arriving in one overlapping lump.
        int budget = Math.Min(deficit, 150);

        for (int n = 0; n < budget; n++)
        {
            _stressCursor++;

            double angle = _stressCursor * 2.399963229728653; // golden angle
            double speed = 1.4 + (_stressCursor % 5) * 0.35;
            double radius = (_stressCursor % 37) * 3.0;

            var origin = new Cx(
                Constants.ViewportW * 0.5 + Math.Cos(angle) * radius,
                Constants.ViewportH * 0.45 + Math.Sin(angle) * radius * 0.6);

            Bullets.Spawn(
                _stressCursor % 7 == 0 ? BulletProto.Rice : BulletProto.Ball,
                origin,
                MoveParams.Linear(Cx.FromPolar(speed, angle)),
                Palette.At(_stressCursor % 8),
                flags: BulletFlags.NoGraze,
                timeout: 700);
        }
    }

    private void TrackPerformance()
    {
        if (!PerfLog)
        {
            return;
        }

        _frameMsAccum += _frameTimer.Elapsed.TotalMilliseconds;
        _bulletMsAccum += Bullets.LastUpdateMs;
        _frameMsCount++;

        if (_frameMsCount < 120)
        {
            return;
        }

        GD.Print($"PERF bullets={Bullets.ActiveCount} batches={Bullets.BatchCount} " +
                 $"written={Bullets.WrittenInstances} " +
                 $"bulletsMs={_bulletMsAccum / _frameMsCount:0.000} " +
                 $"physicsMs={_frameMsAccum / _frameMsCount:0.000} " +
                 $"chart={Music.Player.Clock:0.00}s fired={Music.Player.FiredNotes} " +
                 $"muted={AudioServer.IsBusMute(0)} fps={Engine.GetFramesPerSecond()}");
        GD.Print($"PERF batches: {Bullets.BatchDump()}");

        _frameMsAccum = 0;
        _bulletMsAccum = 0;
        _frameMsCount = 0;
    }
    private void CheckEnemyCollisions()
    {
        if (!Player.IsAlive || !Player.IsVulnerable)
        {
            return;
        }

        // Taisei's enemies also damage the player on contact (separate from the
        // bullets they fire). The hurt radius is deliberately smaller than the
        // radius used for player shots.
        const double hurtRadius = 18.0;

        IReadOnlyList<Enemy> enemies = Enemies.Enemies;

        for (int i = 0; i < enemies.Count; i++)
        {
            Enemy enemy = enemies[i];

            if (!enemy.Alive)
            {
                continue;
            }

            if ((enemy.Pos - Player.Pos).Abs2 < hurtRadius * hurtRadius)
            {
                Player.Hit();
                return;
            }
        }
    }

    private void CheckPlayerState()
    {
        if (!Player.GameOver || _gameOverHandled)
        {
            return;
        }

        _gameOverHandled = true;
        OpenDeathScreen();
    }

    private void OpenDeathScreen()
    {
        _deathActive = true;
        _restartHold = 0;
        _restartLocked = Input.IsActionPressed(ActionRestart);
        Hud.SetRestartHold(0f);
        Player.Frozen = true;
        Music.SetPaused(true);
        Hud.HideBanner();

        DeathMenu.ShowScreen();
    }

    private void HandleDeathInput()
    {
        if (Input.IsActionPressed(ActionRestart))
        {
            if (!_restartLocked)
            {
                _restartHold++;

                if (_restartHold >= RestartHoldTicks)
                {
                    _restartHold = 0;
                    _restartLocked = true;
                    Hud.SetRestartHold(0f);
                    Restart();
                    return;
                }

                Hud.SetRestartHold((float)_restartHold / RestartHoldTicks);
            }
        }
        else
        {
            _restartLocked = false;

            if (_restartHold > 0)
            {
                _restartHold = 0;
                Hud.SetRestartHold(0f);
            }
        }

        if (Input.IsActionJustPressed("ui_cancel"))
        {
            ReturnToMenu();
            return;
        }

        if (Input.IsActionJustPressed("ui_accept"))
        {
            ContinueAfterDeath();
        }
    }

    private void ContinueAfterDeath()
    {
        if (!_deathActive)
        {
            return;
        }

        int penalty = (int)(Score * ContinuePenaltyFraction);
        ContinuePenaltyTotal += penalty;
        ContinueCount++;

        _deathActive = false;
        DeathMenu.HideScreen();
        _gameOverHandled = false;
        _restartHold = 0;
        _restartLocked = Input.IsActionPressed(ActionRestart);
        Hud.SetRestartHold(0f);

        Player.Frozen = false;
        Player.ContinueAfterDeath();
        Music.SetPaused(false);
        Hud.ShowBanner($"CONTINUED  -{penalty:N0}", Palette.Amber);
    }

    /// <summary>Restarts the run (also used by the pause menu).</summary>
    public void RestartRun() => Restart();

    private void Restart(bool? validation = null)
    {
        if (validation.HasValue)
        {
            _validationRun = validation.Value;
        }

        RestartCount++;
        _restartHold = 0;
        _restartLocked = Input.IsActionPressed(ActionRestart);
        Hud.SetRestartHold(0f);

        _deathActive = false;
        DeathMenu.HideScreen();
        Music.SetPaused(false);

        Bullets.ClearAll();
        Lasers.Clear();
        Enemies.Clear();
        Fx.Clear();
        _conductor = null;
        _bombAge = 0;
        _resultShown = false;
        _breaks = 0;
        Bullets.Frame = 0;
        Bullets.ResetLogicClock();
        Frame = 0;
        _framePhase = 0;
        DamageDealt = 0;
        HitsTaken = 0;
        HitPenaltyTotal = 0;
        BonusScore = 0;
        GrazeScore = 0;
        GrazeCount = 0;
        ContinueCount = 0;
        ContinuePenaltyTotal = 0;
        BombsUsed = 0;
        BossName = "BOSS";
        _gameOverHandled = false;
        IsPaused = false;

        Player.Frame = 0;
        Player.ResetPlayer();

        // Restart at the top, or at the play head that started the current editor test.
        float restartTime = _editorTestMode ? _editorTestStart : 0f;
        Music.RestartTrack(restartTime);

        _stage = new StageScript(this);

        if (_editorTestMode)
        {
            TimeSpan span = TimeSpan.FromSeconds(Math.Max(0f, restartTime));
            Hud.ShowBanner($"TEST FROM {span:mm\\:ss\\.ff}", Palette.Amber);
        }
        else
        {
            ShowSongBanner();
        }
    }

    private Cx? FindNearestEnemy()
    {
        Cx playerPos = Player.Pos;
        Enemy? best = null;
        double bestDistance = double.MaxValue;

        IReadOnlyList<Enemy> enemies = Enemies.Enemies;

        for (int i = 0; i < enemies.Count; i++)
        {
            Enemy e = enemies[i];

            if (!e.Alive)
            {
                continue;
            }

            double d = (e.Pos - playerPos).Abs2;
            if (d < bestDistance)
            {
                bestDistance = d;
                best = e;
            }
        }

        return best?.Pos;
    }

    private void OnBulletGraze(double points, Cx pos, Color color)
    {
        AddGrazeScore(points, pos, color);
    }

    private void AddGrazeScore(double points, Cx pos, Color color)
    {
        GrazeCount++;
        GrazeScore += (int)points;
        Fx.Graze(pos, color, Player.Pos);
    }

    /// <summary>
    /// Damage is the main score source. Boss damage counts triple, so shooting the
    /// conductor is worth more than chipping fairies.
    /// </summary>
    private void OnEnemyDamaged(Enemy enemy, double damage)
    {
        DamageDealt += enemy.IsBoss ? damage * 3.0 : damage;
    }

    private void OnPlayerHit()
    {
        HitsTaken++;
        Sfx.PlayerDeath();

        if (BotMode)
        {
            // Makes the bot's hits attributable: which family, when, and how much room
            // was left at that instant.
            string mood = Music.Analysis?.SectionAt((float)Music.Player.Clock)?.Mood ?? "?";
            GD.Print($"BOT hit t={Music.Player.Clock:0.00}s mood={mood} " +
                     $"clear={Bullets.NearestEnemyDistance(Player.Pos):0.0} " +
                     $"pos={Player.Pos.X:0},{Player.Pos.Y:0}");
        }

        int penalty = Math.Max(MinHitPenalty, (int)(EarnedPoints * HitPenaltyFraction));
        HitPenaltyTotal += penalty;

        Fx.Burst(Player.Pos, Palette.Crimson, 18, 5.0f);
        Hud.ShowBanner($"-{penalty:N0}", Palette.Crimson);
    }

    private void OnConductorBroken(Enemy conductor)
    {
        // A break is a score bonus and a flourish only: no screen clear, no sound.
        _breaks++;
        BonusScore += 50000;
        Fx.Burst(conductor.Pos, Palette.Teal, 30, 6.0f);
    }

    /// <summary>
    /// Bombs send out a ring of large bullets that clears enemy fire as it grows and
    /// grants two seconds of invulnerability (set by the player).
    /// </summary>
    private void OnBomb()
    {
        BombsUsed++;
        _bombAge = 1;
        _bombOrigin = Player.Pos;
        _bombDamaged = false;

        Sfx.Bomb();
        Lasers.Clear();

        const int ring = 18;

        for (int i = 0; i < ring; i++)
        {
            double angle = Math.Tau * i / ring;

            Bullets.Spawn(
                BulletProto.BigBall,
                _bombOrigin,
                MoveParams.Linear(Cx.FromPolar(BombSpeed, angle)),
                Palette.Teal,
                flags: BulletFlags.NoGraze | BulletFlags.NoCollision | BulletFlags.NoClear | BulletFlags.NoSpawnFade,
                timeout: BombFrames - 2);
        }

        Fx.Burst(_bombOrigin, Palette.Teal, 22, 5.0f);
    }

    // The wave reaches 16 * 54 = 864 px, more than the 480x560 playfield's diagonal,
    // so a bomb clears bullets all the way to the far corners from anywhere.
    private const double BombSpeed = 16.0;
    private const int BombFrames = 54;
    private const double BombDamage = 300.0;

    private int _bombAge;
    private Cx _bombOrigin;
    private bool _bombDamaged;

    /// <summary>Grows the bomb wave: clears bullets it reaches, then hits enemies once.</summary>
    private void UpdateBomb()
    {
        if (_bombAge <= 0)
        {
            return;
        }

        _bombAge++;

        // BombSpeed is authored per legacy 60 Hz frame; _bombAge counts 120 Hz ticks.
        double radius = _bombAge * BombSpeed * Sim.TickScale;
        Bullets.ClearEnemyBullets(_bombOrigin, radius);

        if (!_bombDamaged && _bombAge >= Sim.ToTicks(BombFrames - 6))
        {
            _bombDamaged = true;

            IReadOnlyList<Enemy> enemies = Enemies.Enemies;

            for (int i = 0; i < enemies.Count; i++)
            {
                Enemy enemy = enemies[i];

                if (!enemy.Alive || enemy.Invulnerable)
                {
                    continue;
                }

                if ((enemy.Pos - _bombOrigin).Abs <= radius + enemy.HitRadius)
                {
                    DealDamage(enemy, BombDamage);
                }
            }
        }

        if (_bombAge > Sim.ToTicks(BombFrames))
        {
            _bombAge = 0;
        }
    }

    /// <summary>Applies damage and credits it to the score.</summary>
    private void DealDamage(Enemy enemy, double amount)
    {
        double applied = Math.Min(amount, Math.Max(0.0, enemy.Hp));
        enemy.Damage(amount);

        if (applied > 0.0)
        {
            OnEnemyDamaged(enemy, applied);
        }
    }

    private void OnEnemyKilled(Enemy enemy)
    {
        BonusScore += enemy.IsBoss ? 20000 : 500;

        if (enemy.IsBoss)
        {
            Fx.Burst(enemy.Pos, Palette.Crimson, 40, 7.0f);
            Bullets.ClearEnemyBullets(enemy.Pos, 0);
            Hud.ShowBanner("BOSS DOWN", Palette.Amber);
            _stage.OnBossDefeated();
            return;
        }

        Sfx.EnemyDeath();
        Fx.Burst(enemy.Pos, EnemySprites.DisplayColor(enemy.Style), 12, 4.0f);

        // Dying enemies clear the bullets around them, which is what makes
        // shotgunning a wave feel rewarding.
        Bullets.ClearEnemyBullets(enemy.Pos, 70);
    }

    public void ShowBanner(string text, Color color)
    {
        Hud.ShowBanner(text, color);
    }
}
