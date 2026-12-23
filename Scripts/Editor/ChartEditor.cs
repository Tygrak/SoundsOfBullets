using System;
using System.Collections.Generic;
using Godot;
using SoundOfBullets.Audio;
using SoundOfBullets.Charts;
using SoundOfBullets.Core;
using SoundOfBullets.Game;

namespace SoundOfBullets.Editor;

/// <summary>
/// Chart editor overlay.
///
/// <para>Opened from the pause menu only. The timeline at the bottom is split into
/// two lanes: the top ruler always scrubs (click or drag to move the play head),
/// the note lane below selects and drags individual notes. A note's properties are
/// edited with dropdowns and spin boxes on the right, its position and its aiming
/// direction are dragged with a gizmo drawn over the playfield.</para>
///
/// <para>Pressing Play (or Space) resumes the audio <em>and</em> the chart from the
/// scrub position, so the patterns at that moment are what gets previewed. While the
/// editor is open the game keeps stepping the chart with the player out of the way,
/// so notes spawn and bullets fly without anything hitting the player. Pressing
/// Test from Playhead closes the editor and plays for real from the current play
/// head; Esc closes the editor and opens the pause menu.</para>
///
/// <para>There are no editing keyboard shortcuts; the keyboard is only used for
/// playback (Space), closing panels and opening the pause menu (Esc).</para>
/// </summary>
public partial class ChartEditor : CanvasLayer
{
    // The timeline is its own Control; drawing happens in its local space.
    private const float TimelineLeft = 0f;
    private const float TimelineRight = 504f;
    private const float TimelineTop = 0f;
    private const float TimelineBottom = 258f;

    /// <summary>Height of the seek ruler at the top of the timeline.</summary>
    private const float RulerBottom = 16f;

    // Lanes, stacked ruler -> notes -> boss cues -> blocks -> spectrogram -> lyrics.
    private const float NoteTop = 18f;
    private const float NoteBottom = 36f;
    private const float BossLaneTop = 38f;
    private const float BossLaneBottom = 48f;

    // Four block lanes are shown by default (19 px rows). Extra lanes 5..12 are
    // revealed on demand (10 px rows appended under the first four) while dragging
    // a block down into them, adding a block on them, or when the chart uses them.
    private const float BlockTop = 50f;
    private const float BlockHeight = 19f;
    private const float ExtraBlockHeight = 10f;
    private const int DefaultBlockLanes = 4;
    private const int MaxBlockLanes = 12;

    private int _visibleBlockLanes = DefaultBlockLanes;

    private float BlockAreaBottom =>
        BlockTop + DefaultBlockLanes * BlockHeight +
        Math.Max(0, _visibleBlockLanes - DefaultBlockLanes) * ExtraBlockHeight;

    private bool ExtraLanesShown => _visibleBlockLanes > DefaultBlockLanes;

    // With only four lanes the original roomy layout is kept; extra lanes push the
    // spectrogram and lyrics down and compress them to fit the timeline.
    private float SpecTop => ExtraLanesShown ? BlockAreaBottom + 6f : 132f;
    private float SpecBottom => ExtraLanesShown ? 232f : 188f;
    private float LyricTop => ExtraLanesShown ? 236f : 192f;
    private float LyricBottom => ExtraLanesShown ? 254f : 234f;

    private float LaneTop(int lane) => lane < DefaultBlockLanes
        ? BlockTop + lane * BlockHeight
        : BlockTop + DefaultBlockLanes * BlockHeight + (lane - DefaultBlockLanes) * ExtraBlockHeight;

    private float LaneHeight(int lane) => lane < DefaultBlockLanes ? BlockHeight : ExtraBlockHeight;

    /// <summary>Lane under a timeline y coordinate, including hidden extra lanes while dragging.</summary>
    private int LaneAtY(float y)
    {
        float baseBottom = BlockTop + DefaultBlockLanes * BlockHeight;

        if (y < baseBottom)
        {
            return Math.Clamp((int)((y - BlockTop) / BlockHeight), 0, DefaultBlockLanes - 1);
        }

        return Math.Clamp(DefaultBlockLanes + (int)((y - baseBottom) / ExtraBlockHeight),
            DefaultBlockLanes, MaxBlockLanes - 1);
    }

    /// <summary>How close to a note tick a click must land to grab that note.</summary>
    private const float MarkerGrab = 4f;

    /// <summary>Vertical extent of the playfield, where the gizmo lives.</summary>
    private static readonly Vector2 FieldOrigin = new(18f, 12f);
    private static readonly float FieldScale = 0.5f;
    private static readonly Vector2 FieldSize =
        new((float)(Constants.ViewportW * FieldScale), (float)(Constants.ViewportH * FieldScale));

    private static readonly string[] Kinds =
    {
        "ring", "fan", "stream", "homing", "spiral",
        "laser", "sweep", "curve", "splitter", "waver", "bouncer", "grower",
    };

    private static readonly string[] Protos =
    {
        "apple", "arrow", "ball", "bigball", "bullet", "butterfly", "card", "crystal",
        "diamond", "droplet", "flea", "fire", "heart", "knife", "kunai", "pill",
        "plainball", "pointer", "rice", "scale", "soul", "star", "star_small",
        "thickrice", "wave",
    };

    private static readonly (string Name, Color Colour)[] Colours =
    {
        ("Red", Palette.Red), ("Orange", Palette.Orange), ("Yellow", Palette.Yellow),
        ("Green", Palette.Green), ("Teal", Palette.Teal), ("Blue", Palette.Blue),
        ("Violet", Palette.Violet), ("Pink", Palette.Pink), ("Amber", Palette.Amber),
        ("White", Palette.White),
    };

    private GameRoot _game = null!;
    private MusicSystem _music = null!;

    private Control _timeline = null!;
    private Control _gizmo = null!;
    private CanvasLayer _back = null!;
    private Label _header = null!;
    private Label _songLabel = null!;
    private Label _timeLabel = null!;
    private Label _selectionLabel = null!;
    private Label _status = null!;
    private Label _zoomLabel = null!;

    private OptionButton _kind = null!;
    private OptionButton _aim = null!;
    private OptionButton _sprite = null!;
    private OptionButton _colour = null!;
    private SpinBox _time = null!;
    private SpinBox _count = null!;
    private SpinBox _speed = null!;
    private SpinBox _spread = null!;
    private SpinBox _angle = null!;
    private SpinBox _posX = null!;
    private SpinBox _posY = null!;
    private SpinBox _curve = null!;
    private SpinBox _life = null!;
    private SpinBox _width = null!;

    private Button _play = null!;
    private Button _start = null!;
    private Button _add = null!;
    private Button _copy = null!;
    private Button _delete = null!;
    private Button _validate = null!;
    private Button _save = null!;
    private Button _regen = null!;
    private Button _close = null!;
    private Button _zoomIn = null!;
    private Button _zoomOut = null!;
    private Button _speedButton = null!;
    private Button _specButton = null!;
    private OptionButton _patternPick = null!;
    private Button _addBlock = null!;
    private Button _patternButton = null!;
    private OptionButton _versionPick = null!;
    private Button _saveVer = null!;
    private Button _loadVer = null!;
    private Button _importButton = null!;
    private FileDialog _importDialog = null!;

    // Pattern text editor overlay.
    private Control _patternPanel = null!;
    private Label _patternTitle = null!;
    private Label _patternHint = null!;
    private OptionButton _patternPickEdit = null!;
    private CodeEdit _patternCode = null!;
    private Button _patternApply = null!;

    // Boss movement editor panel + selection/gizmo state.
    private Control _bossPanel = null!;
    private OptionButton _bossCuePick = null!;
    private OptionButton _bossModePick = null!;
    private OptionButton _bossSpritePick = null!;
    private LineEdit _bossSpritePath = null!;
    private SpinBox _bossSpriteFps = null!;
    private SpinBox _bossSpriteScale = null!;
    private SpinBox _bossPatrolX = null!;
    private SpinBox _bossPatrolY = null!;
    private SpinBox _bossPatrolAmpX = null!;
    private SpinBox _bossPatrolAmpY = null!;
    private SpinBox _bossPatrolFreqX = null!;
    private SpinBox _bossPatrolFreqY = null!;
    private SpinBox _bossSpeed = null!;
    private SpinBox _bossTime = null!;
    private Button _bossDelete = null!;
    private int _selectedBossCue = -1;
    private bool _draggingBoss;
    private bool _bindingBoss;
    private int _bossCueDragIndex = -1;
    private float _bossCueDragStartTime;
    private float _bossCueDragMouse;
    private bool _bossCueDragMoved;

    // Pattern library panel (adds an independent copy of a library pattern to the chart).
    private Control _libraryPanel = null!;
    private ItemList _libList = null!;
    private LineEdit _libSearch = null!;
    private Label _libDesc = null!;
    private readonly ColorPickerButton[] _libColours = new ColorPickerButton[PatternLibraryEntry.MaxColors];
    private int _libSelectedEntry = -1;
    private readonly List<PatternLibraryEntry> _libraryEntries = new();

    /// <summary>Pattern currently loaded in the text editor (null when closed).</summary>
    private ChartScript.Pattern? _editingPattern;

    // Clipboard: notes, blocks and boss cues copied with Ctrl+C, stored relative to the copy start.
    private sealed class ClipData
    {
        public readonly List<ChartNote> Notes = new();
        public readonly List<ChartBlock> Blocks = new();
        public readonly List<BossCue> BossCues = new();
    }

    private ClipData? _clipboard;

    private int _selected = -1;
    private float _viewSeconds = 12f;
    private float _viewCentre;
    private bool _binding;
    private float _statusAge = 99f;

    // Live reload: the chart file on disk is polled while the editor is open, so
    // saving it in an external editor (VS Code) updates the preview immediately.
    private const float WatchInterval = 0.2f;
    private string _watchedPath = string.Empty;
    private string _watchedStamp = string.Empty;
    private float _watchTimer;

    // block drag state
    private int _selectedBlock = -1;
    private int _blockDragIndex = -1;
    private int _blockDragMode;
    private float _blockDragStart;
    private float _blockDragEnd;
    private float _blockDragMouse;

    // Shift-click selection: notes and blocks to duplicate/delete together.
    private readonly HashSet<ChartNote> _pickedNotes = new();
    private readonly HashSet<ChartBlock> _pickedBlocks = new();

    /// <summary>0 = mono, 1 = left, 2 = right.</summary>
    private int _specChannel;
    private float _specPeak = -1f;
    private int _specPeakChannel = -1;

    // timeline drag state
    private bool _draggingMarker;
    private bool _draggingTimeline;

    // Marquee (box) selection: mouse-down on empty note/block lane space, then drag.
    private const float MarqueeThreshold = 5f;
    private bool _marqueePending;
    private bool _marqueeActive;
    private bool _marqueeShift;
    private Vector2 _marqueeStart;
    private Vector2 _marqueeCurrent;
    private readonly HashSet<ChartNote> _marqueeBaseNotes = new();
    private readonly HashSet<ChartBlock> _marqueeBaseBlocks = new();
    private float _dragStartTime;
    private float _dragStartMouse;

    // gizmo drag state
    private bool _draggingDot;
    private bool _draggingArrow;

    public bool Active { get; private set; }

    public ChartEditor()
    {
    }

    public void Bind(GameRoot game, MusicSystem music)
    {
        _game = game;
        _music = music;
    }

    // ---------------------------------------------------------------------
    // Test / diagnostic access
    // ---------------------------------------------------------------------

    /// <summary>Test/diagnostic access to the selection.</summary>
    public int SelectedIndex => _selected;

    /// <summary>True while the editor has the audio stopped.</summary>
    public bool PausedForTest => _music.EditorPaused;

    /// <summary>The audio decoder's own position, for comparing against the chart clock.</summary>
    public float AudioClockForTest => _music.AudioPosition;

    /// <summary>The chart clock the patterns are spawned from.</summary>
    public float ChartClockForTest => (float)_music.Player.Clock;

    /// <summary>Bullets alive right now, used to prove the preview is running.</summary>
    public int LiveBulletsForTest => _game.Bullets.ActiveCount;

    /// <summary>Test hook: select a note without a mouse click.</summary>
    public void SelectForTest(int index)
    {
        _selected = index;
        RefreshAll();
    }

    /// <summary>Test hook: move the play head the way a ruler click does.</summary>
    public void SeekForTest(float time) => SeekTo(time);

    /// <summary>Test hook: add a note to the shift-selection by index.</summary>
    public void PickForTest(int index)
    {
        if (_music.Chart != null && index >= 0 && index < _music.Chart.Notes.Count)
        {
            _pickedNotes.Add(_music.Chart.Notes[index]);
        }
    }

    /// <summary>Test hook: drive the Speed spin box through the normal edit path.</summary>
    public void SetSpeedForTest(float value)
    {
        _speed.Value = value;
    }

    /// <summary>Test hook: press Play/Pause.</summary>
    public void TogglePlayForTest() => TogglePlay();

    /// <summary>Test hook: press one of the panel buttons by node name.</summary>
    public void PressForTest(string name)
    {
        if (GetNodeOrNull<Button>(name) is { } button)
        {
            button.EmitSignal(BaseButton.SignalName.Pressed);
        }
    }

    /// <summary>Test hook: screen point on the seek ruler for a given time.</summary>
    public Vector2 RulerPointForTest(float time) =>
        _timeline.GetGlobalTransformWithCanvas().Origin + new Vector2(XAt(time), RulerBottom * 0.5f);

    /// <summary>Test hook: screen point on a note tick in the note lane.</summary>
    public Vector2 TickPointForTest(int index)
    {
        Chart chart = _music.Chart!;

        return _timeline.GetGlobalTransformWithCanvas().Origin +
               new Vector2(XAt(chart.Notes[index].Time), (NoteTop + NoteBottom) * 0.5f);
    }

    /// <summary>Test hook: screen point in the middle of a block lane at a given time.</summary>
    public Vector2 BlockPointForTest(int lane, float time) =>
        _timeline.GetGlobalTransformWithCanvas().Origin +
        new Vector2(XAt(time), LaneTop(lane) + LaneHeight(lane) * 0.5f);

    /// <summary>Test hook: how many block lanes are currently visible (4..12).</summary>
    public int VisibleBlockLanesForTest => _visibleBlockLanes;

    /// <summary>Test hook: viewport point of a boss cue's playfield marker.</summary>
    public Vector2 BossGizmoPointForTest(BossCue cue) =>
        new(FieldOrigin.X + cue.X * FieldSize.X, FieldOrigin.Y + cue.Y * FieldSize.Y);

    /// <summary>Test hook: whether the pattern text editor panel is open.</summary>
    public bool PatternPanelVisibleForTest => _patternPanel.Visible;

    /// <summary>Test hook: the selected block's index (-1 when none).</summary>
    public int SelectedBlockIndexForTest => _selectedBlock;

    /// <summary>Test hook: number of blocks in the shift-click multi-selection.</summary>
    public int PickedBlockCountForTest => _pickedBlocks.Count;

    /// <summary>Test hook: number of notes in the multi-selection.</summary>
    public int PickedNoteCountForTest => _pickedNotes.Count;

    /// <summary>Test hook: timeline-local point converted to viewport coordinates.</summary>
    public Vector2 TimelinePointForTest(float localX, float localY) =>
        _timeline.GetGlobalTransformWithCanvas().Origin + new Vector2(localX, localY);

    /// <summary>Test hook: viewport point in the middle of the note lane at a given time.</summary>
    public Vector2 NoteLanePointForTest(float time) =>
        TimelinePointForTest(XAt(time), (NoteTop + NoteBottom) * 0.5f);

    /// <summary>Test hook: viewport point in the middle of the boss lane at a given time.</summary>
    public Vector2 BossLanePointForTest(float time) =>
        TimelinePointForTest(XAt(time), (BossLaneTop + BossLaneBottom) * 0.5f);

    /// <summary>Test hook: whether a block lane is occupied at a timeline-local x.</summary>
    public bool BlockHitAtLocalForTest(int lane, float localX)
    {
        Chart? chart = _music.Chart;
        return chart != null && BlockAt(chart, lane, localX, out _, out _) >= 0;
    }

    /// <summary>Test hook: whether a note is currently highlighted (selected or picked).</summary>
    public bool IsNoteHighlightedForTest(int index)
    {
        Chart? chart = _music.Chart;

        if (chart == null || index < 0 || index >= chart.Notes.Count)
        {
            return false;
        }

        return index == _selected || _pickedNotes.Contains(chart.Notes[index]);
    }

    /// <summary>Test hook: whether a block is currently selected or shift-picked.</summary>
    public bool IsBlockHighlightedForTest(int index)
    {
        Chart? chart = _music.Chart;

        if (chart == null || index < 0 || index >= chart.Blocks.Count)
        {
            return false;
        }

        return index == _selectedBlock || _pickedBlocks.Contains(chart.Blocks[index]);
    }

    /// <summary>Test hook: select a block without a mouse click (-1 clears the selection).</summary>
    public void SelectBlockForTest(int index)
    {
        Chart? chart = _music.Chart;

        if (chart == null || index >= chart.Blocks.Count)
        {
            return;
        }

        if (index < -1)
        {
            return;
        }

        _pickedBlocks.Clear();
        _pickedNotes.Clear();
        _selected = -1;
        _selectedBlock = index;
        RefreshAll();
        _timeline.QueueRedraw();
    }

    /// <summary>Test hook: the note kind under a given index, for click verification.</summary>
    public string KindAtForTest(int index) =>
        _music.Chart != null && index >= 0 && index < _music.Chart.Notes.Count
            ? _music.Chart.Notes[index].KindName
            : "none";

    /// <summary>Playhead: the scrub position while paused, the chart clock while playing.</summary>
    public float Playhead => _music.EditorClock ?? (float)_music.Player.Clock;

    public override void _Ready()
    {
        _timeline = GetNode<Control>("Timeline");
        _gizmo = GetNode<Control>("Gizmo");
        _back = GetNode<CanvasLayer>("../EditorBack");
        _header = GetNode<Label>("Header");
        _songLabel = GetNode<Label>("SongLabel");
        _timeLabel = GetNode<Label>("TimeLabel");
        _selectionLabel = GetNode<Label>("SelectionLabel");
        _status = GetNode<Label>("Status");
        _zoomLabel = GetNode<Label>("ZoomLabel");

        _kind = GetNode<OptionButton>("Kind");
        _aim = GetNode<OptionButton>("Aim");
        _sprite = GetNode<OptionButton>("Sprite");
        _colour = GetNode<OptionButton>("Colour");
        _time = GetNode<SpinBox>("Time");
        _count = GetNode<SpinBox>("Count");
        _speed = GetNode<SpinBox>("Speed");
        _spread = GetNode<SpinBox>("Spread");
        _angle = GetNode<SpinBox>("Angle");
        _posX = GetNode<SpinBox>("PosX");
        _posY = GetNode<SpinBox>("PosY");
        _curve = GetNode<SpinBox>("Curve");
        _life = GetNode<SpinBox>("Life");
        _width = GetNode<SpinBox>("Width");

        _play = GetNode<Button>("PlayButton");
        _start = GetNode<Button>("StartButton");
        _add = GetNode<Button>("AddButton");
        _copy = GetNode<Button>("CopyButton");
        _delete = GetNode<Button>("DeleteButton");
        _validate = GetNode<Button>("ValidateButton");
        _save = GetNode<Button>("SaveButton");
        _regen = GetNode<Button>("RegenButton");
        _close = GetNode<Button>("CloseButton");
        _zoomIn = GetNode<Button>("ZoomIn");
        _zoomOut = GetNode<Button>("ZoomOut");
        _speedButton = GetNode<Button>("SpeedButton");
        _specButton = GetNode<Button>("SpecButton");
        _patternPick = GetNode<OptionButton>("PatternPick");
        _addBlock = GetNode<Button>("AddBlock");
        _patternButton = GetNode<Button>("PatternButton");
        _versionPick = GetNode<OptionButton>("VersionPick");
        _saveVer = GetNode<Button>("SaveVerButton");
        _loadVer = GetNode<Button>("LoadVerButton");
        _importButton = GetNode<Button>("ImportButton");
        _importDialog = GetNode<FileDialog>("ImportDialog");

        _patternPanel = GetNode<Control>("PatternPanel");
        _patternTitle = GetNode<Label>("PatternPanel/PatternTitle");
        _patternHint = GetNode<Label>("PatternPanel/PatternHint");
        _patternPickEdit = GetNode<OptionButton>("PatternPanel/PatternPickEdit");
        _patternCode = GetNode<CodeEdit>("PatternPanel/PatternCode");
        _patternApply = GetNode<Button>("PatternPanel/PatternApplyButton");
        _patternCode.SyntaxHighlighter = BuildHighlighter();

        _bossPanel = GetNode<Control>("BossPanel");
        _bossCuePick = GetNode<OptionButton>("BossPanel/BossCuePick");
        _bossModePick = GetNode<OptionButton>("BossPanel/BossModePick");
        _bossSpritePick = GetNode<OptionButton>("BossPanel/BossSpritePick");
        _bossSpritePath = GetNode<LineEdit>("BossPanel/BossSpritePath");
        _bossSpriteFps = GetNode<SpinBox>("BossPanel/BossSpriteFps");
        _bossSpriteScale = GetNode<SpinBox>("BossPanel/BossSpriteScale");
        _bossPatrolX = GetNode<SpinBox>("BossPanel/BossPatrolX");
        _bossPatrolY = GetNode<SpinBox>("BossPanel/BossPatrolY");
        _bossPatrolAmpX = GetNode<SpinBox>("BossPanel/BossPatrolAmpX");
        _bossPatrolAmpY = GetNode<SpinBox>("BossPanel/BossPatrolAmpY");
        _bossPatrolFreqX = GetNode<SpinBox>("BossPanel/BossPatrolFreqX");
        _bossPatrolFreqY = GetNode<SpinBox>("BossPanel/BossPatrolFreqY");
        _bossSpeed = GetNode<SpinBox>("BossPanel/BossSpeed");
        _bossTime = GetNode<SpinBox>("BossPanel/BossTime");
        _bossDelete = GetNode<Button>("BossPanel/BossDelete");
        _bossModePick.AddItem("Patrol");
        _bossModePick.AddItem("Stay");
        _bossModePick.AddItem("Move");
        _bossSpritePick.AddItem("Auto (by song)");
        _bossSpritePick.AddItem("Cirno");
        _bossSpritePick.AddItem("Hina");
        _bossSpritePick.AddItem("Kurumi");
        _bossSpritePick.AddItem("Scuttle");
        _bossSpritePick.AddItem("Custom...");

        _libraryPanel = GetNode<Control>("LibraryPanel");
        _libList = GetNode<ItemList>("LibraryPanel/LibList");
        _libSearch = GetNode<LineEdit>("LibraryPanel/LibSearch");
        _libDesc = GetNode<Label>("LibraryPanel/LibDesc");
        for (int i = 0; i < _libColours.Length; i++)
        {
            _libColours[i] = GetNode<ColorPickerButton>($"LibraryPanel/LibColor{i + 1}");
        }

        _timeline.GuiInput += OnTimelineInput;
        _timeline.Draw += OnTimelineDraw;
        _gizmo.Draw += OnGizmoDraw;
        _kind.ItemSelected += _ => OnKindChanged();
        _aim.ItemSelected += _ => OnAimChanged();
        _sprite.ItemSelected += _ => OnSpriteChanged();
        _colour.ItemSelected += _ => OnColourChanged();

        _time.ValueChanged += OnSpinChanged;
        _count.ValueChanged += OnSpinChanged;
        _speed.ValueChanged += OnSpinChanged;
        _spread.ValueChanged += OnSpinChanged;
        _angle.ValueChanged += OnSpinChanged;
        _posX.ValueChanged += OnSpinChanged;
        _posY.ValueChanged += OnSpinChanged;
        _curve.ValueChanged += OnSpinChanged;
        _life.ValueChanged += OnSpinChanged;
        _width.ValueChanged += OnSpinChanged;

        _play.Pressed += TogglePlay;
        _start.Pressed += () => SeekTo(0f);
        _add.Pressed += AddNote;
        _copy.Pressed += DuplicateNote;
        _delete.Pressed += DeleteNote;
        _validate.Pressed += ValidateChart;
        _save.Pressed += SaveChartNow;
        _regen.Pressed += () =>
        {
            if (!_music.CanRegenerate)
            {
                SetStatus("regenerate needs an analysed track (this one has a chart)");
                return;
            }

            _music.RegenerateChart();
            _selected = _music.Chart?.NearestIndex(Playhead) ?? -1;
            SyncChartWatch();
            SetStatus("regenerated from the audio");
        };
        _close.Pressed += StartTestFromPlayhead;
        _zoomIn.Pressed += () => Zoom(0.5f);
        _zoomOut.Pressed += () => Zoom(-0.5f);
        _speedButton.Pressed += CycleSpeed;
        _specButton.Pressed += CycleSpectrum;
        _addBlock.Pressed += AddBlockAtPlayhead;
        _patternButton.Pressed += OpenPatternPanel;
        _saveVer.Pressed += () => SaveVersion();
        _loadVer.Pressed += LoadSelectedVersion;
        _importButton.Pressed += () => _importDialog.PopupCentered(new Vector2I(620, 420));
        _importDialog.FileSelected += OnImportFile;

        _patternCode.CodeCompletionRequested += OnCompletionRequested;
        _patternCode.TextChanged += () => _patternHint.Text = "modified - Ctrl+Enter or Apply to recompile";
        _patternPickEdit.ItemSelected += _ => LoadPatternIntoEditor();
        GetNode<Button>("PatternPanel/PatternCloseButton").Pressed += ClosePatternPanel;
        GetNode<Button>("PatternPanel/PatternNewButton").Pressed += NewPattern;

        GetNode<Button>("BossButton").Pressed += OpenBossPanel;
        GetNode<Button>("BossPanel/BossCloseButton").Pressed += CloseBossPanel;
        GetNode<Button>("BossPanel/BossAddPatrol").Pressed += () => AddBossCueAtPlayhead(BossCueKind.Patrol);
        GetNode<Button>("BossPanel/BossAddStay").Pressed += () => AddBossCueAtPlayhead(BossCueKind.Stay);
        GetNode<Button>("BossPanel/BossAddMove").Pressed += () => AddBossCueAtPlayhead(BossCueKind.Move);
        _bossDelete.Pressed += DeleteSelectedBossCue;
        _bossCuePick.ItemSelected += _ => OnBossCuePicked();
        _bossModePick.ItemSelected += _ => OnBossModeChanged();
        _bossSpritePick.ItemSelected += _ => OnBossSpriteChanged();
        _bossSpritePath.TextSubmitted += _ => ApplyBossCustomSprite();
        _bossSpritePath.FocusExited += ApplyBossCustomSprite;
        _bossSpriteFps.ValueChanged += OnBossSpriteFpsChanged;
        _bossSpriteScale.ValueChanged += OnBossSpriteScaleChanged;
        _bossPatrolX.ValueChanged += OnBossPatrolSpinChanged;
        _bossPatrolY.ValueChanged += OnBossPatrolSpinChanged;
        _bossPatrolAmpX.ValueChanged += OnBossPatrolSpinChanged;
        _bossPatrolAmpY.ValueChanged += OnBossPatrolSpinChanged;
        _bossPatrolFreqX.ValueChanged += OnBossPatrolSpinChanged;
        _bossPatrolFreqY.ValueChanged += OnBossPatrolSpinChanged;
        _bossSpeed.ValueChanged += OnBossSpinChanged;
        _bossTime.ValueChanged += OnBossSpinChanged;

        GetNode<Button>("LibraryButton").Pressed += OpenLibraryPanel;
        _libSearch.TextChanged += _ => OnLibrarySearchChanged();
        _libList.ItemSelected += OnLibraryItemSelected;
        _libList.ItemActivated += _ => AddLibraryPatternToChart();
        GetNode<Button>("LibraryPanel/LibAddButton").Pressed += AddLibraryPatternToChart;
        GetNode<Button>("LibraryPanel/LibCloseButton").Pressed += CloseLibraryPanel;

        Visible = false;
        ResetStatusHint();
    }

    // ---------------------------------------------------------------------
    // Open / close
    // ---------------------------------------------------------------------

    public void Open()
    {
        if (Active)
        {
            return;
        }

        Active = true;
        Visible = true;
        _back.Visible = true;
        _game.Hud.Visible = false;

        Spectrum? spec = _music.Spectrum;
        GD.Print($"EDITOR spectrum frames={(spec?.Frames ?? -1)} fps={(spec?.Fps ?? 0)} " +
                 $"monoPeak={(spec == null ? 0f : spec.Peak(0)):0.00}");

        _music.EditorClock ??= (float)_music.Player.Clock;
        _music.EditorPaused = true;
        _music.PlaybackSpeed = 1f;
        _speedButton.Text = "1x";

        // Make room for the lanes: the playfield is drawn at half size in the corner.
        _game.Playfield.Scale = new Vector2(FieldScale, FieldScale);
        _game.Playfield.Position = FieldOrigin;

        _viewCentre = Playhead;
        _selected = -1;
        _selectedBlock = -1;
        _pickedNotes.Clear();
        _pickedBlocks.Clear();
        _undo.Clear();
        _redo.Clear();
        _blockIdSerial = _music.Chart?.Blocks.Count ?? 0;
        _patternPanel.Visible = false;
        _bossPanel.Visible = false;
        _libraryPanel.Visible = false;
        _editingPattern = null;
        _selectedBossCue = -1;
        _draggingBoss = false;
        _bossCueDragIndex = -1;
        _bossCueDragMoved = false;
        _marqueePending = false;
        _marqueeActive = false;
        _draggingTimeline = false;
        _draggingMarker = false;
        RefreshPatternList();
        RefreshPatternEditorList();
        RefreshBossPanelList();
        RefreshVersionList();

        // If the chart file changed on disk while the editor was closed, pick it up
        // right away; otherwise just remember the current file state.
        bool hadWatch = _watchedPath.Length > 0 || _watchedStamp.Length > 0;

        if (hadWatch && CheckChartFileChanged())
        {
            return;
        }

        SyncChartWatch();
        SetStatus(_music.HasChart ? "press Play (space) to preview from here" : "no chart for this track");
        RefreshAll();
    }

    public void Close()
    {
        if (!Active)
        {
            return;
        }

        Active = false;
        Visible = false;
        _back.Visible = false;
        _game.Hud.Visible = true;
        _music.EditorClock = null;
        _music.EditorPaused = false;

        // Never leave the game playing at an editing speed.
        _music.PlaybackSpeed = 1f;
        _speedButton.Text = "1x";
        _marqueePending = false;
        _marqueeActive = false;
        _draggingMarker = false;
        _draggingTimeline = false;
        _game.Playfield.Scale = Vector2.One;
        _game.Playfield.Position = Vector2.Zero;

        _timeline.QueueRedraw();
    }

    // ---------------------------------------------------------------------
    // Transport
    // ---------------------------------------------------------------------

    private void TogglePlay()
    {
        if (_music.EditorPaused)
        {
            // Resume audio first so the seek lands on a running stream, then hand
            // the clock back to the audio: the chart cursor is already at the scrub
            // position, so the patterns there are the first ones to fire.
            float time = Playhead;
            _music.EditorPaused = false;
            _music.Seek(time);
            _music.EditorClock = null;
            SetStatus($"playing from {time:0.00}s");
        }
        else
        {
            // Freeze on the audio position, not on a stale chart clock.
            _music.EditorClock = _music.AudioPosition;
            _music.EditorPaused = true;
            SetStatus("paused");
        }

        RefreshTransport();
    }

    /// <summary>
    /// Moves the play head. While paused the editor owns the clock; while playing the
    /// audio does, so scrubbing mid-playback simply jumps the song and keeps going.
    /// </summary>
    private void SeekTo(float time)
    {
        float duration = _music.Analysis?.Duration ?? 600f;
        time = Math.Clamp(time, 0f, duration);

        bool playing = !_music.EditorPaused;

        _music.Seek(time);
        _music.EditorClock = playing ? null : time;

        // A seek starts from an empty field, so the old time's bullets do not linger
        // over the new position.
        _game.Bullets.ClearAll();
        _game.Lasers.Clear();
        _game.Fx.Clear();

        _viewCentre = time;
        _timeline.QueueRedraw();
        RefreshTransport();
        RefreshAll();
    }

    private void Zoom(float delta)
    {
        _viewSeconds = Math.Clamp(_viewSeconds + delta, 3f, 60f);
        _zoomLabel.Text = $"{_viewSeconds:0.#}s window";
        _timeline.QueueRedraw();
    }

    private static readonly float[] Speeds = { 1f, 0.75f, 0.5f, 0.25f };

    private void CycleSpectrum()
    {
        _specChannel = (_specChannel + 1) % 3;
        _specButton.Text = _specChannel switch { 0 => "MONO", 1 => "L", _ => "R" };
        _timeline.QueueRedraw();
    }

    /// <summary>Cycles 1x / 3/4x / 1/2x / 1/4x; the chart clock follows the audio.</summary>
    private void CycleSpeed()
    {
        int index = Array.IndexOf(Speeds, _music.PlaybackSpeed);

        if (index < 0)
        {
            index = 0;
        }

        float speed = Speeds[(index + 1) % Speeds.Length];
        _music.PlaybackSpeed = speed;
        _speedButton.Text = $"{speed:0.##}x";
        SetStatus($"playback {speed:0.##}x");
    }

    private void RefreshTransport()
    {
        bool playing = !_music.EditorPaused && _music.State == MusicState.Playing;
        _play.Text = playing ? "Pause" : "Play";
        _timeLabel.Text = $"{Playhead:0.000}s";
        _zoomLabel.Text = $"{_viewSeconds:0.#}s window";

        TimeSpan span = TimeSpan.FromSeconds(Math.Max(0f, Playhead));
        _header.Text = $"CHART EDITOR   {span:mm\\:ss\\.ff}";
    }

    // ---------------------------------------------------------------------
    // Per-frame refresh
    // ---------------------------------------------------------------------

    public override void _Process(double delta)
    {
        if (!Active)
        {
            return;
        }

        _watchTimer += (float)delta;

        if (_watchTimer >= WatchInterval)
        {
            _watchTimer = 0f;
            CheckChartFileChanged();
        }

        Chart? chart = _music.Chart;

        if (chart == null)
        {
            _selectionLabel.Text = "no chart for this track";
            _songLabel.Text = _music.SongName;
            return;
        }

        if (_statusAge < 4f)
        {
            _statusAge += (float)delta;
            _status.Modulate = new Color(1, 1, 1, Math.Clamp(1.6f - _statusAge / 4f, 0f, 1f));

            if (_statusAge >= 4f)
            {
                ResetStatusHint();
            }
        }

        float head = Playhead;
        float half = _viewSeconds * 0.5f;

        if (!_music.EditorPaused || MathF.Abs(head - _viewCentre) > half * 0.85f)
        {
            _viewCentre = head;
        }

        if (_selected >= chart.Notes.Count)
        {
            _selected = chart.Notes.Count - 1;
        }

        _songLabel.Text = $"{chart.Name}   {chart.Notes.Count.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} notes";

        SyncVisibleBlockLanes();
        RefreshTransport();
        RefreshFields(chart);
        _timeline.QueueRedraw();
        _gizmo.QueueRedraw();
    }

    // ---------------------------------------------------------------------
    // Property binding
    // ---------------------------------------------------------------------

    private ChartNote? SelectedNote(Chart? chart = null)
    {
        chart ??= _music.Chart;

        if (chart == null || _selected < 0 || _selected >= chart.Notes.Count)
        {
            return null;
        }

        return chart.Notes[_selected];
    }

    private void RefreshFields(Chart chart)
    {
        ChartNote? note = SelectedNote(chart);
        bool enabled = note != null;

        foreach (Control control in new Control[]
                 {
                     _kind, _aim, _sprite, _colour, _time, _count, _speed, _spread,
                     _angle, _posX, _posY, _curve, _life, _width,
                 })
        {
            switch (control)
            {
                case SpinBox spin:
                    spin.Editable = enabled;
                    break;
                case OptionButton option:
                    option.Disabled = !enabled;
                    break;
            }
        }

        _copy.Disabled = !enabled && _pickedNotes.Count == 0 && _pickedBlocks.Count == 0;
        _delete.Disabled = !enabled && _selectedBlock < 0
                           && _pickedNotes.Count == 0 && _pickedBlocks.Count == 0;

        if (note == null)
        {
            _selectionLabel.Text = $"no note selected  (#{chart.Notes.Count})";
            return;
        }

        _selectionLabel.Text = $"note {_selected + 1} / {chart.Notes.Count}   {note.KindName}";

        _binding = true;

        _kind.Selected = Math.Max(0, Array.IndexOf(Kinds, note.KindName));
        _aim.Selected = note.AimPlayer ? 1 : 0;
        _sprite.Selected = Math.Max(0, Array.IndexOf(Protos, note.Proto));
        _colour.Selected = Math.Max(0, Array.FindIndex(Colours, c => Close(c.Colour, note.ColorValue)));

        _time.Value = note.Time;
        _count.Value = note.Count;
        _speed.Value = note.Speed;
        _spread.Value = note.Spread;
        _angle.Value = note.Angle;
        _posX.Value = note.X;
        _posY.Value = note.Y;
        _curve.Value = note.Curve;
        _life.Value = note.Life;
        _width.Value = note.Width;

        _binding = false;
    }

    private static bool Close(Color a, Color b) =>
        Math.Abs(a.R - b.R) < 0.02f && Math.Abs(a.G - b.G) < 0.02f && Math.Abs(a.B - b.B) < 0.02f;

    // ---------------------------------------------------------------------
    // Undo / redo (snapshots of the notes and blocks)
    // ---------------------------------------------------------------------

    private sealed class Snapshot
    {
        public readonly List<ChartNote> Notes = new();
        public readonly List<ChartBlock> Blocks = new();
        public readonly List<ChartScript.Pattern> Patterns = new();
        public readonly List<BossCue> BossCues = new();
        public readonly List<ChartRelease> Releases = new();
        public string BossSprite = string.Empty;
        public float BossSpriteFps = Chart.DefaultBossSpriteFps;
        public float BossSpriteScale;
    }

    private static ChartScript.Pattern CopyPattern(ChartScript.Pattern pattern)
    {
        var copy = new ChartScript.Pattern { Name = pattern.Name };
        copy.Lines.AddRange(pattern.Lines);

        foreach ((string key, string value) in pattern.Fields)
        {
            copy.Fields[key] = value;
        }

        return copy;
    }

    private readonly List<Snapshot> _undo = new();
    private readonly List<Snapshot> _redo = new();
    private int _blockIdSerial;

    private void PushUndo()
    {
        Chart? chart = _music.Chart;

        if (chart == null)
        {
            return;
        }

        _undo.Add(Capture(chart));

        if (_undo.Count > 100)
        {
            _undo.RemoveAt(0);
        }

        _redo.Clear();
    }

    private static Snapshot Capture(Chart chart)
    {
        var snapshot = new Snapshot
        {
            BossSprite = chart.BossSprite,
            BossSpriteFps = chart.BossSpriteFps,
            BossSpriteScale = chart.BossSpriteScale,
        };

        foreach (ChartNote note in chart.Notes)
        {
            snapshot.Notes.Add(note.Clone());
        }

        foreach (ChartBlock block in chart.Blocks)
        {
            snapshot.Blocks.Add(CopyBlock(block));
        }

        foreach (ChartScript.Pattern pattern in chart.Patterns)
        {
            snapshot.Patterns.Add(CopyPattern(pattern));
        }

        foreach (BossCue cue in chart.BossCues)
        {
            snapshot.BossCues.Add(cue.Clone());
        }

        foreach (ChartRelease release in chart.Releases)
        {
            snapshot.Releases.Add(release.Clone());
        }

        return snapshot;
    }

    private static ChartBlock CopyBlock(ChartBlock block) => new()
    {
        Start = block.Start,
        End = block.End,
        Pattern = block.Pattern,
        Lane = block.Lane,
        Id = block.Id,
    };

    private void Undo()
    {
        if (_undo.Count == 0 || _music.Chart is not { } chart)
        {
            return;
        }

        _redo.Add(Capture(chart));
        Snapshot snapshot = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        Restore(chart, snapshot);
        SetStatus("undo");
    }

    private void Redo()
    {
        if (_redo.Count == 0 || _music.Chart is not { } chart)
        {
            return;
        }

        _undo.Add(Capture(chart));
        Snapshot snapshot = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        Restore(chart, snapshot);
        SetStatus("redo");
    }

    private void Restore(Chart chart, Snapshot snapshot)
    {
        chart.Notes.Clear();

        foreach (ChartNote note in snapshot.Notes)
        {
            chart.Notes.Add(note.Clone());
        }

        chart.Blocks.Clear();

        foreach (ChartBlock block in snapshot.Blocks)
        {
            chart.Blocks.Add(CopyBlock(block));
        }

        chart.Patterns.Clear();

        foreach (ChartScript.Pattern pattern in snapshot.Patterns)
        {
            chart.Patterns.Add(CopyPattern(pattern));
        }

        chart.BossCues.Clear();

        foreach (BossCue cue in snapshot.BossCues)
        {
            chart.BossCues.Add(cue.Clone());
        }

        chart.Releases.Clear();

        foreach (ChartRelease release in snapshot.Releases)
        {
            chart.Releases.Add(release.Clone());
        }

        chart.BossSprite = snapshot.BossSprite;
        chart.BossSpriteFps = snapshot.BossSpriteFps;
        chart.BossSpriteScale = snapshot.BossSpriteScale;
        chart.Sort();
        _pickedNotes.Clear();
        _pickedBlocks.Clear();
        _selected = -1;
        _selectedBlock = -1;
        _selectedBossCue = -1;
        _music.MarkChartEdited();
        _music.Player.Seek(Playhead);
        RefreshPatternList();
        RefreshPatternEditorList();
        RefreshBossPanelList();

        if (_patternPanel.Visible)
        {
            LoadPatternIntoEditor();
        }

        RefreshAll();
        _timeline.QueueRedraw();
    }

    // ---------------------------------------------------------------------
    // Property edits (apply to the whole shift-selection)
    // ---------------------------------------------------------------------

    private List<ChartNote> EditTargets()
    {
        var targets = new List<ChartNote>();

        if (_pickedNotes.Count > 0)
        {
            targets.AddRange(_pickedNotes);
        }

        if (SelectedNote() is { } primary && !targets.Contains(primary))
        {
            targets.Add(primary);
        }

        return targets;
    }

    private void OnSpinChanged(double value)
    {
        ChartNote? primary = SelectedNote();

        if (_binding || primary == null)
        {
            return;
        }

        PushUndo();

        // Time is moved by the same delta for every selected note, so their spacing
        // is kept; everything else is set to the same value on all of them.
        float delta = (float)_time.Value - primary.Time;

        foreach (ChartNote target in EditTargets())
        {
            if (Math.Abs(delta) > 0.00001f)
            {
                target.Time = Math.Max(0f, target.Time + delta);
            }

            target.Count = (int)_count.Value;
            target.Speed = (float)_speed.Value;
            target.Spread = (float)_spread.Value;
            target.Angle = (float)_angle.Value;
            target.X = (float)_posX.Value;
            target.Y = (float)_posY.Value;
            target.Curve = (float)_curve.Value;
            target.Life = (float)_life.Value;
            target.Width = (float)_width.Value;
        }

        Edited();
    }

    private void OnKindChanged()
    {
        if (_binding || SelectedNote() == null)
        {
            return;
        }

        PushUndo();
        NoteKind kind = ChartNote.ParseKind(Kinds[Math.Clamp(_kind.Selected, 0, Kinds.Length - 1)]);

        foreach (ChartNote target in EditTargets())
        {
            target.Kind = kind;
        }

        Edited();
    }

    private void OnAimChanged()
    {
        if (_binding || SelectedNote() == null)
        {
            return;
        }

        PushUndo();
        bool aim = _aim.Selected == 1;

        foreach (ChartNote target in EditTargets())
        {
            target.AimPlayer = aim;
        }

        Edited();
    }

    private void OnSpriteChanged()
    {
        if (_binding || SelectedNote() == null)
        {
            return;
        }

        PushUndo();
        string proto = Protos[Math.Clamp(_sprite.Selected, 0, Protos.Length - 1)];

        foreach (ChartNote target in EditTargets())
        {
            target.Proto = proto;
        }

        Edited();
    }

    private void OnColourChanged()
    {
        if (_binding || SelectedNote() == null)
        {
            return;
        }

        PushUndo();
        Color colour = Colours[Math.Clamp(_colour.Selected, 0, Colours.Length - 1)].Colour;

        foreach (ChartNote target in EditTargets())
        {
            target.ColorValue = colour;
        }

        Edited();
    }

    /// <summary>Sorts after a time change and keeps the same note selected.</summary>
    private void Edited()
    {
        Chart? chart = _music.Chart;
        ChartNote? note = SelectedNote(chart);

        if (chart == null || note == null)
        {
            return;
        }

        chart.Sort();
        _selected = chart.Notes.IndexOf(note);

        _music.MarkChartEdited();
        _music.Player.Seek(Playhead);
        _timeline.QueueRedraw();
    }

    // ---------------------------------------------------------------------
    // Note actions
    // ---------------------------------------------------------------------

    private void AddNote()
    {
        Chart? chart = _music.Chart;

        if (chart == null)
        {
            return;
        }

        PushUndo();

        ChartNote note = SelectedNote(chart)?.Clone() ?? new ChartNote
        {
            Kind = NoteKind.Ring,
            Count = 12,
            Speed = 1.2f,
            ColorValue = Palette.Pink,
            Proto = "ball",
        };

        note.Time = chart.Quantise(Playhead, 0.25f);
        chart.Notes.Add(note);
        chart.Sort();
        _selected = chart.Notes.IndexOf(note);
        Edited();
        SetStatus("note added at the play head");
    }

    private void DuplicateNote()
    {
        Chart? chart = _music.Chart;

        if (chart == null)
        {
            return;
        }

        PushUndo();

        // Group duplicate: everything shift-picked is copied right after the group.
        if (_pickedNotes.Count > 0 || _pickedBlocks.Count > 0)
        {
            float min = float.MaxValue;
            float max = float.MinValue;

            foreach (ChartNote note in _pickedNotes)
            {
                min = Math.Min(min, note.Time);
                max = Math.Max(max, note.Time);
            }

            foreach (ChartBlock block in _pickedBlocks)
            {
                min = Math.Min(min, block.Start);
                max = Math.Max(max, block.End);
            }

            float span = Math.Max(0.1f, max - min);
            float delta = Math.Max(chart.BeatSeconds * 2f,
                MathF.Ceiling(span / chart.BeatSeconds) * chart.BeatSeconds);

            var newNotes = new List<ChartNote>();

            foreach (ChartNote note in _pickedNotes)
            {
                ChartNote copy = note.Clone();
                copy.Time += delta;
                // A copy taken out of a block is a free note: the block would otherwise
                // overwrite it on its next recompile.
                copy.Block = string.Empty;
                chart.Notes.Add(copy);
                newNotes.Add(copy);
            }

            var newBlocks = new List<ChartBlock>();

            foreach (ChartBlock block in _pickedBlocks)
            {
                var copy = new ChartBlock
                {
                    Start = block.Start + delta,
                    End = block.End + delta,
                    Pattern = block.Pattern,
                    Lane = block.Lane,
                    Id = $"b{++_blockIdSerial}",
                };

                chart.Blocks.Add(copy);
                ChartScript.CompileBlock(chart, copy);
                newBlocks.Add(copy);
            }

            chart.Sort();
            _pickedNotes.Clear();
            _pickedNotes.UnionWith(newNotes);
            _pickedBlocks.Clear();
            _pickedBlocks.UnionWith(newBlocks);
            _selectedBlock = newBlocks.Count > 0 ? chart.Blocks.IndexOf(newBlocks[^1]) : -1;
            _selected = newNotes.Count > 0 ? chart.Notes.IndexOf(newNotes[^1]) : -1;
            _music.MarkChartEdited();
            _music.Player.Seek(Playhead);
            SetStatus($"duplicated {newNotes.Count} note(s), {newBlocks.Count} block(s) " +
                      $"by +{delta:0.00}s");
            _timeline.QueueRedraw();
            return;
        }

        if (SelectedNote(chart) is not { } source)
        {
            return;
        }

        ChartNote single = source.Clone();
        single.Time = chart.Quantise(source.Time + chart.BeatSeconds * 0.5f, 0.25f);
        chart.Notes.Add(single);
        chart.Sort();
        _selected = chart.Notes.IndexOf(single);
        Edited();
        SetStatus("note duplicated");
    }

    private void DeleteNote()
    {
        Chart? chart = _music.Chart;

        if (chart == null)
        {
            return;
        }

        PushUndo();

        if (_pickedNotes.Count > 0 || _pickedBlocks.Count > 0)
        {
            int removed = 0;

            foreach (ChartNote note in _pickedNotes)
            {
                if (note.Block.Length == 0 && chart.Notes.Remove(note))
                {
                    removed++;
                }
            }

            foreach (ChartBlock block in _pickedBlocks)
            {
                chart.Notes.RemoveAll(note => note.Block == block.Id);
                chart.Blocks.Remove(block);
                removed++;
            }

            _pickedNotes.Clear();
            _pickedBlocks.Clear();
            _selectedBlock = -1;
            _selected = -1;
            chart.Sort();
            _music.MarkChartEdited();
            _music.Player.Seek(Playhead);
            SetStatus($"deleted {removed} picked item(s)");
            _timeline.QueueRedraw();
            return;
        }

        if (chart == null)
        {
            return;
        }

        if (_selectedBlock >= 0 && _selectedBlock < chart.Blocks.Count)
        {
            ChartBlock block = chart.Blocks[_selectedBlock];
            chart.Notes.RemoveAll(note => note.Block == block.Id);
            chart.Blocks.RemoveAt(_selectedBlock);
            _selectedBlock = -1;
            _music.MarkChartEdited();
            _music.Player.Seek(Playhead);
            SetStatus($"block '{block.Pattern}' deleted");
            _timeline.QueueRedraw();
            return;
        }

        if (SelectedBossCue(chart) is { } bossCue)
        {
            chart.BossCues.Remove(bossCue);
            _selectedBossCue = -1;
            MarkBossEdited();
            SetStatus("boss cue deleted");
            return;
        }

        if (SelectedNote(chart) == null)
        {
            return;
        }

        chart.Notes.RemoveAt(_selected);
        _selected = Math.Clamp(_selected - 1, 0, Math.Max(0, chart.Notes.Count - 1));
        Edited();
        SetStatus("note deleted");
    }

    private void ValidateChart()
    {
        if (_music.Chart == null)
        {
            SetStatus("no chart to validate");
            return;
        }

        // Validate the chart as edited: write it first so accepting the resulting
        // author score modifies the same file that was played.
        _music.SaveChart();
        SyncChartWatch();
        Close();
        _game.StartValidationRun();
    }

    /// <summary>
    /// Leaves the editor and immediately plays the chart from the current play head
    /// with a fresh 3 lives, in test mode (reset returns here, song end reopens the
    /// editor and no result/high score is recorded).
    /// </summary>
    private void StartTestFromPlayhead()
    {
        if (_music.Chart == null)
        {
            SetStatus("no chart to test");
            return;
        }

        _game.StartEditorTest(Playhead);
    }

    /// <summary>Shows a one-shot status message (used when returning from validation).</summary>
    public void ShowNotice(string text) => SetStatus(text);

    // ---------------------------------------------------------------------
    // Clipboard (Ctrl+C / Ctrl+X / Ctrl+V)
    // ---------------------------------------------------------------------

    /// <summary>Copies the shift-picked items (or the selected note / block) as a group.</summary>
    private void CopySelection()
    {
        Chart? chart = _music.Chart;

        if (chart == null)
        {
            return;
        }

        var notes = new List<ChartNote>();

        foreach (ChartNote picked in _pickedNotes)
        {
            notes.Add(picked.Clone());
        }

        if (SelectedNote(chart) is { } current && !_pickedNotes.Contains(current))
        {
            notes.Add(current.Clone());
        }

        var blocks = new List<ChartBlock>();

        foreach (ChartBlock picked in _pickedBlocks)
        {
            blocks.Add(CopyBlock(picked));
        }

        if (_selectedBlock >= 0 && _selectedBlock < chart.Blocks.Count)
        {
            ChartBlock selectedNow = chart.Blocks[_selectedBlock];

            if (!_pickedBlocks.Contains(selectedNow))
            {
                blocks.Add(CopyBlock(selectedNow));
            }
        }

        var bossCues = new List<BossCue>();

        if (SelectedBossCue(chart) is { } selectedCue)
        {
            bossCues.Add(selectedCue.Clone());
        }

        if (notes.Count == 0 && blocks.Count == 0 && bossCues.Count == 0)
        {
            SetStatus("nothing selected to copy");
            return;
        }

        float min = float.MaxValue;

        foreach (ChartNote note in notes)
        {
            min = Math.Min(min, note.Time);
        }

        foreach (ChartBlock block in blocks)
        {
            min = Math.Min(min, block.Start);
        }

        foreach (BossCue cue in bossCues)
        {
            min = Math.Min(min, cue.Time);
        }

        var clip = new ClipData();

        foreach (ChartNote note in notes)
        {
            ChartNote copy = note.Clone();
            copy.Time -= min;
            // Pasted copies are independent notes, never owned by the source block.
            copy.Block = string.Empty;
            clip.Notes.Add(copy);
        }

        foreach (ChartBlock block in blocks)
        {
            ChartBlock copy = CopyBlock(block);
            copy.Start -= min;
            copy.End -= min;
            clip.Blocks.Add(copy);
        }

        foreach (BossCue cue in bossCues)
        {
            BossCue copy = cue.Clone();
            copy.Time -= min;
            // Pasted cues are hand-placed, never owned by a pattern block.
            copy.Block = string.Empty;
            clip.BossCues.Add(copy);
        }

        _clipboard = clip;
        SetStatus($"copied {clip.Notes.Count} note(s), {clip.Blocks.Count} block(s), " +
                  $"{clip.BossCues.Count} boss cue(s) - Ctrl+V pastes at the play head");
    }

    private void CutSelection()
    {
        CopySelection();

        if (_clipboard != null)
        {
            DeleteNote();
            SetStatus("cut - Ctrl+V pastes at the play head");
        }
    }

    /// <summary>Pastes the clipboard at the play head, as its own selection.</summary>
    private void PasteClipboard()
    {
        Chart? chart = _music.Chart;

        if (chart == null || _clipboard == null)
        {
            SetStatus("clipboard is empty");
            return;
        }

        PushUndo();

        float at = Math.Max(0f, chart.Quantise(Playhead, 0.25f));
        var pastedNotes = new List<ChartNote>();
        var pastedBlocks = new List<ChartBlock>();
        var pastedBossCues = new List<BossCue>();

        foreach (ChartNote note in _clipboard.Notes)
        {
            ChartNote copy = note.Clone();
            copy.Time = at + note.Time;
            copy.Block = string.Empty;
            chart.Notes.Add(copy);
            pastedNotes.Add(copy);
        }

        foreach (ChartBlock block in _clipboard.Blocks)
        {
            var copy = new ChartBlock
            {
                Start = at + block.Start,
                End = at + block.End,
                Pattern = block.Pattern,
                Lane = block.Lane,
                Id = $"b{++_blockIdSerial}",
            };

            chart.Blocks.Add(copy);
            ChartScript.CompileBlock(chart, copy);
            pastedBlocks.Add(copy);
        }

        foreach (BossCue cue in _clipboard.BossCues)
        {
            BossCue copy = cue.Clone();
            copy.Time = at + cue.Time;
            copy.Block = string.Empty;
            chart.BossCues.Add(copy);
            pastedBossCues.Add(copy);
        }

        chart.Sort();
        _pickedNotes.Clear();
        _pickedNotes.UnionWith(pastedNotes);
        _pickedBlocks.Clear();
        _pickedBlocks.UnionWith(pastedBlocks);
        _selectedBlock = pastedBlocks.Count > 0 ? chart.Blocks.IndexOf(pastedBlocks[^1]) : -1;
        _selected = pastedNotes.Count > 0 ? chart.Notes.IndexOf(pastedNotes[^1]) : -1;
        _selectedBossCue = pastedBossCues.Count > 0 ? chart.BossCues.IndexOf(pastedBossCues[^1]) : -1;
        RefreshBossPanelList();
        _music.MarkChartEdited();
        _music.Player.Seek(Playhead);
        SetStatus($"pasted {pastedNotes.Count} note(s), {pastedBlocks.Count} block(s), " +
                  $"{pastedBossCues.Count} boss cue(s) at {at:0.00}s");
        RefreshAll();
        _timeline.QueueRedraw();
    }

    // ---------------------------------------------------------------------
    // Chart versions and importing
    // ---------------------------------------------------------------------

    /// <summary>Rebuilds the version list: main chart, then every saved version.</summary>
    private void RefreshVersionList()
    {
        string current = _music.ChartPath ?? string.Empty;
        string? previous = _versionPick.ItemCount > 0 && _versionPick.Selected >= 0
            ? _versionPick.GetItemText(_versionPick.Selected)
            : null;

        _versionPick.Clear();
        _versionPick.AddItem("main chart");
        _versionPick.SetItemMetadata(0, ChartStore.FindChartFile(_music.SongName) ?? string.Empty);
        int selected = 0;

        foreach ((int version, string path) in ChartStore.ListVersions(_music.SongName))
        {
            int index = _versionPick.ItemCount;
            string label = $"v{version}";
            _versionPick.AddItem(label);
            _versionPick.SetItemMetadata(index, path);

            if (string.Equals(path, current, StringComparison.OrdinalIgnoreCase)
                || previous == label)
            {
                selected = index;
            }
        }

        _versionPick.Selected = selected;
    }

    // ---------------------------------------------------------------------
    // Live reload from disk
    // ---------------------------------------------------------------------

    /// <summary>The chart file whose changes the editor is watching.</summary>
    private string WatchedChartPath()
    {
        string? path = _music.ChartPath;

        if (string.IsNullOrEmpty(path))
        {
            path = ChartStore.FindChartFile(_music.SongName);
        }

        return path ?? string.Empty;
    }

    /// <summary>Cheap change stamp: last write time + file length.</summary>
    private static string ChartFileStamp(string path)
    {
        if (path.Length == 0 || !System.IO.File.Exists(path))
        {
            return string.Empty;
        }

        try
        {
            var info = new System.IO.FileInfo(path);
            return $"{info.LastWriteTimeUtc.Ticks}:{info.Length}";
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    /// <summary>Remembers the current on-disk state as "ours", so own saves never reload.</summary>
    private void SyncChartWatch()
    {
        _watchedPath = WatchedChartPath();
        _watchedStamp = ChartFileStamp(_watchedPath);
        _watchTimer = 0f;
    }

    /// <summary>Test hook: run the disk check immediately instead of waiting for the poll.</summary>
    public void CheckExternalChangeForTest() => CheckChartFileChanged();

    /// <summary>
    /// Compares the watched chart file with the last seen stamp and reloads it when
    /// something else (VS Code, a script, a converter) saved a new version.
    /// </summary>
    private bool CheckChartFileChanged()
    {
        string path = WatchedChartPath();
        string stamp = ChartFileStamp(path);

        if (path == _watchedPath && stamp == _watchedStamp)
        {
            return false;
        }

        if (stamp.Length == 0)
        {
            // The file was deleted while open: keep playing the chart in memory.
            _watchedPath = path;
            _watchedStamp = stamp;
            return false;
        }

        return ReloadLive(path, stamp);
    }

    private bool ReloadLive(string path, string stamp)
    {
        float head = Playhead;
        bool wasPaused = _music.EditorPaused;
        bool loaded = _music.LoadChartPath(path);

        _watchedPath = path;
        _watchedStamp = stamp;
        _watchTimer = 0f;

        if (!loaded)
        {
            SetStatus($"live reload failed: {System.IO.Path.GetFileName(path)} (kept current chart)");
            return false;
        }

        _music.EditorPaused = wasPaused;

        // External edits replace the chart: old selections and undo history no longer
        // match it. The play head and playing/paused state are kept.
        _selected = -1;
        _selectedBlock = -1;
        _pickedNotes.Clear();
        _pickedBlocks.Clear();
        _undo.Clear();
        _redo.Clear();
        _blockIdSerial = _music.Chart?.Blocks.Count ?? 0;

        SeekTo(head);
        RefreshPatternList();
        RefreshPatternEditorList();
        RefreshVersionList();

        if (_patternPanel.Visible)
        {
            LoadPatternIntoEditor();
        }

        SetStatus($"reloaded {System.IO.Path.GetFileName(path)} live - {_music.Chart!.Notes.Count} notes");
        return true;
    }

    private void SaveChartNow()
    {
        string path = _music.SaveChart();
        SyncChartWatch();
        SetStatus("saved: " + path);
    }

    /// <summary>Test hook / button: save the current chart as the next version file.</summary>
    public string SaveVersionForTest() => SaveVersion();

    private string SaveVersion()
    {
        if (_music.Chart == null)
        {
            return string.Empty;
        }

        string path = _music.SaveChartVersion();
        RefreshVersionList();
        SyncChartWatch();
        SetStatus("saved version: " + System.IO.Path.GetFileName(path));
        return path;
    }

    private void LoadSelectedVersion()
    {
        if (_versionPick.ItemCount == 0 || _versionPick.Selected < 0)
        {
            return;
        }

        string path = _versionPick.GetItemMetadata(_versionPick.Selected).AsString();

        if (string.IsNullOrEmpty(path))
        {
            path = ChartStore.DefaultPath(_music.SongName);
        }

        if (!System.IO.File.Exists(path))
        {
            SetStatus("no chart file on disk for that entry - press Save first");
            return;
        }

        if (!_music.LoadChartPath(path))
        {
            SetStatus("could not load " + System.IO.Path.GetFileName(path));
            return;
        }

        AfterChartReplaced($"loaded {System.IO.Path.GetFileName(path)}");
        RefreshVersionList();
    }

    private void OnImportFile(string path)
    {
        if (_music.ImportChart(path))
        {
            AfterChartReplaced($"imported {System.IO.Path.GetFileName(path)}");
            RefreshPatternList();
            RefreshPatternEditorList();
            RefreshVersionList();
        }
        else
        {
            SetStatus("import failed: " + System.IO.Path.GetFileName(path));
        }
    }

    /// <summary>Test hook: import without the file dialog.</summary>
    public bool ImportForTest(string path)
    {
        if (!_music.ImportChart(path))
        {
            return false;
        }

        AfterChartReplaced("imported " + System.IO.Path.GetFileName(path));
        RefreshPatternList();
        RefreshPatternEditorList();
        RefreshVersionList();
        return true;
    }

    /// <summary>Resets editor state after the chart object was swapped out.</summary>
    private void AfterChartReplaced(string message)
    {
        _selected = -1;
        _selectedBlock = -1;
        _selectedBossCue = -1;
        _pickedNotes.Clear();
        _pickedBlocks.Clear();
        _undo.Clear();
        _redo.Clear();
        _blockIdSerial = _music.Chart?.Blocks.Count ?? 0;
        _music.Player.Seek(Playhead);
        RefreshPatternList();
        RefreshPatternEditorList();
        RefreshBossPanelList();

        if (_patternPanel.Visible)
        {
            LoadPatternIntoEditor();
        }

        SyncChartWatch();
        SetStatus(message);
        RefreshAll();
        _timeline.QueueRedraw();
    }

    // ---------------------------------------------------------------------
    // Pattern text editor (script patterns with autocomplete)
    // ---------------------------------------------------------------------

    private static CodeHighlighter BuildHighlighter()
    {
        var hl = new CodeHighlighter
        {
            NumberColor = new Color(1f, 0.78f, 0.45f),
            SymbolColor = new Color(0.65f, 0.78f, 0.9f),
            FunctionColor = new Color(0.55f, 0.9f, 1f),
            MemberVariableColor = new Color(0.55f, 0.85f, 0.65f),
        };

        foreach (string word in new[]
                 {
                     "pattern", "start", "default", "default2", "kick", "snare", "hat", "drum", "if", "else",
                     "for", "while", "break", "continue", "sleep", "shot", "shot_aimed",
                     "boss_move", "boss_stay", "boss_patrol", "var", "set", "shoot", "wait", "repeat", "end", "step",
                 })
        {
            hl.AddKeywordColor(word, new Color(1f, 0.55f, 0.75f));
        }

        foreach (string word in new[]
                 {
                     "red", "black", "orange", "yellow", "green", "teal", "blue", "violet", "purple", "pink",
                     "white", "cyan", "lime", "amber", "small", "medium", "big", "large", "tiny", "huge",
                 })
        {
            hl.AddKeywordColor(word, new Color(1f, 0.78f, 0.45f));
        }

        foreach (string word in new[] { "form", "from", "aim", "offset", "count", "speed", "angle", "spread", "gap",
                     "sprite", "color", "curve", "turn", "life", "width", "warn", "x", "y" })
        {
            hl.AddKeywordColor(word, new Color(0.75f, 0.85f, 1f));
        }

        foreach (string word in new[]
                 {
                     "len", "start", "end", "t", "i", "pi", "time", "beat", "color", "size", "speed",
                     "sprite", "form", "count",
                 })
        {
            hl.AddKeywordColor(word, new Color(0.55f, 0.85f, 0.65f));
        }

        hl.AddKeywordColor("boss", new Color(0.95f, 0.8f, 0.5f));
        hl.AddKeywordColor("player", new Color(0.95f, 0.8f, 0.5f));
        hl.AddKeywordColor("fixed", new Color(0.95f, 0.8f, 0.5f));
        hl.AddColorRegion("#", string.Empty, new Color(0.45f, 0.55f, 0.65f));
        return hl;
    }

    private void OpenPatternPanel()
    {
        if (_music.Chart == null)
        {
            return;
        }

        _bossPanel.Visible = false;
        _libraryPanel.Visible = false;
        _patternPanel.Visible = true;
        RefreshPatternEditorList();
        LoadPatternIntoEditor();
        _patternCode.GrabFocus();
    }

    private void ClosePatternPanel()
    {
        _patternPanel.Visible = false;
        GetViewport().GuiReleaseFocus();
        _timeline.QueueRedraw();
    }

    private void RefreshPatternEditorList()
    {
        Chart? chart = _music.Chart;
        string? previous = _editingPattern?.Name;

        _patternPickEdit.Clear();

        if (chart == null)
        {
            return;
        }

        foreach (ChartScript.Pattern pattern in chart.Patterns)
        {
            _patternPickEdit.AddItem(pattern.Name);

            if (previous != null && string.Equals(previous, pattern.Name, StringComparison.OrdinalIgnoreCase))
            {
                _patternPickEdit.Selected = _patternPickEdit.ItemCount - 1;
            }
        }

        if (_patternPickEdit.Selected < 0 && _patternPickEdit.ItemCount > 0)
        {
            _patternPickEdit.Selected = 0;
        }
    }

    private void LoadPatternIntoEditor()
    {
        Chart? chart = _music.Chart;

        if (chart == null || _patternPickEdit.Selected < 0
            || _patternPickEdit.Selected >= chart.Patterns.Count)
        {
            _editingPattern = null;
            _patternCode.Text = string.Empty;
            _patternTitle.Text = "PATTERNS";
            return;
        }

        _editingPattern = chart.Patterns[_patternPickEdit.Selected];
        _patternTitle.Text = $"PATTERN  {_editingPattern.Name}";

        var text = new System.Text.StringBuilder();

        if (_editingPattern.IsScript)
        {
            // Pattern-level defaults (color=, speed=, ...) are shown as initial assignments.
            foreach ((string key, string value) in _editingPattern.Fields)
            {
                text.Append(key).Append(" = ").Append(value).Append('\n');
            }

            foreach (string line in _editingPattern.Lines)
            {
                text.Append(line.Trim()).Append('\n');
            }
        }
        else
        {
            foreach ((string key, string value) in _editingPattern.Fields)
            {
                text.Append(key).Append('=').Append(value).Append('\n');
            }
        }

        _patternCode.Text = text.ToString();
        _patternHint.Text = "Ctrl+Space: complete   Ctrl+Enter: apply";
        EnsurePatternCompletions();
    }

    private void NewPattern()
    {
        Chart? chart = _music.Chart;

        if (chart == null)
        {
            return;
        }

        string name = "new_pattern";
        int suffix = 2;

        while (chart.Patterns.Exists(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            name = "new_pattern_" + suffix++;
        }

        PushUndo();
        var pattern = new ChartScript.Pattern { Name = name };
        pattern.Lines.AddRange(new[]
        {
            "start:",
            "    a = 0",
            "default:",
            "    shot_aimed(boss, player, count=3, spread=18, speed=2.4, sprite=rice)",
            "    shot(boss, a, color=teal)",
            "    a += 9",
            "    sleep 0.5",
        });
        chart.Patterns.Add(pattern);
        _music.MarkChartEdited();
        RefreshPatternList();
        RefreshPatternEditorList();
        _patternPickEdit.Selected = _patternPickEdit.ItemCount - 1;
        LoadPatternIntoEditor();
        _patternCode.GrabFocus();
        SetStatus($"new pattern '{name}' - Apply to save it into the chart");
    }

    /// <summary>Test hook: replace the editor text and apply it like the Apply button.</summary>
    public void ApplyPatternTextForTest(string text)
    {
        _patternCode.Text = text;
        ApplyPatternText();
    }

    /// <summary>Test hook: the pattern edit controls, for completion checks.</summary>
    public CodeEdit PatternCodeForTest => _patternCode;

    private void ApplyPatternText()
    {
        Chart? chart = _music.Chart;

        if (chart == null || _editingPattern == null)
        {
            return;
        }

        var lines = new List<string>();

        foreach (string raw in _patternCode.Text.Replace("\r", string.Empty).Split('\n'))
        {
            string line = raw.Trim();

            if (line.Length > 0)
            {
                lines.Add(line);
            }
        }

        if (lines.Count == 0)
        {
            SetStatus("pattern is empty - nothing applied");
            return;
        }

        PushUndo();

        _editingPattern.Lines.Clear();
        _editingPattern.Lines.AddRange(lines);
        _editingPattern.Fields.Clear();

        if (!_editingPattern.IsScript)
        {
            // Plain key=value pattern: keep its fields in sync with the text.
            foreach (string line in lines)
            {
                if (line.StartsWith('#'))
                {
                    continue;
                }

                int eq = line.IndexOf('=');

                if (eq > 0)
                {
                    _editingPattern.Fields[line[..eq].Trim()] = line[(eq + 1)..].Trim();
                }
            }
        }

        // Re-expand every block so blocks using the edited pattern update immediately.
        ChartScript.Compile(chart);
        chart.Sort();
        _music.MarkChartEdited();
        _music.Player.Seek(Playhead);
        _selected = -1;
        _selectedBlock = -1;
        SetStatus($"pattern '{_editingPattern.Name}' applied - blocks recompiled ({chart.Notes.Count} notes)");
        RefreshAll();
        _timeline.QueueRedraw();
    }

    private static readonly string[] CompletionKeywords =
    {
        "start", "default", "default2", "kick", "snare", "hat", "drum", "shot", "shot_aimed", "sleep",
        "if", "else", "for", "while", "break", "continue", "var", "set", "shoot", "wait", "repeat", "end",
        "step=", "for=", "drums=",
    };

    private static readonly string[] CompletionFields =
    {
        "form=", "from=", "aim=", "offset=", "count=", "speed=", "angle=", "spread=", "gap=",
        "sprite=", "color=", "curve=", "turn=", "life=", "width=", "warn=", "x=", "y=", "bounce=", "growth=", "max_scale=",
        "scale=", "split_scale=", "split_sprite=", "split_color=",
    };

    private static readonly string[] CompletionValues =
    {
        "ring", "fan", "stream", "homing", "spiral", "laser", "sweep", "curve",
        "splitter", "waver", "bouncer", "grower", "boss", "player", "fixed",
        "all", "sides", "left", "right", "no_bottom",
        "apple", "arrow", "ball", "bigball", "bullet", "butterfly", "card", "crystal",
        "diamond", "droplet", "flea", "fire", "heart", "knife", "kunai", "pill",
        "plainball", "pointer", "rice", "scale", "soul", "star", "star_small",
        "thickrice", "wave",
        "red", "crimson", "orange", "yellow", "green", "lime", "teal", "cyan", "blue", "violet",
        "purple", "pink", "magenta", "amber", "white", "black", "gray",
        "small", "medium", "big", "large", "tiny", "huge",
        "K", "S", "H", "O", "K,S", "K,S,H",
    };

    private static readonly string[] CompletionFunctions =
    {
        "sin(", "cos(", "abs(", "min(", "max(", "rand(", "randi(", "floor(", "ceil(", "round(", "sqrt(", "clamp(",
        "boss_move(", "boss_stay(", "boss_patrol(",
    };

    private static readonly string[] CompletionVariables =
    {
        "len", "start", "end", "time", "beat", "t", "i", "pi", "color", "size", "speed", "sprite", "form",
        "count",
    };

    /// <summary>Adds a completion option unless one with the same display text exists.</summary>
    private void AddCompletion(CodeEdit.CodeCompletionKind kind, string display, string insert)
    {
        foreach (Godot.Collections.Dictionary existing in _patternCode.GetCodeCompletionOptions())
        {
            if (existing.TryGetValue("display_text", out Variant found) && found.AsString() == display)
            {
                return;
            }
        }

        _patternCode.AddCodeCompletionOption(kind, display, insert);
    }

    /// <summary>Static vocabulary plus the chart's live pattern names.</summary>
    private void EnsurePatternCompletions()
    {
        foreach (string word in CompletionKeywords)
        {
            AddCompletion(CodeEdit.CodeCompletionKind.Keyword, word.TrimEnd('='), word);
        }

        foreach (string field in CompletionFields)
        {
            AddCompletion(CodeEdit.CodeCompletionKind.Member, field.TrimEnd('='), field);
        }

        foreach (string value in CompletionValues)
        {
            AddCompletion(CodeEdit.CodeCompletionKind.PlainText, value, value);
        }

        foreach (string function in CompletionFunctions)
        {
            AddCompletion(CodeEdit.CodeCompletionKind.Function, function.TrimEnd('('), function);
        }

        foreach (string variable in CompletionVariables)
        {
            AddCompletion(CodeEdit.CodeCompletionKind.Variable, variable, variable);
        }

        if (_music.Chart != null)
        {
            foreach (ChartScript.Pattern pattern in _music.Chart.Patterns)
            {
                AddCompletion(CodeEdit.CodeCompletionKind.Class, pattern.Name, pattern.Name);
            }
        }
    }

    private void OnCompletionRequested()
    {
        EnsurePatternCompletions();
        _patternCode.UpdateCodeCompletionOptions(true);
        _patternHint.Text = $"completions: {_patternCode.GetCodeCompletionOptions().Count} " +
                            "(Tab/Enter accept, arrows choose)";
    }

    // ---------------------------------------------------------------------
    // Boss movement editing
    // ---------------------------------------------------------------------

    private BossCue? SelectedBossCue(Chart? chart = null)
    {
        chart ??= _music.Chart;

        if (chart == null || _selectedBossCue < 0 || _selectedBossCue >= chart.BossCues.Count)
        {
            return null;
        }

        return chart.BossCues[_selectedBossCue];
    }

    private void OpenBossPanel()
    {
        if (_music.Chart == null)
        {
            return;
        }

        _patternPanel.Visible = false;
        _libraryPanel.Visible = false;
        _editingPattern = null;
        _bossPanel.Visible = true;
        RefreshBossPanelList();
    }

    private void CloseBossPanel()
    {
        _bossPanel.Visible = false;
        _timeline.QueueRedraw();
        _gizmo.QueueRedraw();
    }

    private void RefreshBossPanelList()
    {
        Chart? chart = _music.Chart;
        _bossCuePick.Clear();

        if (chart == null)
        {
            _selectedBossCue = -1;
            RefreshBossFields();
            return;
        }

        if (_selectedBossCue >= chart.BossCues.Count)
        {
            _selectedBossCue = chart.BossCues.Count - 1;
        }

        for (int i = 0; i < chart.BossCues.Count; i++)
        {
            BossCue cue = chart.BossCues[i];
            string label = cue.Kind switch
            {
                BossCueKind.Patrol => $"{i + 1}. {cue.Time:0.00}s PATROL",
                BossCueKind.Stay => $"{i + 1}. {cue.Time:0.00}s STAY",
                _ => $"{i + 1}. {cue.Time:0.00}s MOVE ({cue.X:0.00},{cue.Y:0.00}) s{cue.Speed:0.##}",
            };

            if (cue.Block.Length > 0)
            {
                label += " [block]";
            }

            _bossCuePick.AddItem(label);
        }

        if (_selectedBossCue >= 0 && _selectedBossCue < _bossCuePick.ItemCount)
        {
            _bossCuePick.Selected = _selectedBossCue;
        }

        RefreshBossFields();
    }

    private void RefreshBossFields()
    {
        BossCue? cue = SelectedBossCue();
        _bindingBoss = true;
        bool enabled = cue != null;
        bool patrolCue = enabled && cue != null && cue.Kind == BossCueKind.Patrol;
        _bossModePick.Disabled = !enabled;
        _bossSpeed.Editable = enabled && cue != null
                              && cue.Kind is BossCueKind.Move or BossCueKind.Patrol;
        _bossTime.Editable = enabled;
        _bossDelete.Disabled = !enabled;
        _bossPatrolX.Editable = patrolCue;
        _bossPatrolY.Editable = patrolCue;
        _bossPatrolAmpX.Editable = patrolCue;
        _bossPatrolAmpY.Editable = patrolCue;
        _bossPatrolFreqX.Editable = patrolCue;
        _bossPatrolFreqY.Editable = patrolCue;

        Chart? chart = _music.Chart;
        BossStyle bossStyle = BossStyle.Cirno;
        bool builtInSprite = chart != null && BossSprites.TryParse(chart.BossSprite, out bossStyle);
        bool customSprite = chart != null && !builtInSprite && !string.IsNullOrWhiteSpace(chart.BossSprite);
        _bossSpritePick.Disabled = chart == null;
        _bossSpritePick.Selected = builtInSprite
            ? (int)bossStyle + 1
            : customSprite ? _bossSpritePick.ItemCount - 1 : 0;
        _bossSpritePath.Editable = chart != null;
        _bossSpritePath.Text = customSprite ? chart!.BossSprite : string.Empty;
        _bossSpriteFps.Editable = chart != null;
        _bossSpriteScale.Editable = chart != null;

        if (chart != null)
        {
            _bossSpriteFps.Value = chart.BossSpriteFps;
            _bossSpriteScale.Value = chart.BossSpriteScale;
        }

        if (cue != null)
        {
            _bossModePick.Selected = cue.Kind switch
            {
                BossCueKind.Patrol => 0,
                BossCueKind.Stay => 1,
                _ => 2,
            };
            _bossSpeed.Value = cue.Speed;
            _bossTime.Value = cue.Time;
            _bossPatrolX.Value = cue.X * 100.0;
            _bossPatrolY.Value = cue.Y * 100.0;
            _bossPatrolAmpX.Value = cue.PatrolAmpX;
            _bossPatrolAmpY.Value = cue.PatrolAmpY;
            _bossPatrolFreqX.Value = cue.PatrolFreqX;
            _bossPatrolFreqY.Value = cue.PatrolFreqY;
        }

        _bindingBoss = false;
    }

    private void OnBossCuePicked()
    {
        if (_bindingBoss)
        {
            return;
        }

        _selectedBossCue = _bossCuePick.Selected;
        _selected = -1;
        _selectedBlock = -1;
        _pickedNotes.Clear();
        _pickedBlocks.Clear();
        RefreshBossFields();
        _timeline.QueueRedraw();
        _gizmo.QueueRedraw();
    }

    private void OnBossSpriteChanged()
    {
        if (_bindingBoss)
        {
            return;
        }

        Chart? chart = _music.Chart;

        if (chart == null)
        {
            return;
        }

        int selected = _bossSpritePick.Selected;
        bool customChoice = selected == _bossSpritePick.ItemCount - 1;

        if (customChoice)
        {
            string custom = _bossSpritePath.Text.Trim();

            if (custom.Length == 0)
            {
                SetStatus("type a custom sprite path (or comma-separated frame paths)");
                _bossSpritePath.GrabFocus();
                return;
            }

            if (chart.BossSprite == custom)
            {
                return;
            }

            PushUndo();
            chart.BossSprite = custom;
            MarkBossEdited();
            SetStatus($"boss sprite: {custom}");
            return;
        }

        string next = selected > 0 && selected <= BossSprites.AllNames.Count
            ? BossSprites.Id((BossStyle)(selected - 1))
            : string.Empty;

        if (chart.BossSprite == next)
        {
            return;
        }

        PushUndo();
        chart.BossSprite = next;
        MarkBossEdited();
        SetStatus(next.Length > 0
            ? $"boss sprite: {BossSprites.DisplayName((BossStyle)(selected - 1))}"
            : "boss sprite: auto");
    }

    private void ApplyBossCustomSprite()
    {
        if (_bindingBoss)
        {
            return;
        }

        Chart? chart = _music.Chart;
        string text = _bossSpritePath.Text.Trim();

        if (chart == null || text.Length == 0 || chart.BossSprite == text)
        {
            return;
        }

        PushUndo();
        chart.BossSprite = text;
        MarkBossEdited();
        SetStatus($"boss sprite: {text}");
    }

    private void OnBossSpriteFpsChanged(double value)
    {
        if (_bindingBoss)
        {
            return;
        }

        Chart? chart = _music.Chart;
        float fps = Math.Max(0f, (float)value);

        if (chart == null || Math.Abs(chart.BossSpriteFps - fps) < 0.0001f)
        {
            return;
        }

        PushUndo();
        chart.BossSpriteFps = fps;
        MarkBossEdited();
        SetStatus(fps <= 0f ? "boss animation: static" : $"boss animation: {fps:0.##} fps");
    }

    private void OnBossSpriteScaleChanged(double value)
    {
        if (_bindingBoss)
        {
            return;
        }

        Chart? chart = _music.Chart;
        float scale = Math.Max(0f, (float)value);

        if (chart == null || Math.Abs(chart.BossSpriteScale - scale) < 0.0001f)
        {
            return;
        }

        PushUndo();
        chart.BossSpriteScale = scale;
        MarkBossEdited();
        SetStatus(scale <= 0f ? "boss scale: automatic" : $"boss scale: {scale:0.##}");
    }

    private void OnBossModeChanged()
    {
        if (_bindingBoss)
        {
            return;
        }

        Chart? chart = _music.Chart;
        BossCue? cue = SelectedBossCue(chart);

        if (chart == null || cue == null)
        {
            return;
        }

        BossCueKind kind = _bossModePick.Selected switch
        {
            0 => BossCueKind.Patrol,
            1 => BossCueKind.Stay,
            _ => BossCueKind.Move,
        };

        if (cue.Kind == kind)
        {
            return;
        }

        PushUndo();
        cue.Kind = kind;
        cue.Block = string.Empty;

        if (kind == BossCueKind.Patrol)
        {
            cue.X = BossTrack.DefaultCenterX;
            cue.Y = BossTrack.DefaultCenterY;
            cue.Speed = BossTrack.DefaultSpeed;
            cue.PatrolAmpX = BossTrack.DefaultAmpX;
            cue.PatrolAmpY = BossTrack.DefaultAmpY;
            cue.PatrolFreqX = BossTrack.DefaultFreqX;
            cue.PatrolFreqY = BossTrack.DefaultFreqY;
        }

        MarkBossEdited();
    }

    private void OnBossPatrolSpinChanged(double value)
    {
        if (_bindingBoss)
        {
            return;
        }

        Chart? chart = _music.Chart;
        BossCue? cue = SelectedBossCue(chart);

        if (chart == null || cue == null || cue.Kind != BossCueKind.Patrol)
        {
            return;
        }

        PushUndo();
        cue.X = Math.Clamp((float)_bossPatrolX.Value / 100f, 0f, 1f);
        cue.Y = Math.Clamp((float)_bossPatrolY.Value / 100f, 0f, 1f);
        cue.PatrolAmpX = Math.Max(0f, (float)_bossPatrolAmpX.Value);
        cue.PatrolAmpY = Math.Max(0f, (float)_bossPatrolAmpY.Value);
        cue.PatrolFreqX = Math.Max(0f, (float)_bossPatrolFreqX.Value);
        cue.PatrolFreqY = Math.Max(0f, (float)_bossPatrolFreqY.Value);
        cue.Block = string.Empty;
        MarkBossEdited();
    }

    private void OnBossSpinChanged(double value)
    {
        if (_bindingBoss)
        {
            return;
        }

        Chart? chart = _music.Chart;
        BossCue? cue = SelectedBossCue(chart);

        if (chart == null || cue == null)
        {
            return;
        }

        PushUndo();
        cue.Time = Math.Max(0f, (float)_bossTime.Value);
        cue.Speed = Math.Max(0f, (float)_bossSpeed.Value);
        cue.Block = string.Empty;
        chart.Sort();
        _selectedBossCue = chart.BossCues.IndexOf(cue);
        MarkBossEdited();
    }

    private void AddBossCueAtPlayhead(BossCueKind kind)
    {
        Chart? chart = _music.Chart;

        if (chart == null)
        {
            return;
        }

        PushUndo();
        Cx current = BossTrack.Evaluate(chart.BossCues, Playhead);
        var cue = new BossCue
        {
            Time = Math.Max(0f, Playhead),
            Kind = kind,
            X = kind == BossCueKind.Patrol
                ? BossTrack.DefaultCenterX
                : Math.Clamp((float)(current.X / Constants.ViewportW), 0f, 1f),
            Y = kind == BossCueKind.Patrol
                ? BossTrack.DefaultCenterY
                : Math.Clamp((float)(current.Y / Constants.ViewportH), 0f, 1f),
            Speed = BossTrack.DefaultSpeed,
            Block = string.Empty,
        };

        chart.BossCues.Add(cue);
        chart.Sort();
        _selectedBossCue = chart.BossCues.IndexOf(cue);
        _selected = -1;
        _selectedBlock = -1;
        _pickedNotes.Clear();
        _pickedBlocks.Clear();
        MarkBossEdited();
        SetStatus($"boss {kind.ToString().ToLowerInvariant()} cue at {cue.Time:0.00}s - drag its marker on the playfield");
    }

    private void DeleteSelectedBossCue()
    {
        Chart? chart = _music.Chart;
        BossCue? cue = SelectedBossCue(chart);

        if (chart == null || cue == null)
        {
            return;
        }

        PushUndo();
        chart.BossCues.Remove(cue);
        _selectedBossCue = -1;
        MarkBossEdited();
        SetStatus("boss cue deleted");
    }

    private void MarkBossEdited()
    {
        Chart? chart = _music.Chart;

        if (chart == null)
        {
            return;
        }

        chart.Sort();
        _music.MarkChartEdited();
        _music.Player.Seek(Playhead);
        RefreshBossPanelList();
        RefreshAll();
        _timeline.QueueRedraw();
        _gizmo.QueueRedraw();
    }

    private int BossCueAt(Chart chart, float x)
    {
        int best = -1;
        float bestDistance = 7f;

        for (int i = 0; i < chart.BossCues.Count; i++)
        {
            float distance = MathF.Abs(XAt(chart.BossCues[i].Time) - x);

            if (distance <= bestDistance)
            {
                bestDistance = distance;
                best = i;
            }
        }

        return best;
    }

    // ---------------------------------------------------------------------
    // Pattern library (adds an independent copy into the chart)
    // ---------------------------------------------------------------------

    /// <summary>Test hook: number of entries currently loaded in the library panel.</summary>
    public int LibraryCountForTest => _libraryEntries.Count;

    private void OpenLibraryPanel()
    {
        if (_music.Chart == null)
        {
            return;
        }

        _patternPanel.Visible = false;
        _bossPanel.Visible = false;
        _libraryPanel.Visible = true;
        _libSearch.Text = string.Empty;
        RefreshLibraryPanel();
        _libSearch.ReleaseFocus();
        _libList.ReleaseFocus();
    }

    private void CloseLibraryPanel()
    {
        _libraryPanel.Visible = false;
        _timeline.QueueRedraw();
    }

    private void RefreshLibraryPanel()
    {
        string? previous = _libSelectedEntry >= 0 && _libSelectedEntry < _libraryEntries.Count
            ? _libraryEntries[_libSelectedEntry].Name
            : null;
        _libraryEntries.Clear();
        _libraryEntries.AddRange(PatternLibrary.LoadAll());
        _libSelectedEntry = -1;
        FilterLibraryList(previous);
    }

    private void OnLibrarySearchChanged()
    {
        string? previous = _libSelectedEntry >= 0 && _libSelectedEntry < _libraryEntries.Count
            ? _libraryEntries[_libSelectedEntry].Name
            : null;
        FilterLibraryList(previous);
    }

    private void FilterLibraryList(string? keepName)
    {
        string query = _libSearch.Text.Trim();
        _libList.Clear();
        int selectRow = -1;

        for (int i = 0; i < _libraryEntries.Count; i++)
        {
            PatternLibraryEntry entry = _libraryEntries[i];

            if (query.Length > 0
                && !entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !entry.Tags.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !entry.Description.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            int row = _libList.ItemCount;
            _libList.AddItem(entry.Name);
            _libList.SetItemMetadata(row, i);

            if (keepName != null && string.Equals(entry.Name, keepName, StringComparison.OrdinalIgnoreCase))
            {
                selectRow = row;
            }
        }

        if (_libList.ItemCount == 0)
        {
            _libSelectedEntry = -1;
            _libDesc.Text = _libraryEntries.Count == 0
                ? "No patterns found in Patterns/ (project) or user://Patterns."
                : "No patterns match that search.";
            return;
        }

        if (selectRow < 0)
        {
            selectRow = 0;
        }

        _libList.Select(selectRow);
        _libSelectedEntry = _libList.GetItemMetadata(selectRow).AsInt32();
        LoadLibraryEntry();
    }

    private void OnLibraryItemSelected(long index)
    {
        if (index < 0 || index >= _libList.ItemCount)
        {
            return;
        }

        _libSelectedEntry = _libList.GetItemMetadata((int)index).AsInt32();
        LoadLibraryEntry();
    }

    private void LoadLibraryEntry()
    {
        int index = _libSelectedEntry;

        if (index < 0 || index >= _libraryEntries.Count)
        {
            return;
        }

        PatternLibraryEntry entry = _libraryEntries[index];
        string tags = entry.Tags.Length > 0 ? $"  [{entry.Tags}]" : string.Empty;
        _libDesc.Text = entry.Description + tags;

        for (int i = 0; i < _libColours.Length; i++)
        {
            _libColours[i].Color = entry.Colors[i];
        }
    }

    private void AddLibraryPatternToChart()
    {
        int index = _libSelectedEntry;

        if (index < 0 || index >= _libraryEntries.Count)
        {
            return;
        }

        // Snapshot the colours now; the chart gets a concrete independent copy.
        var colours = new Color[_libColours.Length];

        for (int i = 0; i < _libColours.Length; i++)
        {
            colours[i] = _libColours[i].Color;
        }

        AddLibraryEntryToChart(_libraryEntries[index], colours);
    }

    /// <summary>Test hook: filter the library list as if typed in the search box.</summary>
    public void SetLibrarySearchForTest(string query)
    {
        _libSearch.Text = query;
        OnLibrarySearchChanged();
    }

    public int LibraryVisibleCountForTest => _libList.ItemCount;

    public string LibrarySelectedNameForTest =>
        _libSelectedEntry >= 0 && _libSelectedEntry < _libraryEntries.Count
            ? _libraryEntries[_libSelectedEntry].Name
            : string.Empty;

    /// <summary>Test hook: add a library entry by name with explicit colours.</summary>
    public bool AddLibraryPatternForTest(string name, Color c1, Color c2, Color c3)
    {
        PatternLibraryEntry? entry = PatternLibrary.Find(name);

        if (entry == null)
        {
            return false;
        }

        var colours = (Color[])entry.Colors.Clone();
        colours[0] = c1;
        colours[1] = c2;
        colours[2] = c3;
        return AddLibraryEntryToChart(entry, colours);
    }

    private bool AddLibraryEntryToChart(PatternLibraryEntry entry, Color[] colours)
    {
        Chart? chart = _music.Chart;

        if (chart == null)
        {
            return false;
        }

        string baseName = entry.Name;
        string name = baseName;
        int suffix = 2;

        while (chart.Patterns.Exists(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            name = baseName + "_" + suffix++;
        }

        PushUndo();

        var pattern = new ChartScript.Pattern { Name = name };
        pattern.Lines.AddRange(entry.RenderLines(colours));

        foreach ((string key, string value) in entry.Defaults)
        {
            pattern.Fields[key] = value;
        }

        chart.Patterns.Add(pattern);

        // Same placement rules as Add block: exact play head and the first free lane.
        float start = Math.Max(0f, Playhead);
        float length = Math.Max(2f, chart.BeatSeconds * 8f);
        float end = start + length;
        int lane = 0;
        float bestEnd = float.MaxValue;

        for (int candidate = 0; candidate < MaxBlockLanes; candidate++)
        {
            float laneEnd = 0f;

            foreach (ChartBlock existing in chart.Blocks)
            {
                if (existing.Lane == candidate && existing.End > laneEnd)
                {
                    laneEnd = existing.End;
                }
            }

            bool overlaps = chart.Blocks.Exists(existing => existing.Lane == candidate
                                                             && start < existing.End && end > existing.Start);

            if (!overlaps)
            {
                lane = candidate;
                bestEnd = -1f;
                break;
            }

            if (laneEnd < bestEnd)
            {
                bestEnd = laneEnd;
                lane = candidate;
            }
        }

        var block = new ChartBlock
        {
            Start = start,
            End = end,
            Pattern = name,
            Lane = lane,
            Id = $"b{++_blockIdSerial}",
        };
        chart.Blocks.Add(block);
        ChartScript.CompileBlock(chart, block);
        chart.Sort();

        _music.MarkChartEdited();
        _music.Player.Seek(Playhead);
        _selectedBlock = chart.Blocks.IndexOf(block);
        _selected = -1;
        _selectedBossCue = -1;
        _pickedNotes.Clear();
        _pickedBlocks.Clear();

        RefreshPatternList();
        RefreshPatternEditorList();
        RefreshBossPanelList();
        SyncVisibleBlockLanes();

        // Select the new pattern copy in the dropdown for quick access.
        for (int i = 0; i < _patternPick.ItemCount; i++)
        {
            if (string.Equals(_patternPick.GetItemText(i), name, StringComparison.OrdinalIgnoreCase))
            {
                _patternPick.Selected = i;
                break;
            }
        }

        RefreshAll();
        _timeline.QueueRedraw();
        _libraryPanel.Visible = false;
        SetStatus($"added library pattern '{name}' at {start:0.00}s on lane {lane + 1} - tweak it in Patterns");
        return true;
    }

    private void SetStatus(string text)
    {
        _statusAge = 0f;
        _status.Text = text;
        _status.Modulate = Colors.White;
    }

    /// <summary>Restores the idle hint after a message fades.</summary>
    private void ResetStatusHint()
    {
        _status.Text = "top bar: scrub    ticks: select    space: play";
        _status.Modulate = new Color(0.55f, 0.65f, 0.78f);
    }

    // ---------------------------------------------------------------------
    // Timeline (ruler seeks, note lane selects + drags)
    // ---------------------------------------------------------------------

    private float TimeAt(float x)
    {
        float t = (x - TimelineLeft) / (TimelineRight - TimelineLeft);
        return _viewCentre + (t - 0.5f) * _viewSeconds;
    }

    private float XAt(float time) =>
        TimelineLeft + (0.5f + (time - _viewCentre) / _viewSeconds) * (TimelineRight - TimelineLeft);

    /// <summary>Nearest hand-placed note tick to a click in the note lane, if any is close enough.</summary>
    private int MarkerAt(Chart chart, float x)
    {
        float time = TimeAt(x);
        float window = MarkerGrab * _viewSeconds / (TimelineRight - TimelineLeft);
        int startIndex = chart.NoteIndexAfter(time - window);
        int best = -1;
        float bestDistance = MarkerGrab + 0.0001f;

        for (int i = startIndex; i < chart.Notes.Count; i++)
        {
            ChartNote note = chart.Notes[i];

            if (note.Time > time + window)
            {
                break;
            }

            if (note.Block.Length > 0)
            {
                continue;
            }

            float distance = MathF.Abs(XAt(note.Time) - x);

            if (distance <= bestDistance)
            {
                bestDistance = distance;
                best = i;
            }
        }

        return best;
    }

    private void OnTimelineInput(InputEvent @event)
    {
        Chart? chart = _music.Chart;

        if (chart == null)
        {
            return;
        }

        if (@event is InputEventMouseButton wheel && wheel.Pressed &&
            (wheel.ButtonIndex == MouseButton.WheelUp || wheel.ButtonIndex == MouseButton.WheelDown))
        {
            Zoom(wheel.ButtonIndex == MouseButton.WheelUp ? -0.5f : 0.5f);
            _timeline.AcceptEvent();
            return;
        }

        if (@event is InputEventMouseButton button && button.ButtonIndex == MouseButton.Left)
        {
            if (button.Pressed)
            {
                GetViewport().GuiReleaseFocus();
                _bossCueDragIndex = -1;
                _bossCueDragMoved = false;

                float px = button.Position.X;
                float py = button.Position.Y;

                // Boss lane: click a boss-movement cue to select it; drag sideways to
                // move the cue's time.
                if (py >= BossLaneTop && py < BossLaneBottom)
                {
                    int bossHit = BossCueAt(chart, px);

                    if (bossHit >= 0)
                    {
                        _selectedBossCue = bossHit;
                        _selected = -1;
                        _selectedBlock = -1;
                        _pickedNotes.Clear();
                        _pickedBlocks.Clear();
                        _draggingMarker = false;
                        _draggingTimeline = false;
                        _bossCueDragIndex = bossHit;
                        _bossCueDragStartTime = chart.BossCues[bossHit].Time;
                        _bossCueDragMouse = px;
                        RefreshBossPanelList();
                        SetStatus($"boss cue {bossHit + 1}: {chart.BossCues[bossHit].Kind} at {chart.BossCues[bossHit].Time:0.00}s - drag to move time");
                        _timeline.QueueRedraw();
                        _gizmo.QueueRedraw();
                        return;
                    }
                }

                // Block lanes: pick a block, grab an edge to resize or its body to move.
                if (py >= BlockTop && py < BlockAreaBottom)
                {
                    int lane = LaneAtY(py);
                    int hit = BlockAt(chart, lane, px, out bool leftEdge, out bool rightEdge);

                    if (hit >= 0)
                    {
                        _selectedBossCue = -1;
                        RefreshBossFields();

                        if (button.ShiftPressed)
                        {
                            // Fold the currently selected note/block into the multi-selection
                            // first, so shift-clicking another block keeps the old one selected.
                            FoldSelectionIntoPicks(chart);
                            ChartBlock picked = chart.Blocks[hit];

                            if (!_pickedBlocks.Add(picked))
                            {
                                _pickedBlocks.Remove(picked);
                            }

                            _selectedBlock = _pickedBlocks.Contains(picked) ? hit : -1;
                            _selected = -1;
                            SetStatus($"{_pickedNotes.Count} note(s), {_pickedBlocks.Count} block(s) picked");
                            _timeline.QueueRedraw();
                            return;
                        }

                        _pickedBlocks.Clear();
                        _pickedNotes.Clear();
                        _selectedBlock = hit;
                        _selected = -1;
                        PushUndo();
                        _blockDragIndex = hit;
                        _blockDragMode = leftEdge ? 1 : (rightEdge ? 2 : 0);
                        _blockDragStart = chart.Blocks[hit].Start;
                        _blockDragEnd = chart.Blocks[hit].End;
                        _blockDragMouse = px;
                        _draggingTimeline = false;
                        _draggingMarker = false;
                        SetStatus($"block '{chart.Blocks[hit].Pattern}' {chart.Blocks[hit].Start:0.00}" +
                                  $"-{chart.Blocks[hit].End:0.00}s, lane {lane + 1}");
                        _timeline.QueueRedraw();
                        return;
                    }
                }

                // Note lane: a tick selects that note.
                if (py >= NoteTop && py < NoteBottom)
                {
                    int marker = MarkerAt(chart, px);

                    if (OS.GetEnvironment("SOB_EDITORDEBUG") == "1")
                    {
                        GD.Print($"EDITOR noteclick x={px:0.0} shift={button.ShiftPressed} marker={marker}");
                    }

                    if (marker >= 0)
                    {
                        _selectedBossCue = -1;
                        RefreshBossFields();

                        if (button.ShiftPressed)
                        {
                            FoldSelectionIntoPicks(chart);
                            ChartNote picked = chart.Notes[marker];

                            if (!_pickedNotes.Add(picked))
                            {
                                _pickedNotes.Remove(picked);
                            }

                            _selected = _pickedNotes.Contains(picked) ? marker : AnyPickedNoteIndex(chart);
                            _selectedBlock = -1;
                            SetStatus($"{_pickedNotes.Count} note(s), {_pickedBlocks.Count} block(s) picked");
                            _timeline.QueueRedraw();
                            return;
                        }

                        _pickedNotes.Clear();
                        _pickedBlocks.Clear();
                        _selected = marker;
                        _selectedBlock = -1;
                        PushUndo();
                        _draggingMarker = true;
                        _draggingTimeline = false;
                        _dragStartTime = chart.Notes[marker].Time;
                        _dragStartMouse = px;
                        SeekTo(TimeAt(px));
                        RefreshAll();
                        return;
                    }
                }

                _draggingMarker = false;
                _draggingTimeline = false;

                // Empty space in the note or block lanes: a click scrubs like before,
                // while dragging paints a selection box over notes and blocks. The
                // seek is deferred to release so a box drag never recentres the view.
                if (py >= NoteTop && py < BlockAreaBottom)
                {
                    _marqueePending = true;
                    _marqueeActive = false;
                    _marqueeShift = button.ShiftPressed;
                    _marqueeStart = new Vector2(Math.Clamp(px, TimelineLeft, TimelineRight), py);
                    _marqueeCurrent = _marqueeStart;
                    return;
                }

                _draggingTimeline = true;
                SeekTo(TimeAt(px));
                RefreshAll();
                return;
            }

            if (_marqueeActive)
            {
                ApplyMarqueeSelection(chart);
                _marqueeActive = false;
                _marqueePending = false;
                FinishMarqueeStatus();
                RefreshAll();
                _timeline.QueueRedraw();
                return;
            }

            if (_marqueePending)
            {
                SeekTo(TimeAt(_marqueeStart.X));
                _marqueePending = false;
                RefreshAll();
                _timeline.QueueRedraw();
                return;
            }

            if (_bossCueDragIndex >= 0)
            {
                if (_bossCueDragMoved && _bossCueDragIndex < chart.BossCues.Count)
                {
                    BossCue movedCue = chart.BossCues[_bossCueDragIndex];
                    chart.Sort();
                    _selectedBossCue = chart.BossCues.IndexOf(movedCue);
                    _music.MarkChartEdited();
                    _music.Player.Seek(Playhead);
                    RefreshBossPanelList();
                    SetStatus($"boss cue {_selectedBossCue + 1}: {movedCue.Kind} now at {movedCue.Time:0.00}s");
                    _timeline.QueueRedraw();
                    _gizmo.QueueRedraw();
                }

                _bossCueDragIndex = -1;
                _bossCueDragMoved = false;
                return;
            }

            if (_blockDragIndex >= 0)
            {
                FinishBlockDrag(chart);
            }

            _draggingMarker = false;
            _draggingTimeline = false;
            _timeline.QueueRedraw();
            return;
        }

        if (@event is InputEventMouseMotion motion)
        {
            if (_marqueePending || _marqueeActive)
            {
                Vector2 pos = new(Math.Clamp(motion.Position.X, TimelineLeft, TimelineRight),
                    Math.Clamp(motion.Position.Y, 0f, LyricBottom));

                if (!_marqueeActive)
                {
                    if ((pos - _marqueeStart).Length() < MarqueeThreshold)
                    {
                        return;
                    }

                    BeginMarqueeSelection(chart);
                    _marqueeActive = true;
                    _marqueePending = false;
                }

                _marqueeCurrent = pos;
                ApplyMarqueeSelection(chart);
                SetStatus($"{_pickedNotes.Count} note(s), {_pickedBlocks.Count} block(s) in box");
                _timeline.QueueRedraw();
                return;
            }

            if (_bossCueDragIndex >= 0 && _bossCueDragIndex < chart.BossCues.Count)
            {
                if (!_bossCueDragMoved)
                {
                    if (MathF.Abs(motion.Position.X - _bossCueDragMouse) < 1f)
                    {
                        return;
                    }

                    PushUndo();
                    _bossCueDragMoved = true;
                }

                BossCue cue = chart.BossCues[_bossCueDragIndex];
                float delta = (motion.Position.X - _bossCueDragMouse)
                              * (_viewSeconds / (TimelineRight - TimelineLeft));
                float duration = Math.Max(1f, _music.Analysis?.Duration ?? chart.Duration);
                float newTime = Math.Clamp(_bossCueDragStartTime + delta, 0f, duration);
                cue.Time = MathF.Round(newTime * 100f) / 100f;
                cue.Block = string.Empty;
                chart.Sort();
                _selectedBossCue = chart.BossCues.IndexOf(cue);
                _bossCueDragIndex = _selectedBossCue;
                _music.MarkChartEdited();
                _music.Player.Seek(Playhead);
                RefreshBossPanelList();
                SetStatus($"boss cue {_selectedBossCue + 1}: {cue.Kind} at {cue.Time:0.00}s");
                _timeline.QueueRedraw();
                _gizmo.QueueRedraw();
                return;
            }

            if (_blockDragIndex >= 0 && _blockDragIndex < chart.Blocks.Count)
            {
                ChartBlock block = chart.Blocks[_blockDragIndex];
                float delta = (motion.Position.X - _blockDragMouse)
                              * (_viewSeconds / (TimelineRight - TimelineLeft));
                float duration = Math.Max(1f, _music.Analysis?.Duration ?? chart.Duration);
                float length = Math.Max(0.15f, _blockDragEnd - _blockDragStart);

                if (_blockDragMode == 1)
                {
                    block.Start = Math.Clamp(_blockDragStart + delta, 0f, block.End - 0.15f);
                }
                else if (_blockDragMode == 2)
                {
                    block.End = Math.Clamp(_blockDragEnd + delta, block.Start + 0.15f, duration);
                }
                else
                {
                    block.Start = Math.Clamp(_blockDragStart + delta, 0f, duration - length);
                    block.End = block.Start + length;

                    // Dragging the body up or down moves the block to another lane.
                    // Past lane 4 the extra lanes (5..12) are revealed as the pointer
                    // goes down; they stay visible for the rest of the drag.
                    int lane = LaneAtY(motion.Position.Y);

                    if (lane >= _visibleBlockLanes)
                    {
                        _visibleBlockLanes = Math.Min(MaxBlockLanes, lane + 1);
                    }

                    if (lane != block.Lane)
                    {
                        block.Lane = lane;
                        SetStatus($"'{block.Pattern}' -> lane {lane + 1}  {block.Start:0.00}-{block.End:0.00}s");
                        _timeline.QueueRedraw();
                    }
                    else if (ExtraLanesShown)
                    {
                        _timeline.QueueRedraw();
                    }
                }

                return;
            }

            if (_draggingTimeline)
            {
                SeekTo(TimeAt(motion.Position.X));
                return;
            }

            if (!_draggingMarker || SelectedNote(chart) is not { } note)
            {
                return;
            }

            float drag = (motion.Position.X - _dragStartMouse)
                          * (_viewSeconds / (TimelineRight - TimelineLeft));

            note.Time = Math.Max(0f, chart.Quantise(_dragStartTime + drag, 0.0625f));
            Edited();
            RefreshFields(chart);
        }
    }

    private Rect2 MarqueeRect() => new(
        MathF.Min(_marqueeStart.X, _marqueeCurrent.X),
        MathF.Min(_marqueeStart.Y, _marqueeCurrent.Y),
        MathF.Abs(_marqueeCurrent.X - _marqueeStart.X),
        MathF.Abs(_marqueeCurrent.Y - _marqueeStart.Y));

    /// <summary>
    /// Called once the box drag actually starts: snapshots the existing shift-picked
    /// items when Shift is held, otherwise clears the selection before box picking.
    /// </summary>
    private void BeginMarqueeSelection(Chart chart)
    {
        _marqueeBaseNotes.Clear();
        _marqueeBaseBlocks.Clear();
        _selectedBossCue = -1;
        RefreshBossFields();

        if (_marqueeShift)
        {
            FoldSelectionIntoPicks(chart);
            _marqueeBaseNotes.UnionWith(_pickedNotes);
            _marqueeBaseBlocks.UnionWith(_pickedBlocks);
        }
        else
        {
            _pickedNotes.Clear();
            _pickedBlocks.Clear();
        }

        _selected = -1;
        _selectedBlock = -1;
    }

    /// <summary>
    /// Recomputes the multi-selection from the current marquee rectangle. The box
    /// picks hand-placed notes when it overlaps the note lane and visible pattern
    /// blocks it overlaps (in both time and lane) when it overlaps the block lanes.
    /// </summary>
    private void ApplyMarqueeSelection(Chart chart)
    {
        Rect2 rect = MarqueeRect();
        float timeA = TimeAt(rect.Position.X);
        float timeB = TimeAt(rect.End.X);

        if (timeA > timeB)
        {
            (timeA, timeB) = (timeB, timeA);
        }

        float y0 = rect.Position.Y;
        float y1 = rect.End.Y;
        _pickedNotes.Clear();
        _pickedNotes.UnionWith(_marqueeBaseNotes);
        _pickedBlocks.Clear();
        _pickedBlocks.UnionWith(_marqueeBaseBlocks);

        if (y0 <= NoteBottom && y1 >= NoteTop)
        {
            foreach (ChartNote note in chart.Notes)
            {
                // Notes generated by a block are edited through the block, not one by one.
                if (note.Block.Length > 0)
                {
                    continue;
                }

                if (note.Time >= timeA - 0.0001f && note.Time <= timeB + 0.0001f)
                {
                    _pickedNotes.Add(note);
                }
            }
        }

        if (y0 <= BlockAreaBottom && y1 >= BlockTop)
        {
            foreach (ChartBlock block in chart.Blocks)
            {
                if (block.Lane < 0 || block.Lane >= _visibleBlockLanes)
                {
                    continue;
                }

                float laneTop = LaneTop(block.Lane);
                float laneBottom = laneTop + LaneHeight(block.Lane);

                if (y1 < laneTop || y0 > laneBottom)
                {
                    continue;
                }

                if (block.End >= timeA - 0.0001f && block.Start <= timeB + 0.0001f)
                {
                    _pickedBlocks.Add(block);
                }
            }
        }

        _selected = _pickedNotes.Count > 0 ? AnyPickedNoteIndex(chart) : -1;
        _selectedBlock = -1;
    }

    private void FinishMarqueeStatus()
    {
        SetStatus($"{_pickedNotes.Count} note(s), {_pickedBlocks.Count} block(s) selected");
    }

    /// <summary>
    /// Block under a click in a lane, plus which edge was grabbed. The currently
    /// selected block wins over every other block; picked blocks come next, then the
    /// topmost block in drawing order.
    /// </summary>
    private int BlockAt(Chart chart, int lane, float x, out bool leftEdge, out bool rightEdge)
    {
        leftEdge = false;
        rightEdge = false;

        int chosen = -1;
        bool chosenLeft = false;
        bool chosenRight = false;
        int pickedHit = -1;
        bool pickedLeft = false;
        bool pickedRight = false;
        int topHit = -1;
        bool topLeft = false;
        bool topRight = false;

        for (int i = chart.Blocks.Count - 1; i >= 0; i--)
        {
            ChartBlock block = chart.Blocks[i];

            if (block.Lane != lane)
            {
                continue;
            }

            float x0 = XAt(block.Start);
            float x1 = XAt(block.End);

            if (x < MathF.Min(x0, x1) - 6f || x > MathF.Max(x0, x1) + 6f)
            {
                continue;
            }

            bool left = MathF.Abs(x - x0) <= 6f;
            bool right = MathF.Abs(x - x1) <= 6f;

            if (topHit < 0)
            {
                topHit = i;
                topLeft = left;
                topRight = right;
            }

            if (i == _selectedBlock)
            {
                chosen = i;
                chosenLeft = left;
                chosenRight = right;
                break;
            }

            if (pickedHit < 0 && _pickedBlocks.Contains(block))
            {
                pickedHit = i;
                pickedLeft = left;
                pickedRight = right;
            }
        }

        if (chosen < 0 && pickedHit >= 0)
        {
            chosen = pickedHit;
            chosenLeft = pickedLeft;
            chosenRight = pickedRight;
        }

        if (chosen < 0 && topHit >= 0)
        {
            chosen = topHit;
            chosenLeft = topLeft;
            chosenRight = topRight;
        }

        leftEdge = chosenLeft;
        rightEdge = chosenRight;
        return chosen;
    }

    /// <summary>Adds the single-selection note/block to the shift-picked sets and clears the singles.</summary>
    private void FoldSelectionIntoPicks(Chart chart)
    {
        if (_selected >= 0 && _selected < chart.Notes.Count)
        {
            _pickedNotes.Add(chart.Notes[_selected]);
        }

        if (_selectedBlock >= 0 && _selectedBlock < chart.Blocks.Count)
        {
            _pickedBlocks.Add(chart.Blocks[_selectedBlock]);
        }

        _selected = -1;
        _selectedBlock = -1;
    }

    private int AnyPickedNoteIndex(Chart chart)
    {
        for (int i = 0; i < chart.Notes.Count; i++)
        {
            if (_pickedNotes.Contains(chart.Notes[i]))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Rebuilds the pattern dropdown from the chart's pattern definitions.</summary>
    private void RefreshPatternList()
    {
        Chart? chart = _music.Chart;
        string? previous = _patternPick.ItemCount > 0 ? _patternPick.GetItemText(_patternPick.Selected) : null;

        _patternPick.Clear();

        if (chart == null)
        {
            return;
        }

        foreach (ChartScript.Pattern pattern in chart.Patterns)
        {
            _patternPick.AddItem(pattern.Name);

            if (previous != null && string.Equals(previous, pattern.Name, StringComparison.OrdinalIgnoreCase))
            {
                _patternPick.Selected = _patternPick.ItemCount - 1;
            }
        }
    }

    /// <summary>Places a new block of the chosen pattern at the play head.</summary>
    private void AddBlockAtPlayhead()
    {
        Chart? chart = _music.Chart;

        if (chart == null || _patternPick.ItemCount == 0)
        {
            SetStatus("this chart has no patterns to place");
            return;
        }

        string name = _patternPick.GetItemText(Math.Max(0, _patternPick.Selected));

        // Start exactly at the play head (quantising to the beat grid moved it away
        // from where the user clicked / selected).
        float start = Math.Max(0f, Playhead);

        // Keep the selected block's lane, otherwise take the first lane free here.
        float length = Math.Max(2f, chart.BeatSeconds * 8f);
        float end = start + length;

        // Pack onto the first lane that is free for the whole new block; if every
        // lane is busy, use the one whose last block ends earliest.
        int lane = 0;
        float bestEnd = float.MaxValue;

        for (int candidate = 0; candidate < MaxBlockLanes; candidate++)
        {
            float laneEnd = 0f;

            foreach (ChartBlock block in chart.Blocks)
            {
                if (block.Lane == candidate && block.End > laneEnd)
                {
                    laneEnd = block.End;
                }
            }

            bool overlaps = chart.Blocks.Exists(block => block.Lane == candidate
                                                         && start < block.End && end > block.Start);

            if (!overlaps)
            {
                lane = candidate;
                bestEnd = -1f;
                break;
            }

            if (laneEnd < bestEnd)
            {
                bestEnd = laneEnd;
                lane = candidate;
            }
        }

        PushUndo();

        var created = new ChartBlock
        {
            Start = start,
            End = end,
            Pattern = name,
            Lane = lane,
            Id = $"b{++_blockIdSerial}",
        };

        chart.Blocks.Add(created);
        ChartScript.CompileBlock(chart, created);
        chart.Sort();
        _music.MarkChartEdited();
        _music.Player.Seek(Playhead);
        _selectedBlock = chart.Blocks.Count - 1;
        SyncVisibleBlockLanes();
        SetStatus($"added '{name}' {created.Start:0.00}-{created.End:0.00}s on lane {lane + 1}");
        _timeline.QueueRedraw();
    }

    private void FinishBlockDrag(Chart chart)
    {        if (_blockDragIndex < 0 || _blockDragIndex >= chart.Blocks.Count)
        {
            _blockDragIndex = -1;
            return;
        }

        ChartBlock block = chart.Blocks[_blockDragIndex];
        ChartScript.CompileBlock(chart, block);
        chart.Sort();
        _music.MarkChartEdited();
        _music.Player.Seek(Playhead);
        _blockDragIndex = -1;
        SyncVisibleBlockLanes();
        SetStatus($"block '{block.Pattern}' now {block.Start:0.00}-{block.End:0.00}s on lane {block.Lane + 1} " +
                  $"({block.End - block.Start:0.00}s)");
        _timeline.QueueRedraw();
    }

    /// <summary>
    /// Shows 4 lanes by default, or enough lanes to include the highest lane in use
    /// (up to 12). During a block drag expansion is driven by the mouse position.
    /// </summary>
    private void SyncVisibleBlockLanes()
    {
        if (_blockDragIndex >= 0)
        {
            return;
        }

        int lanes = DefaultBlockLanes;
        Chart? chart = _music.Chart;

        if (chart != null)
        {
            foreach (ChartBlock block in chart.Blocks)
            {
                if (block.Lane >= DefaultBlockLanes)
                {
                    lanes = Math.Max(lanes, block.Lane + 1);
                }
            }
        }

        _visibleBlockLanes = Math.Clamp(lanes, DefaultBlockLanes, MaxBlockLanes);
    }

    private void RefreshAll()
    {
        Chart? chart = _music.Chart;

        SyncVisibleBlockLanes();

        if (chart != null)
        {
            RefreshFields(chart);
        }

        RefreshTransport();
        _timeline.QueueRedraw();
        _gizmo.QueueRedraw();
    }

    // ---------------------------------------------------------------------
    // Drawing: timeline, sections, lyrics, and the playfield gizmo
    // ---------------------------------------------------------------------

    private void OnTimelineDraw()
    {
        Chart? chart = _music.Chart;

        if (!Active || chart == null)
        {
            return;
        }

        DrawTimeline(chart);
    }

    private void OnGizmoDraw()
    {
        Chart? chart = _music.Chart;

        if (!Active || chart == null)
        {
            return;
        }

        DrawGizmo(chart);
    }

    private void DrawTimeline(Chart chart)
    {
        float width = TimelineRight - TimelineLeft;
        float start = _viewCentre - _viewSeconds * 0.5f;
        float end = _viewCentre + _viewSeconds * 0.5f;
        Font font = ThemeDB.FallbackFont;

        // Lane backgrounds: ruler, note ticks, pattern blocks, spectrogram, lyrics.
        _timeline.DrawRect(new Rect2(0, 0, width, RulerBottom), new Color(0.10f, 0.15f, 0.24f, 0.95f));
        _timeline.DrawRect(new Rect2(0, RulerBottom, width, NoteBottom - RulerBottom),
            new Color(0.035f, 0.05f, 0.085f, 0.95f));
        _timeline.DrawRect(new Rect2(0, NoteBottom, width, BossLaneTop - NoteBottom),
            new Color(0.04f, 0.045f, 0.07f, 0.95f));
        _timeline.DrawRect(new Rect2(0, BossLaneTop, width, BossLaneBottom - BossLaneTop),
            new Color(0.065f, 0.045f, 0.08f, 0.95f));
        _timeline.DrawRect(new Rect2(0, BossLaneBottom, width, BlockTop - BossLaneBottom),
            new Color(0.04f, 0.045f, 0.07f, 0.95f));
        _timeline.DrawRect(new Rect2(0, BlockTop, width, BlockAreaBottom - BlockTop),
            new Color(0.045f, 0.055f, 0.09f, 0.95f));
        _timeline.DrawRect(new Rect2(0, SpecTop, width, SpecBottom - SpecTop),
            new Color(0.015f, 0.02f, 0.04f, 0.98f));
        _timeline.DrawRect(new Rect2(0, LyricTop, width, LyricBottom - LyricTop),
            new Color(0.03f, 0.035f, 0.06f, 0.95f));

        for (int lane = 1; lane < _visibleBlockLanes; lane++)
        {
            float y = LaneTop(lane);
            _timeline.DrawLine(new Vector2(0, y), new Vector2(width, y),
                new Color(0.35f, 0.45f, 0.6f, 0.18f), 1f);
        }

        // Beat grid across the note and block lanes.
        float gridBottom = BlockAreaBottom;
        float step = chart.BeatSeconds * 0.25f;
        float first = MathF.Floor(start / step) * step;

        for (float t = first; t < end; t += step)
        {
            float x = XAt(t);

            if (x < 0 || x > width)
            {
                continue;
            }

            bool bar = MathF.Abs((t - chart.Offset) % (chart.BeatSeconds * chart.BeatsPerBar)) < step * 0.5f;
            _timeline.DrawLine(new Vector2(x, RulerBottom), new Vector2(x, gridBottom),
                bar ? new Color(0.5f, 0.85f, 0.95f, 0.25f) : new Color(0.4f, 0.5f, 0.65f, 0.08f),
                bar ? 1.2f : 1f);
        }

        // One label per second under the ruler.
        int firstSecond = Math.Max(0, (int)MathF.Ceiling(start));
        int lastSecond = (int)MathF.Floor(end);

        for (int second = firstSecond; second <= lastSecond; second++)
        {
            float x = XAt(second);

            if (x < 8f || x > width - 20f)
            {
                continue;
            }

            _timeline.DrawString(font, new Vector2(x + 2f, 12f), $"{second}s",
                HorizontalAlignment.Left, -1, 9, new Color(0.55f, 0.7f, 0.85f, 0.9f));
        }

        // Sections.
        foreach ((float time, string mood) in chart.Sections)
        {
            float x = XAt(time);

            if (x < -20 || x > width + 20)
            {
                continue;
            }

            _timeline.DrawLine(new Vector2(x, RulerBottom), new Vector2(x, LyricBottom),
                new Color(1f, 0.85f, 0.45f, 0.35f), 1.2f);
            _timeline.DrawString(font, new Vector2(x + 3f, NoteTop + 8f), mood,
                HorizontalAlignment.Left, -1, 8, new Color(1f, 0.85f, 0.5f, 0.8f));
        }

        // Boss-movement cues: a marker in the thin boss lane under the note ticks.
        _timeline.DrawString(font, new Vector2(2f, BossLaneTop + 7.5f), "boss",
            HorizontalAlignment.Left, -1, 7, new Color(0.72f, 0.6f, 0.9f, 0.45f));

        for (int i = 0; i < chart.BossCues.Count; i++)
        {
            BossCue cue = chart.BossCues[i];
            float x = XAt(cue.Time);

            if (x < -4f || x > width + 4f)
            {
                continue;
            }

            Color cueColour = cue.Kind switch
            {
                BossCueKind.Patrol => new Color(0.72f, 0.52f, 1f, 0.95f),
                BossCueKind.Stay => new Color(0.4f, 0.92f, 0.82f, 0.95f),
                _ => new Color(1f, 0.82f, 0.35f, 0.95f),
            };

            bool selectedCue = i == _selectedBossCue;
            _timeline.DrawLine(new Vector2(x, BossLaneTop + 1f), new Vector2(x, BossLaneBottom - 1f),
                selectedCue ? Colors.White : cueColour, selectedCue ? 2.2f : 1.3f);
            _timeline.DrawCircle(new Vector2(x, (BossLaneTop + BossLaneBottom) * 0.5f),
                selectedCue ? 3.6f : 2.6f, cueColour);
        }

        // Note ticks.
        float laneTop = NoteTop + 2f;
        float laneBottom = NoteBottom - 3f;
        float laneHeight = laneBottom - laneTop;
        int firstNote = chart.NoteIndexAfter(start);

        for (int i = firstNote; i < chart.Notes.Count; i++)
        {
            ChartNote note = chart.Notes[i];

            if (note.Time > end)
            {
                break;
            }

            float x = XAt(note.Time);

            if (note.Block.Length > 0)
            {
                // Owned by a block: the block itself is the thing to drag.
                _timeline.DrawRect(new Rect2(x - 0.5f, laneTop, 1f, laneHeight),
                    new Color(note.ColorValue.R, note.ColorValue.G, note.ColorValue.B, 0.25f));
                continue;
            }

            if (i == _selected || _pickedNotes.Contains(note))
            {
                _timeline.DrawRect(new Rect2(x - 3.5f, laneTop - 1f, 7f, laneHeight + 2f), Colors.White);
                _timeline.DrawRect(new Rect2(x - 2f, laneTop + 1f, 4f, laneHeight - 2f), note.ColorValue);
            }
            else
            {
                _timeline.DrawRect(new Rect2(x - 1f, laneBottom - laneHeight * 0.8f, 2f, laneHeight * 0.8f),
                    new Color(note.ColorValue.R, note.ColorValue.G, note.ColorValue.B, 0.8f));
            }
        }

        // Pattern blocks.
        for (int i = 0; i < chart.Blocks.Count; i++)
        {
            ChartBlock block = chart.Blocks[i];

            if (block.Lane < 0 || block.Lane >= _visibleBlockLanes)
            {
                continue;
            }

            float x0 = XAt(block.Start);
            float x1 = XAt(block.End);

            if (x1 < 0 || x0 > width)
            {
                continue;
            }

            x0 = MathF.Max(x0, 0f);
            x1 = MathF.Min(x1, width);

            bool extraLane = block.Lane >= DefaultBlockLanes;
            float y = LaneTop(block.Lane) + (extraLane ? 1f : 3f);
            float h = LaneHeight(block.Lane) - (extraLane ? 2f : 6f);
            Color colour = BlockColour(block.Pattern);

            _timeline.DrawRect(new Rect2(x0, y, MathF.Max(3f, x1 - x0), h), colour);

            if (i == _selectedBlock || _pickedBlocks.Contains(block))
            {
                _timeline.DrawRect(new Rect2(x0, y, MathF.Max(3f, x1 - x0), h),
                    new Color(1f, 1f, 1f, 0.18f));
                _timeline.DrawRect(new Rect2(x0, y, MathF.Max(3f, x1 - x0), h),
                    Colors.White, false, 1.5f);
            }

            if (x1 - x0 > 12f)
            {
                _timeline.DrawString(font, new Vector2(x0 + 4f, y + h * (extraLane ? 0.8f : 0.72f)),
                    block.Pattern, HorizontalAlignment.Left, x1 - x0 - 6f, extraLane ? 7 : 9,
                    new Color(1f, 1f, 1f, 0.9f));
            }
        }

        // Detected drum onsets in the thin strip between the block lanes and the
        // spectrogram: K orange, S pink, H teal, O grey. Pattern scripts can sync to
        // them with `repeat drums=K,S for=len`.
        float drumY = BlockAreaBottom + 1f;

        foreach ((float time, string kind) in chart.Drums)
        {
            if (time < start || time > end)
            {
                continue;
            }

            float x = XAt(time);
            Color drumColour = kind switch
            {
                "K" => new Color(1f, 0.6f, 0.25f, 0.9f),
                "S" => new Color(1f, 0.4f, 0.6f, 0.9f),
                "H" => new Color(0.4f, 0.9f, 0.85f, 0.9f),
                _ => new Color(0.65f, 0.7f, 0.8f, 0.6f),
            };

            _timeline.DrawRect(new Rect2(x - 1f, drumY, 2f, 4f), drumColour);
        }

        DrawSpectrum(start, end);

        // Lyrics, positioned at their time.
        foreach ((float time, string words) in chart.Lyrics)
        {
            float x = XAt(time);

            if (x < 0 || x > width)
            {
                continue;
            }

            _timeline.DrawLine(new Vector2(x, LyricTop + 2f), new Vector2(x, LyricBottom - 2f),
                new Color(0.65f, 0.8f, 1f, 0.5f), 1f);
            _timeline.DrawString(font, new Vector2(x + 3f, LyricTop + 13f), words,
                HorizontalAlignment.Left, width - x - 6f, 9, new Color(0.8f, 0.9f, 1f, 0.9f));
        }

        // Play head.
        float headX = XAt(Playhead);
        _timeline.DrawLine(new Vector2(headX, 0), new Vector2(headX, LyricBottom),
            new Color(1f, 0.4f, 0.45f), 2f);
        _timeline.DrawColoredPolygon(
            new[]
            {
                new Vector2(headX - 5f, 0), new Vector2(headX + 5f, 0),
                new Vector2(headX, 7f),
            },
            new Color(1f, 0.55f, 0.6f));

        if (_marqueeActive)
        {
            Rect2 box = MarqueeRect();
            _timeline.DrawRect(box, new Color(0.35f, 0.8f, 1f, 0.14f));
            _timeline.DrawRect(box, new Color(0.65f, 0.95f, 1f, 0.85f), false, 1.5f);
        }
    }

    private static Color BlockColour(string name)
    {
        int hash = 17;

        foreach (char c in name)
        {
            hash = hash * 31 + c;
        }

        return Color.FromHsv(Math.Abs(hash % 360) / 360f, 0.45f, 0.62f, 0.85f);
    }

    /// <summary>Draws the per-channel spectrogram: time across, 48 bands up.</summary>
    private void DrawSpectrum(float start, float end)
    {
        Spectrum? spectrum = _music.Spectrum;

        if (spectrum == null || spectrum.Frames == 0)
        {
            return;
        }

        if (_specPeakChannel != _specChannel || _specPeak <= 0f)
        {
            _specPeak = Math.Max(0.001f, spectrum.Peak(_specChannel));
            _specPeakChannel = _specChannel;
        }

        float[][] data = spectrum.Channel(_specChannel);
        float peak = _specPeak;
        float rowH = (SpecBottom - SpecTop) / Spectrum.BandCount;
        int first = Math.Max(0, (int)MathF.Floor(start * spectrum.Fps));
        int last = Math.Min(spectrum.Frames - 1, (int)MathF.Ceiling(end * spectrum.Fps));
        int stride = Math.Max(1, (int)MathF.Round(spectrum.Fps * _viewSeconds / 220f));
        float colW = MathF.Max(1f, (TimelineRight - TimelineLeft)
                                      / (_viewSeconds * spectrum.Fps) * stride);

        for (int f = first; f <= last; f += stride)
        {
            float x = XAt(f / (float)spectrum.Fps);

            if (x < 0 || x > TimelineRight)
            {
                continue;
            }

            for (int b = 0; b < Spectrum.BandCount; b += 2)
            {
                float v = Math.Clamp(data[b][f] / peak, 0f, 1f);
                var colour = new Color(0.12f + 0.8f * v, 0.18f + 0.6f * v, 0.5f - 0.25f * v, 0.95f);
                _timeline.DrawRect(new Rect2(x, SpecBottom - (b + 2) * rowH, colW, rowH * 2), colour);
            }
        }
    }

    /// <summary>Position dot + direction arrow for the selected note, dragged by mouse.</summary>
    private void DrawGizmo(Chart chart)
    {
        if (SelectedNote(chart) is { } note)
        {
            // Local space of the gizmo control, which sits at the playfield origin.
            Vector2 centre = new(note.X * FieldSize.X, note.Y * FieldSize.Y);
            Vector2 tip = centre + new Vector2(MathF.Cos(note.Angle), MathF.Sin(note.Angle)) * 44f;

            var accent = new Color(1f, 0.95f, 0.55f, 0.95f);

            _gizmo.DrawArc(centre, 13f, 0f, MathF.Tau, 28, accent, 1.5f, true);
            _gizmo.DrawCircle(centre, 4.5f, accent);
            _gizmo.DrawLine(centre, tip, accent, 2f);
            _gizmo.DrawLine(tip, tip + new Vector2(MathF.Cos(note.Angle + 2.6f), MathF.Sin(note.Angle + 2.6f)) * 9f,
                accent, 2f);
            _gizmo.DrawLine(tip, tip + new Vector2(MathF.Cos(note.Angle - 2.6f), MathF.Sin(note.Angle - 2.6f)) * 9f,
                accent, 2f);
            return;
        }

        if (SelectedBossCue(chart) is not { } cue)
        {
            return;
        }

        Vector2 bossCentre = new(cue.X * FieldSize.X, cue.Y * FieldSize.Y);
        Color bossAccent = cue.Kind switch
        {
            BossCueKind.Patrol => new Color(0.72f, 0.52f, 1f, 0.95f),
            BossCueKind.Stay => new Color(0.4f, 0.92f, 0.82f, 0.95f),
            _ => new Color(1f, 0.82f, 0.35f, 0.95f),
        };

        _gizmo.DrawArc(bossCentre, 14f, 0f, MathF.Tau, 28, bossAccent, 2f, true);
        _gizmo.DrawLine(bossCentre + new Vector2(-9f, 0f), bossCentre + new Vector2(9f, 0f), bossAccent, 1.5f);
        _gizmo.DrawLine(bossCentre + new Vector2(0f, -9f), bossCentre + new Vector2(0f, 9f), bossAccent, 1.5f);
        _gizmo.DrawCircle(bossCentre, 5f, bossAccent);
    }

    /// <summary>
    /// Space toggles playback and Esc closes panels or opens the pause menu - handled before the GUI so a focused
    /// spin box cannot eat the play key. Everything else in the editor is the mouse.
    /// </summary>
    public override void _Input(InputEvent @event)
    {
        if (!Active)
        {
            return;
        }

        if (@event is InputEventKey key && key.Pressed && !key.Echo)
        {
            // While a text box or the pattern editor has focus the keyboard belongs to
            // it; only Ctrl+Enter (apply pattern) and Esc (leave the text box) are ours.
            if (GetViewport().GuiGetFocusOwner() is TextEdit or LineEdit)
            {
                if (key.Keycode == Key.Enter && key.CtrlPressed && _patternCode.HasFocus())
                {
                    ApplyPatternText();
                    GetViewport().SetInputAsHandled();
                    return;
                }

                if (key.Keycode == Key.Escape)
                {
                    GetViewport().GuiReleaseFocus();
                    GetViewport().SetInputAsHandled();
                    return;
                }

                return;
            }

            switch (key.Keycode)
            {
                case Key.C when key.CtrlPressed:
                    CopySelection();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.X when key.CtrlPressed:
                    CutSelection();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.V when key.CtrlPressed:
                    PasteClipboard();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Delete:
                    DeleteNote();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Z when key.CtrlPressed:
                    if (key.ShiftPressed)
                    {
                        Redo();
                    }
                    else
                    {
                        Undo();
                    }

                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Y when key.CtrlPressed:
                    Redo();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Space:
                    TogglePlay();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Escape:
                    if (_patternPanel.Visible)
                    {
                        ClosePatternPanel();
                    }
                    else if (_bossPanel.Visible)
                    {
                        CloseBossPanel();
                    }
                    else if (_libraryPanel.Visible)
                    {
                        CloseLibraryPanel();
                    }
                    else
                    {
                        _game.OpenPauseFromEditor();
                    }

                    GetViewport().SetInputAsHandled();
                    return;

                default:
                    break;
            }
        }

        Chart? chart = _music.Chart;

        if (chart == null)
        {
            return;
        }

        Vector2 mouse = GetViewport().GetMousePosition();

        if (@event is InputEventMouseButton button && button.ButtonIndex == MouseButton.Left)
        {
            if (button.Pressed && SelectedNote(chart) is { } note)
            {
                Vector2 centre = FieldOrigin + new Vector2(note.X * FieldSize.X, note.Y * FieldSize.Y);
                Vector2 tip = centre + new Vector2(MathF.Cos(note.Angle), MathF.Sin(note.Angle)) * 44f;

                if (mouse.DistanceTo(centre) <= 10f)
                {
                    _draggingDot = true;
                    GetViewport().SetInputAsHandled();
                }
                else if (mouse.DistanceTo(tip) <= 12f || mouse.DistanceTo((centre + tip) * 0.5f) <= 10f)
                {
                    _draggingArrow = true;
                    GetViewport().SetInputAsHandled();
                }
            }
            else if (button.Pressed && SelectedBossCue(chart) is { } cue)
            {
                Vector2 centre = FieldOrigin + new Vector2(cue.X * FieldSize.X, cue.Y * FieldSize.Y);

                if (button.Position.DistanceTo(centre) <= 18f)
                {
                    _draggingBoss = true;
                    PushUndo();
                    cue.Block = string.Empty;
                    _music.MarkChartEdited();
                    GetViewport().SetInputAsHandled();
                }
            }
            else
            {
                _draggingDot = false;
                _draggingArrow = false;
                _draggingBoss = false;
            }

            return;
        }

        if (@event is not InputEventMouseMotion motion)
        {
            return;
        }

        if (_draggingBoss && SelectedBossCue(chart) is { } bossCue)
        {
            bossCue.X = Math.Clamp((motion.Position.X - FieldOrigin.X) / FieldSize.X, 0f, 1f);
            bossCue.Y = Math.Clamp((motion.Position.Y - FieldOrigin.Y) / FieldSize.Y, 0f, 1f);
            bossCue.Block = string.Empty;
            _music.MarkChartEdited();
            _music.Player.Seek(Playhead);
            RefreshBossPanelList();
            _timeline.QueueRedraw();
            _gizmo.QueueRedraw();
            GetViewport().SetInputAsHandled();
            return;
        }

        if (SelectedNote(chart) is not { } dragged)
        {
            return;
        }

        if (_draggingDot)
        {
            dragged.X = Math.Clamp((mouse.X - FieldOrigin.X) / FieldSize.X, 0f, 1f);
            dragged.Y = Math.Clamp((mouse.Y - FieldOrigin.Y) / FieldSize.Y, 0f, 1f);
            Edited();
            RefreshFields(chart);
            GetViewport().SetInputAsHandled();
        }
        else if (_draggingArrow)
        {
            Vector2 centre = FieldOrigin + new Vector2(dragged.X * FieldSize.X, dragged.Y * FieldSize.Y);
            dragged.Angle = (mouse - centre).Angle();
            Edited();
            RefreshFields(chart);
            GetViewport().SetInputAsHandled();
        }
    }
}
