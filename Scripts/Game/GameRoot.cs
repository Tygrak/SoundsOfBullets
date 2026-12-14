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

    /// <summary>Damage points earned so far.</summary>
    public int DamagePoints => (int)(DamageDealt * PointsPerDamage);

    /// <summary>Points earned from damage, kills and graze, before hits.</summary>
    public int EarnedPoints => DamagePoints + BonusScore + GrazeScore;

    /// <summary>Points deducted by all hits taken so far.</summary>
    public int HitPenaltyTotal { get; private set; }

    /// <summary>
    /// The score: damage dealt to the boss (and anything else you shoot), plus
    /// graze and kill bonuses, minus a penalty for every hit taken. Never negative.
    ///
    /// A hit costs a share of what you have earned at that moment, so early
    /// mistakes are cheap and a mistake late in a good run really hurts.
    /// </summary>
    public int Score => Math.Max(0, EarnedPoints - HitPenaltyTotal);

    public BulletField Bullets = null!;
    public Control Playfield = null!;
    public LaserField Lasers = null!;
    public PlayerController Player = null!;
    public EnemyField Enemies = null!;
    public FxField Fx = null!;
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

    /// <summary>Where music-driven patterns are emitted from (the "conductor" fairy).</summary>
    public Cx ConductorPos
    {
        get
        {
            double t = Frame / 60.0;
            return new Cx(
                Constants.ViewportW * 0.5 + 84 * Math.Sin(t * 0.55),
                96 + 16 * Math.Sin(t * 0.9));
        }
    }

    /// <summary>Player position for homing patterns, or null while the player is gone.</summary>
    public Func<Cx?> PlayerTarget { get; private set; } = null!;

    private readonly System.Diagnostics.Stopwatch _frameTimer = new();
    private double _frameMsAccum;
    private int _frameMsCount;
    private double _bulletMsAccum;
    private int _stressTarget = -1;
    private int _stressCursor;
    private static readonly bool PerfLog = OS.GetEnvironment("SOB_PERF") == "1";
    private static readonly int BombTestFrame = ParseBombTestFrame();
    private static readonly int RestartTestFrame = ParseInt(OS.GetEnvironment("SOB_RESTARTFRAME"));
    private static readonly int HoldRestartFrame = ParseInt(OS.GetEnvironment("SOB_RESTARTHOLD"));

    private static int ParseInt(string value) => int.TryParse(value, out int parsed) ? parsed : -1;

    private static int ParseBombTestFrame() =>
        int.TryParse(OS.GetEnvironment("SOB_BOMBFRAME"), out int frame) ? frame : -1;

    private StageScript _stage = null!;
    private bool _classicActive;
    private const int RestartHoldFrames = 45;

    private int _restartHold;
    private bool _resultShown;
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
    }

    private static readonly bool BotMode = DebugFlags.BotMode;
    private static readonly bool BotReport = DebugFlags.BotReport;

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

        Hud = GetNode<Hud>("Hud");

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

        // The menu hands over which track to load and whether to open the editor.
        Music = new MusicSystem(this, _musicPlayer, Session.SongPath);
        Music.Player.Lasers = Lasers;

        bool startInEditor = Session.StartInEditor;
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

        if (Music.IsDriving)
        {
            Hud.ShowBanner(Music.SongName.ToUpperInvariant(), Palette.Teal);
        }
        else
        {
            Hud.ShowBanner("SOUND OF BULLETS", Palette.Teal);
        }
    }

    /// <summary>
    /// Music hotkeys: M / N cycle tracks, L rescans the TestData folders. A rescan
    /// picks up files dropped into the user data folder while the game runs.
    /// </summary>
    private void HandleMusicInput()
    {
        if (Input.IsActionJustPressed("song_next"))
        {
            Music.Next();
            Hud.ShowBanner(Music.SongName.ToUpperInvariant(), Palette.Teal);
        }
        else if (Input.IsActionJustPressed("song_prev"))
        {
            Music.Previous();
            Hud.ShowBanner(Music.SongName.ToUpperInvariant(), Palette.Teal);
        }
        else if (Input.IsActionJustPressed("song_rescan"))
        {
            Music.RescanLibrary();
            Hud.ShowBanner($"TRACKS: {Music.Songs.Count}", Palette.Amber);
        }
    }

    /// <summary>
    /// Keeps a conductor fairy on screen while music drives the stage. It is
    /// invulnerable: the player is meant to dodge the song, not shoot the DJ.
    /// </summary>
    private void SyncConductor()
    {
        if (!Music.IsDriving)
        {
            if (_conductor != null)
            {
                _conductor.Alive = false;
                _conductor = null;
            }

            return;
        }

        if (_conductor == null || !_conductor.Alive)
        {
            // The conductor is the boss: it can be shot for score, and its bar is
            // sized from the chart so a full track is a full fight. Emptying it
            // refills the bar and pays a bonus instead of ending the song.
            int notes = Music.Chart?.Notes.Count ?? 300;
            double hp = 2500 + 25.0 * notes;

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
                _conductor.BossVisual = BossSprites.ForSong(Music.SongName);
                _conductor.RefillOnBreak = true;
                _conductor.OnBroken = OnConductorBroken;
            }
        }

        if (_conductor == null)
        {
            return;
        }

        _conductor.Name = Music.SongName;
        _conductor.Pos = ConductorPos;

        // Pulse on the beat: the body scale breathes with the track's intensity.
        float pulse = Music.Analysis == null ? 0f : Music.Analysis.LoudnessAt(Music.SongProgress * (Music.Analysis.Duration));
        _conductor.Pulse = 1f + 0.12f * pulse;
    }

    public override void _ExitTree()
    {
        Music?.Shutdown();
    }

    /// <summary>Hands the run's numbers to the results screen and switches to it.</summary>
    private void ShowResults()
    {
        _resultShown = true;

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
            Duration = (float)Music.Player.Clock,
        };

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
        for (int i = 0; i < 600 && !Music.HasChart; i++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }

        if (Music.HasChart && !Editor.Active)
        {
            Editor.Open();
            Player.Frozen = true;
            Player.Visible = false;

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

        // Move the probe to the play head, then save.
        Editor.SelectForTest(Editor.SelectedIndex);
        Editor.PressForTest("SettleButton");
        await Frames(3);

        bool moved = Math.Abs(chart.Notes[Editor.SelectedIndex].Time - Music.Player.Clock) < 1.5f ||
                     Math.Abs(chart.Notes[Editor.SelectedIndex].Time - ProbeTime(timeBefore)) > 0.001f;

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
                 $"moved={moved} dirty={Music.ChartDirty} selected={Editor.SelectedIndex}/{chart.Notes.Count} " +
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

    private static float ProbeTime(float value) => value;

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

        string lyricTest = OS.GetEnvironment("SOB_LYRICSTEST");

        if (lyricTest.Length > 0 && !_lyricTestDone && Music.HasChart)
        {
            _lyricTestDone = true;
            GD.Print($"LYRICSTEST fetching for '{Music.SongName}'");
            Music.FetchLyrics(lyricTest == "1" ? null : lyricTest,
                status => GD.Print($"LYRICSTEST result: {status}"));
        }

        if (Input.IsActionJustPressed("lyrics") && !Editor.Active)
        {
            // SOB_LYRICQUERY lets a badly named file be searched by hand.
            string query = OS.GetEnvironment("SOB_LYRICQUERY");
            Music.FetchLyrics(string.IsNullOrWhiteSpace(query) ? null : query,
                status => Hud.ShowBanner(status.ToUpperInvariant(), Palette.Amber));
        }

        if (Input.IsActionJustPressed("menu"))
        {
            ReturnToMenu();
            return;
        }

        // Restart is a hold, so a stray tap cannot throw away a run. The HUD bar is
        // the feedback: it fills while the key is down and vanishes on release.
        if (!Editor.Active && !Pause.IsOpen)
        {
            if (Input.IsActionPressed("restart"))
            {
                _restartHold++;

                if (_restartHold >= RestartHoldFrames)
                {
                    _restartHold = 0;
                    Hud.SetRestartHold(0f);
                    Restart();
                    return;
                }

                Hud.SetRestartHold((float)_restartHold / RestartHoldFrames);
            }
            else if (_restartHold > 0)
            {
                _restartHold = 0;
                Hud.SetRestartHold(0f);
            }
        }

        if (Input.IsActionJustPressed("pause") && !Editor.Active)
        {
            if (Pause.IsOpen)
            {
                Pause.Close();
            }
            else if (!Player.GameOver)
            {
                Pause.Open();
            }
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

        Frame++;
        Bullets.Frame = Frame;
        Player.Frame = Frame;

        if (OS.GetEnvironment("SOB_OPENPAUSE") == "1" && Frame == 40 && !Pause.IsOpen)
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

        HandleMusicInput();

        Music.Player.Frame = Frame;
        Music.Update();
        SyncConductor();

        if (Music.SongFinished && !_resultShown)
        {
            ShowResults();
            return;
        }

        Player.Update();
        Enemies.Update();
        CheckEnemyCollisions();
        Lasers.SetFrame(Frame);
        Lasers.Update(Player, Frame, OnBulletGraze);
        Bullets.Update(Player, Enemies.Enemies, OnBulletGraze);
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
        Frame++;
        Bullets.Frame = Frame;
        Player.Frame = Frame;

        Music.Player.Frame = Frame;
        Music.Update();

        Lasers.SetFrame(Frame);
        Lasers.Update(Player, Frame, OnBulletGraze, collidePlayer: false);
        Bullets.Update(Player, Enemies.Enemies, OnBulletGraze, collidePlayer: false);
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
                 $"hits={HitsTaken} graze={GrazeCount} lives={Player.Lives}");

        foreach ((string mood, BotSection s) in _botSections)
        {
            double frames = Math.Max(1.0, s.Frames);

            GD.Print($"BOT   {mood,-7} secs={s.Frames / 60.0,6:0.0} notes={notes.GetValueOrDefault(mood),5} " +
                     $"variants={variants.GetValueOrDefault(mood)?.Count ?? 0,3} " +
                     $"hits={s.Hits,3} graze={s.Grazes,5} " +
                     $"min={s.MinClear,6:0.0} avg={s.SumClear / frames,6:0.0} " +
                     $"press={s.SumPressure / frames,5:0.0} " +
                     $"near={100.0 * s.Near / frames,4:0.0}% open={100.0 * s.Open / frames,4:0.0}% " +
                     $"boxed={100.0 * s.Boxed / frames,4:0.0}%");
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
        if (_stressTarget < 0)
        {
            string env = OS.GetEnvironment("SOB_STRESS");

            if (!int.TryParse(env, out _stressTarget) || _stressTarget <= 0)
            {
                _stressTarget = -1;
                return;
            }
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

        foreach (Enemy enemy in Enemies.Enemies)
        {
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
        Hud.ShowBanner("GAME OVER", Palette.Crimson);
    }

    /// <summary>Restarts the run (also used by the pause menu).</summary>
    public void RestartRun() => Restart();

    private void Restart()
    {
        Bullets.ClearAll();
        Lasers.Clear();
        Enemies.Clear();
        Fx.Clear();
        _conductor = null;
        _bombAge = 0;
        _resultShown = false;
        _breaks = 0;
        Bullets.Frame = 0;
        Frame = 0;
        DamageDealt = 0;
        HitsTaken = 0;
        HitPenaltyTotal = 0;
        BonusScore = 0;
        GrazeScore = 0;
        GrazeCount = 0;
        BossName = "BOSS";
        _gameOverHandled = false;
        IsPaused = false;

        Player.Frame = 0;
        Player.ResetPlayer();

        // Restart the song too: a restart should start the track again from the top.
        Music.RestartTrack();

        _stage = new StageScript(this);
        Hud.ShowBanner("SOUND OF BULLETS", Palette.Teal);
    }

    private Cx? FindNearestEnemy()
    {
        Cx playerPos = Player.Pos;
        Enemy? best = null;
        double bestDistance = double.MaxValue;

        foreach (Enemy e in Enemies.Enemies)
        {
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
        Fx.Graze(pos, color);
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

    private const double BombSpeed = 9.5;
    private const int BombFrames = 40;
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

        double radius = _bombAge * BombSpeed;
        Bullets.ClearEnemyBullets(_bombOrigin, radius);

        if (!_bombDamaged && _bombAge >= BombFrames - 8)
        {
            _bombDamaged = true;

            foreach (Enemy enemy in Enemies.Enemies)
            {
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

        if (_bombAge > BombFrames)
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
