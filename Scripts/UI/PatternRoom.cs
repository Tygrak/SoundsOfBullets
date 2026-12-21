using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Godot;
using SoundOfBullets.Charts;
using SoundOfBullets.Core;
using SoundOfBullets.Game;

namespace SoundOfBullets.UI;

/// <summary>
/// Pattern test room panel: pick a pattern from the common library, tweak its
/// eight colour slots, choose a common drum beat and BPM for drum-triggered
/// patterns, and watch it run for 60 seconds with controls over the playfield.
/// Lives in <c>Scenes/Main.tscn</c> under the <c>PatternRoom</c> node.
/// </summary>
public partial class PatternRoom : CanvasLayer
{
	private GameRoot _game = null!;
	private ItemList _list = null!;
	private OptionButton _filePick = null!;
	private Label _description = null!;
	private Label _timer = null!;
	private readonly ColorPickerButton[] _colours = new ColorPickerButton[PatternLibraryEntry.MaxColors];
	private HSlider _bpmSlider = null!;
	private Label _bpmValue = null!;
	private OptionButton _drumPick = null!;
	private OptionButton _bossPick = null!;
	private CheckButton _hitsToggle = null!;
	private CheckButton _hitboxToggle = null!;

	private readonly List<PatternLibraryEntry> _allEntries = new();
	private readonly List<string> _files = new();
	private readonly List<string> _fileLabels = new();
	private readonly List<PatternLibraryEntry> _entries = new(); // patterns in the selected file
	private int _selected = -1;
	private int _lastSecond = -1;
	private bool _lastPaused;
	private bool _binding;
	private bool _bound;
	private const float WatchInterval = 0.2f;
	private float _watchTimer;
	private string _patternStamp = string.Empty;

	public int SelectedIndex => _selected;

	public int EntryCount => _entries.Count;

	public int FileCountForTest => _files.Count;

	public string SelectedFileForTest =>
		_filePick.Selected >= 0 && _filePick.Selected < _fileLabels.Count
			? _fileLabels[_filePick.Selected]
			: string.Empty;

	/// <summary>Test hook: switch the file/picker group as if chosen in the dropdown.</summary>
	public void SelectFileForTest(string label)
	{
		for (int i = 0; i < _fileLabels.Count; i++)
		{
			if (_fileLabels[i].Contains(label, StringComparison.OrdinalIgnoreCase))
			{
				_binding = true;
				_filePick.Selected = i;
				_binding = false;
				PopulateFile(i, null);
				return;
			}
		}
	}

	/// <summary>Test hook: reload if library files changed, immediately.</summary>
	public bool CheckPatternFilesChangedForTest() => CheckPatternFilesChanged();

	public float BpmForTest => (float)_bpmSlider.Value;

	public int DrumBeatForTest => _drumPick.Selected;

	public int BossModeForTest => _bossPick.Selected;

	public bool HitsEnabled => _hitsToggle.ButtonPressed;

	public bool HitboxesEnabled => _hitboxToggle.ButtonPressed;

	/// <summary>Test hook: toggle the hitbox overlay as if clicking the checkbox.</summary>
	public void SetHitboxesForTest(bool enabled)
	{
		_hitboxToggle.ButtonPressed = enabled;
		HitboxOverlay.SetEnabled(enabled);
	}

	/// <summary>Keeps the checkbox in sync when H toggles the overlay globally.</summary>
	public void SyncHitboxToggle()
	{
		_hitboxToggle.SetPressedNoSignal(HitboxOverlay.Enabled);
	}

	public Color Colour1ForTest => _colours[0].Color;

	public Color ColourForTest(int slot) => _colours[Math.Clamp(slot, 0, _colours.Length - 1)].Color;

	/// <summary>Test hook: pick a named library pattern as if clicked in the list.</summary>
	public void SelectPatternForTest(string name)
	{
		for (int i = 0; i < _allEntries.Count; i++)
		{
			if (!_allEntries[i].Name.Contains(name, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}

			PatternLibraryEntry entry = _allEntries[i];
			int fileIndex = FileIndexOf(entry.File);

			if (fileIndex < 0)
			{
				return;
			}

			_binding = true;
			_filePick.Selected = fileIndex;
			_binding = false;
			PopulateFile(fileIndex, entry.Name);
			return;
		}
	}

	/// <summary>Test hook: change colour slots via the pickers (extra slots keep their values).</summary>
	public void SetColoursForTest(params Color[] colours)
	{
		_binding = true;

		for (int i = 0; i < Math.Min(colours.Length, _colours.Length); i++)
		{
			_colours[i].Color = colours[i];
		}

		_binding = false;
		OnColoursChanged();
	}

	/// <summary>Test hook: change BPM and drum beat as if dragged/selected in the UI.</summary>
	public void SetTimingForTest(float bpm, int beatIndex)
	{
		_binding = true;
		_bpmSlider.Value = Math.Clamp(bpm, (float)_bpmSlider.MinValue, (float)_bpmSlider.MaxValue);
		_bpmValue.Text = $"{(int)Math.Round(_bpmSlider.Value)} BPM";
		_drumPick.Selected = Math.Clamp(beatIndex, 0, PatternRoomDrums.Beats.Length - 1);
		_binding = false;
		Preview();
	}

	/// <summary>Test hook: change boss movement mode as if picked in the dropdown.</summary>
	public void SetBossModeForTest(int mode)
	{
		_binding = true;
		_bossPick.Selected = Math.Clamp(mode, 0, PatternRoomBossModes.Names.Length - 1);
		_binding = false;
		Preview();
	}

	/// <summary>Test hook: toggle taking hits as if clicking the checkbox.</summary>
	public void SetHitsEnabledForTest(bool enabled)
	{
		_hitsToggle.ButtonPressed = enabled;
		_game?.SetPatternRoomHits(enabled);
	}

	public override void _Ready()
	{
		_list = GetNode<ItemList>("List");
		_filePick = GetNode<OptionButton>("FilePick");
		_description = GetNode<Label>("Description");
		_timer = GetNode<Label>("Timer");
		for (int i = 0; i < _colours.Length; i++)
		{
			_colours[i] = GetNode<ColorPickerButton>($"Color{i + 1}");
		}

		_bpmSlider = GetNode<HSlider>("BpmSlider");
		_bpmValue = GetNode<Label>("BpmValue");
		_drumPick = GetNode<OptionButton>("DrumPick");
		_bossPick = GetNode<OptionButton>("BossPick");
		_hitsToggle = GetNode<CheckButton>("HitsToggle");
		_hitboxToggle = GetNode<CheckButton>("HitboxToggle");
		_hitboxToggle.ButtonPressed = HitboxOverlay.Enabled;

		foreach (PatternRoomDrums.Beat beat in PatternRoomDrums.Beats)
		{
			_drumPick.AddItem(beat.Name);
		}

		foreach (string bossModeName in PatternRoomBossModes.Names)
		{
			_bossPick.AddItem(bossModeName);
		}

		float bpm = 120f;

		if (float.TryParse(OS.GetEnvironment("SOB_ROOMBPM"), NumberStyles.Float,
				CultureInfo.InvariantCulture, out float envBpm))
		{
			bpm = Math.Clamp(envBpm, (float)_bpmSlider.MinValue, (float)_bpmSlider.MaxValue);
		}

		_bpmSlider.Value = bpm;
		_bpmValue.Text = $"{(int)Math.Round(bpm)} BPM";

		int beatIndex = PatternRoomDrums.DefaultBeatIndex;
		string envBeat = OS.GetEnvironment("SOB_ROOMDRUMS");

		if (!string.IsNullOrEmpty(envBeat))
		{
			for (int i = 0; i < PatternRoomDrums.Beats.Length; i++)
			{
				if (PatternRoomDrums.Beats[i].Name.Contains(envBeat, StringComparison.OrdinalIgnoreCase))
				{
					beatIndex = i;
					break;
				}
			}
		}

		_drumPick.Selected = beatIndex;
		int bossMode = PatternRoomBossModes.DefaultMode;
		bossMode = PatternRoomBossModes.Resolve(OS.GetEnvironment("SOB_ROOMBOSS"), bossMode);
		_bossPick.Selected = bossMode;

		_list.ItemSelected += OnItemSelected;
		_filePick.ItemSelected += OnFileSelected;
		foreach (ColorPickerButton picker in _colours)
		{
			picker.ColorChanged += _ => OnColoursChanged();
		}

		_bpmSlider.ValueChanged += OnBpmChanged;
		_drumPick.ItemSelected += OnDrumBeatSelected;
		_bossPick.ItemSelected += OnBossModeSelected;
		_hitsToggle.Toggled += OnHitsToggled;
		_hitboxToggle.Toggled += OnHitboxToggled;
		GetNode<Button>("Replay").Pressed += Replay;
		GetNode<Button>("BackButton").Pressed += BackToMenu;
		Visible = false;
	}

	public void Bind(GameRoot game)
	{
		_game = game;
		_bound = true;
		ReloadLibrary();
	}

	public override void _Process(double delta)
	{
		if (!Visible || !_bound || _game == null)
		{
			return;
		}

		_watchTimer += (float)delta;

		if (_watchTimer >= WatchInterval)
		{
			_watchTimer = 0f;
			CheckPatternFilesChanged();
		}
	}

	/// <summary>

	/// Reloads when any .sob file in Patterns/ or user://Patterns changes on disk,
	/// keeping the current pattern (if it still exists) and colour choices.
	/// </summary>
	private bool CheckPatternFilesChanged()
	{
		string stamp = PatternLibrary.ComputeStamp();

		if (stamp == _patternStamp)
		{
			return false;
		}

		ReloadLibrary(preserveSelection: true);
		GD.Print($"PATTERNROOM library reloaded ({_allEntries.Count} patterns in {_files.Count} files)");
		return true;
	}

	private void ReloadLibrary(bool preserveSelection = false)
	{
		string? previousName = preserveSelection && _selected >= 0 && _selected < _entries.Count
			? _entries[_selected].Name
			: null;
		string? previousFile = preserveSelection && _filePick.Selected >= 0 && _filePick.Selected < _files.Count
			? _files[_filePick.Selected]
			: null;
		var previousColours = new Color[_colours.Length];

		for (int i = 0; i < _colours.Length; i++)
		{
			previousColours[i] = _colours[i].Color;
		}

		_allEntries.Clear();
		_allEntries.AddRange(PatternLibrary.LoadAll());
		_files.Clear();
		_fileLabels.Clear();

		var byFile = new Dictionary<string, List<PatternLibraryEntry>>(StringComparer.OrdinalIgnoreCase);

		foreach (PatternLibraryEntry entry in _allEntries)
		{
			if (!byFile.TryGetValue(entry.File, out List<PatternLibraryEntry>? list))
			{
				list = new List<PatternLibraryEntry>();
				byFile[entry.File] = list;
			}

			list.Add(entry);
		}

		var paths = new List<string>(byFile.Keys);
		paths.Sort((a, b) =>
		{
			int byLabel = string.Compare(Path.GetFileName(a), Path.GetFileName(b), StringComparison.OrdinalIgnoreCase);
			return byLabel != 0 ? byLabel : string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
		});

		_binding = true;
		_filePick.Clear();

		foreach (string path in paths)
		{
			_files.Add(path);
			string label = $"{Path.GetFileName(path)} ({byFile[path].Count})";
			_fileLabels.Add(label);
			_filePick.AddItem(label);
		}

		_binding = false;

		if (_allEntries.Count == 0)
		{
			_entries.Clear();
			_binding = true;
			_list.Clear();
			_binding = false;
			_selected = -1;
			_description.Text = "No patterns found in Patterns/ (project) or user://Patterns.";
			_timer.Text = "0 / 60 s";
			_patternStamp = PatternLibrary.ComputeStamp();
			_watchTimer = 0f;
			return;
		}

		string? wantedName = previousName;
		string? env = previousName == null ? OS.GetEnvironment("SOB_PATTERNROOM") : null;

		if (!string.IsNullOrEmpty(env))
		{
			for (int i = 0; i < _allEntries.Count; i++)
			{
				if (_allEntries[i].Name.Contains(env, StringComparison.OrdinalIgnoreCase))
				{
					wantedName = _allEntries[i].Name;
					break;
				}
			}
		}

		string? targetFile = previousFile;

		if (wantedName != null)
		{
			for (int i = 0; i < _allEntries.Count; i++)
			{
				if (string.Equals(_allEntries[i].Name, wantedName, StringComparison.OrdinalIgnoreCase))
				{
					targetFile = _allEntries[i].File;
					break;
				}
			}
		}

		int fileIndex = targetFile != null ? FileIndexOf(targetFile) : -1;

		if (fileIndex < 0)
		{
			fileIndex = 0;
		}

		_binding = true;
		_filePick.Selected = fileIndex;
		_binding = false;
		PopulateFile(fileIndex, wantedName, preserveSelection, previousColours);
		_patternStamp = PatternLibrary.ComputeStamp();
		_watchTimer = 0f;
	}

	private int FileIndexOf(string file)
	{
		for (int i = 0; i < _files.Count; i++)
		{
			if (string.Equals(_files[i], file, StringComparison.OrdinalIgnoreCase))
			{
				return i;
			}
		}

		return -1;
	}

	/// <summary>Shows only the patterns from one library file in the list.</summary>
	private void PopulateFile(int fileIndex, string? wantedPatternName,
		bool preserveColours = false, Color[]? previousColours = null)
	{
		_entries.Clear();

		if (fileIndex >= 0 && fileIndex < _files.Count)
		{
			string path = _files[fileIndex];

			foreach (PatternLibraryEntry entry in _allEntries)
			{
				if (string.Equals(entry.File, path, StringComparison.OrdinalIgnoreCase))
				{
					_entries.Add(entry);
				}
			}
		}

		_binding = true;
		_list.Clear();

		foreach (PatternLibraryEntry entry in _entries)
		{
			_list.AddItem(entry.Name);
		}

		if (_entries.Count == 0)
		{
			_binding = false;
			_selected = -1;
			_description.Text = "No patterns in this file.";
			return;
		}

		int wanted = 0;

		if (wantedPatternName != null)
		{
			for (int i = 0; i < _entries.Count; i++)
			{
				if (string.Equals(_entries[i].Name, wantedPatternName, StringComparison.OrdinalIgnoreCase))
				{
					wanted = i;
					break;
				}
			}
		}

		_list.Select(wanted);
		_selected = wanted;
		_binding = false;
		LoadSelectedEntry(preserveColours, previousColours);
	}

	/// <summary>Shows the panel and starts the selected preview.</summary>
	public void Activate()
	{
		Visible = true;
		ReloadLibrary();
		// Never hold keyboard focus: arrow keys belong to the player here, not the list.
		_list.ReleaseFocus();
		GetViewport().GuiReleaseFocus();
	}

	private void OnItemSelected(long index)
	{
		if (_binding || index < 0 || index >= _entries.Count)
		{
			return;
		}

		_selected = (int)index;
		LoadSelectedEntry();
	}

	private void OnFileSelected(long index)
	{
		if (_binding || index < 0 || index >= _files.Count)
		{
			return;
		}

		PopulateFile((int)index, null);
	}

	private void LoadSelectedEntry(bool preserveColours = false, Color[]? colours = null)
	{
		if (_selected < 0 || _selected >= _entries.Count)
		{
			return;
		}

		PatternLibraryEntry entry = _entries[_selected];
		_binding = true;

		for (int i = 0; i < _colours.Length; i++)
		{
			_colours[i].Color = preserveColours && colours != null && i < colours.Length
				? colours[i]
				: entry.Colors[i];
		}

		_binding = false;

		string tags = entry.Tags.Length > 0 ? $"  [{entry.Tags}]" : string.Empty;
		string family = !string.IsNullOrWhiteSpace(entry.Family) ? $"  <family: {entry.Family}>" : string.Empty;
		_description.Text = entry.Description + family + tags;
		Preview();
	}

	private void OnColoursChanged()
	{
		if (_binding || _selected < 0 || _selected >= _entries.Count || _game == null)
		{
			return;
		}

		Preview();
	}

	private void OnBpmChanged(double value)
	{
		_bpmValue.Text = $"{(int)Math.Round(value)} BPM";

		if (!_binding)
		{
			Preview();
		}
	}

	private void OnDrumBeatSelected(long index)
	{
		if (!_binding)
		{
			Preview();
		}
	}

	private void OnBossModeSelected(long index)
	{
		if (!_binding)
		{
			Preview();
		}
	}

	private void OnHitsToggled(bool enabled)
	{
		_game?.SetPatternRoomHits(enabled);
	}

	private void OnHitboxToggled(bool enabled)
	{
		HitboxOverlay.SetEnabled(enabled);
	}

	private void Replay()
	{
		if (_selected >= 0 && _selected < _entries.Count && _game != null)
		{
			Preview();
		}
	}

	private void Preview()
	{
		if (_selected < 0 || _selected >= _entries.Count || _game == null)
		{
			return;
		}

		_lastSecond = -1;
		_lastPaused = false;
		var colours = new Color[_colours.Length];

		for (int i = 0; i < _colours.Length; i++)
		{
			colours[i] = _colours[i].Color;
		}

		_game.PreviewPattern(_entries[_selected], colours,
			(float)_bpmSlider.Value, _drumPick.Selected, _bossPick.Selected);
	}

	/// <summary>Test hook: toggle pattern Room pause/resume.</summary>
	public void TogglePauseForTest()
	{
		_game?.TogglePatternRoomPause();
	}

	/// <summary>Called by GameRoot while the room is running.</summary>
	public void UpdateTimer(float time, float duration, bool paused = false)
	{
		int second = (int)time;

		if (second == _lastSecond && paused == _lastPaused)
		{
			return;
		}

		_lastSecond = second;
		_lastPaused = paused;
		_timer.Text = paused ? $"{second:00}s / {duration:0}s  PAUSED" : $"{second:00}s / {duration:0}s";
	}

	private void BackToMenu()
	{
		Session.Clear();
		GetTree().ChangeSceneToFile("res://Scenes/Menu.tscn");
	}

	public override void _UnhandledInput(InputEvent @event)
	{
		if (!Visible || @event is not InputEventKey key || !key.Pressed || key.Echo)
		{
			return;
		}

		if (key.Keycode == Key.Escape)
		{
			// Mark handled before changing scenes: BackToMenu removes this node from
			// the tree, after which GetViewport() returns null.
			GetViewport()?.SetInputAsHandled();
			BackToMenu();
		}
		else if (key.Keycode == Key.R)
		{
			Replay();
			GetViewport()?.SetInputAsHandled();
		}
		else if (key.Keycode is Key.Space or Key.P)
		{
			_game?.TogglePatternRoomPause();
			GetViewport()?.SetInputAsHandled();
		}
	}
}

/// <summary>
/// Boss movement options for the pattern test room. The game supports the default
/// sine patrol and staying put (BossCueKind.Patrol / Stay / Move); the room exposes
/// the two useful preview modes: the normal patrol and a static boss.
/// </summary>
public static class PatternRoomBossModes
{
	public const int Patrol = 0;
	public const int Static = 1;

	public static readonly string[] Names =
	{
		"Patrol (default)",
		"Static",
	};

	public static int DefaultMode => Patrol;

	public static int Resolve(string wanted, int fallback)
	{
		if (string.IsNullOrWhiteSpace(wanted))
		{
			return fallback;
		}

		for (int i = 0; i < Names.Length; i++)
		{
			if (Names[i].Contains(wanted, StringComparison.OrdinalIgnoreCase))
			{
				return i;
			}
		}

		return fallback;
	}
}

/// <summary>
/// Common drum beats for the pattern test room. Steps are sixteenth notes in a
/// four-beat bar; each beat fires ordinary K/S/H onsets that drum-triggered
/// patterns respond to.
/// </summary>
public static class PatternRoomDrums
{
	public sealed class Beat
	{
		public string Name = string.Empty;
		public int[] Kick = Array.Empty<int>();
		public int[] Snare = Array.Empty<int>();
		public int[] Hat = Array.Empty<int>();
	}

	private static readonly int[] Eighths = { 0, 2, 4, 6, 8, 10, 12, 14 };
	private static readonly int[] Backbeat = { 4, 12 };

	public static readonly Beat[] Beats =
	{
		new() { Name = "Basic 4/4", Kick = new[] { 0, 8 }, Snare = Backbeat, Hat = Eighths },
		new() { Name = "Four on the floor", Kick = new[] { 0, 4, 8, 12 }, Snare = Backbeat,
			Hat = new[] { 2, 6, 10, 14 } },
		new() { Name = "Rock beat", Kick = new[] { 0, 6, 8, 10 }, Snare = Backbeat, Hat = Eighths },
		new() { Name = "Half-time", Kick = new[] { 0, 10 }, Snare = new[] { 8 }, Hat = Eighths },
		new() { Name = "Breakbeat", Kick = new[] { 0, 3, 8, 11 }, Snare = Backbeat,
			Hat = new[] { 0, 2, 3, 4, 6, 8, 10, 11, 12, 14, 15 } },
		new() { Name = "Kick only", Kick = new[] { 0, 4, 8, 12 } },
		new() { Name = "Snare only", Snare = Backbeat },
		new() { Name = "Hi-hat only", Hat = Eighths },
		new() { Name = "No drums" },
	};

	/// <summary>Index of the "No drums" entry, selected by default in the test room.</summary>
	public static int DefaultBeatIndex
	{
		get
		{
			for (int i = 0; i < Beats.Length; i++)
			{
				if (Beats[i].Name == "No drums")
				{
					return i;
				}
			}

			return Math.Max(0, Beats.Length - 1);
		}
	}

	/// <summary>Builds the drum onsets for one 60-second preview at the given tempo.</summary>
	public static List<(float Time, string Kind)> Build(float bpm, int beatIndex, float duration)
	{
		var events = new List<(float Time, string Kind)>();

		if (bpm <= 1f || beatIndex < 0 || beatIndex >= Beats.Length)
		{
			return events;
		}

		Beat beat = Beats[beatIndex];
		float step = 60f / bpm / 4f;
		float bar = step * 16f;

		for (int barIndex = 0; barIndex * bar < duration; barIndex++)
		{
			float baseTime = barIndex * bar;

			foreach (int stepIndex in beat.Kick)
			{
				AddEvent(events, baseTime + stepIndex * step, "K", duration);
			}

			foreach (int stepIndex in beat.Snare)
			{
				AddEvent(events, baseTime + stepIndex * step, "S", duration);
			}

			foreach (int stepIndex in beat.Hat)
			{
				AddEvent(events, baseTime + stepIndex * step, "H", duration);
			}
		}

		events.Sort((a, b) => a.Time.CompareTo(b.Time));
		return events;
	}

	private static void AddEvent(List<(float Time, string Kind)> events, float time, string kind, float duration)
	{
		if (time >= 0f && time <= duration)
		{
			events.Add((time, kind));
		}
	}
}
