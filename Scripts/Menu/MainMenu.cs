using System;
using System.Collections.Generic;
using Godot;
using SoundOfBullets.Audio;
using SoundOfBullets.Charts;
using SoundOfBullets.Core;

namespace SoundOfBullets.Menu;

/// <summary>
/// Main menu: pick a track, then choose whether to play it or open it in the chart
/// editor.
///
/// The layout lives in <c>Scenes/Menu.tscn</c>; this script fills the list and the
/// detail panel and handles the keys that are not part of the list widget.
/// </summary>
public partial class MainMenu : Control
{
	private ItemList _songList = null!;
	private Label _detail = null!;
	private Label _status = null!;
	private Label _hint = null!;
	private Button _optionsButton = null!;
	private Button _patternRoomButton = null!;
	private Control _optionsOverlay = null!;
	private Button _optionsBack = null!;

	private SongLibrary _library = null!;
	private readonly List<string> _songs = new();
	private readonly Dictionary<string, (long Stamp, int Notes, int AuthorScore)> _chartInfoCache = new(StringComparer.OrdinalIgnoreCase);

	private int _selected;
	private float _statusAge = 99f;
	private string _statusText = string.Empty;
	private int _frames;

	public override void _Ready()
	{
		GameSettings.EnsureLoaded();

		_songList = GetNode<ItemList>("SongList");
		_detail = GetNode<Label>("Detail");
		_status = GetNode<Label>("Status");
		_hint = GetNode<Label>("Hint");
		_optionsButton = GetNode<Button>("OptionsButton");
		_patternRoomButton = GetNode<Button>("PatternRoomButton");
		_optionsOverlay = GetNode<Control>("OptionsOverlay");
		_optionsBack = GetNode<Button>("OptionsOverlay/Back");

		_optionsButton.Pressed += OpenOptions;
		_patternRoomButton.Pressed += OpenPatternRoom;
		_optionsBack.Pressed += CloseOptions;
		_optionsOverlay.Visible = false;

		_library = new SongLibrary();
		_library.Changed += Rebuild;

		_songList.ItemSelected += OnItemSelected;
		_songList.ItemActivated += OnItemActivated;

		Rebuild();
		_songList.GrabFocus();

		// SOB_SONG picks a starting track by name, handy for testing and for
		// launching straight into something.
		string wanted = OS.GetEnvironment("SOB_SONG");

		if (!string.IsNullOrEmpty(wanted))
		{
			for (int i = 0; i < _songs.Count; i++)
			{
				if (_songs[i].Contains(wanted, StringComparison.OrdinalIgnoreCase))
				{
					_selected = i;
					_songList.Select(i);
					_songList.EnsureCurrentIsVisible();
					UpdateDetail();
					break;
				}
			}
		}

		if (OS.GetEnvironment("SOB_OPENOPTS") == "1")
		{
			OpenOptions();
		}

		if (OS.GetEnvironment("SOB_EDITTEST") != string.Empty || OS.GetEnvironment("SOB_SKIPMENU") == "1")
		{
			GD.Print($"MENU: loaded ({_songs.Count} track(s))");
		}
	}

	public override void _ExitTree()
	{
		_library?.Dispose();
	}

	private void OpenOptions()
	{
		_optionsOverlay.Visible = true;
		_optionsBack.GrabFocus();
		_songList.ReleaseFocus();
	}

	private void OpenPatternRoom()
	{
		Session.Clear();
		Session.PatternRoom = true;
		Error error = GetTree().ChangeSceneToFile("res://Scenes/Main.tscn");

		if (error != Error.Ok)
		{
			GD.PrintErr($"MainMenu: cannot load the pattern test room: {error}");
		}
	}

	private void CloseOptions()
	{
		_optionsOverlay.Visible = false;
		_songList.GrabFocus();
	}

	private void Rebuild()
	{
		_songs.Clear();

		foreach (string path in _library.Songs)
		{
			_songs.Add(path);
		}

		_songList.Clear();

		foreach (string path in _songs)
		{
			_songList.AddItem(System.IO.Path.GetFileNameWithoutExtension(path));
		}

		if (_songs.Count == 0)
		{
			_detail.Text = "No tracks found.\n\n" +
						   "Put .mp3 / .ogg / .wav files in:\n" +
						   $"{ProjectSettings.GlobalizePath("user://TestData")}\n\n" +
						   "or in the project's TestData folder.\n\n" +
						   "ENTER starts the built-in stage instead.";
			SetStatus(string.Empty);
			return;
		}

		_selected = Math.Clamp(_selected, 0, _songs.Count - 1);
		_songList.Select(_selected);
		_songList.EnsureCurrentIsVisible();
		UpdateDetail();
	}

	private void OnItemSelected(long index)
	{
		_selected = (int)index;
		UpdateDetail();
	}

	private void OnItemActivated(long index)
	{
		_selected = (int)index;
		StartGame(edit: false);
	}

	private void UpdateDetail()
	{
		if (_selected < 0 || _selected >= _songs.Count)
		{
			return;
		}

		string song = _songs[_selected];
		string songName = System.IO.Path.GetFileNameWithoutExtension(song);
		string? chartFile = ChartStore.FindChartFile(songName);
		bool userSong = song.StartsWith("user://", StringComparison.OrdinalIgnoreCase);

		var detail = new List<string>
		{
			songName,
			string.Empty,
			userSong ? "from: user data folder" : "from: project TestData",
		};

		int authorScore = 0;

		if (chartFile != null)
		{
			(int Notes, int AuthorScore)? info = ChartInfo(chartFile);

			if (info.HasValue)
			{
				authorScore = info.Value.AuthorScore;
				detail.Add($"chart: {info.Value.Notes.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} notes");
			}
			else
			{
				detail.Add("chart: saved");
			}

			detail.Add("  " + System.IO.Path.GetFileName(chartFile));
		}
		else
		{
			detail.Add("chart: generated on load");
		}

		int best = HighScores.GetBest(songName);

		detail.Add(string.Empty);

		if (best > 0)
		{
			detail.Add($"high score: {best.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)}");

			if (authorScore > 0)
			{
				string grade = RunResult.GradeForScore(best, authorScore);
				int percent = RunResult.PercentOfAuthor(best, authorScore);
				detail.Add($"grade: {grade} - {percent}%");
			}
		}
		else
		{
			detail.Add("high score: -");
		}

		detail.Add(string.Empty);
		detail.Add($"{_selected + 1} / {_songs.Count} tracks");
		detail.Add(string.Empty);
		detail.Add("ENTER  play");
		detail.Add("E      edit chart");

		_detail.Text = string.Join("\n", detail);
	}

	private (int Notes, int AuthorScore)? ChartInfo(string path)
	{
		try
		{
			var info = new System.IO.FileInfo(path);

			if (!info.Exists)
			{
				return null;
			}

			long stamp = info.LastWriteTimeUtc.Ticks;

			if (_chartInfoCache.TryGetValue(path, out (long Stamp, int Notes, int AuthorScore) cached)
				&& cached.Stamp == stamp)
			{
				return (cached.Notes, cached.AuthorScore);
			}

			Chart? chart = ChartStore.TryLoad(path);

			if (chart == null || chart.Notes.Count == 0)
			{
				return null;
			}

			_chartInfoCache[path] = (stamp, chart.Notes.Count, chart.AuthorScore);
			return (chart.Notes.Count, chart.AuthorScore);
		}
		catch (Exception)
		{
			return null;
		}
	}

	public override void _Process(double delta)
	{
		_frames++;
		ScreenCapture.Try(this, _frames, "menu");

		// Test hooks: start a track (or the editor) without a human at the keyboard.
		if (_frames == 12)
		{
			bool autoStart = OS.GetEnvironment("SOB_SKIPMENU") == "1"
							 || OS.GetEnvironment("SOB_PATTERNROOM") != string.Empty
							 || OS.GetEnvironment("SOB_EDITTEST") != string.Empty
							 || OS.GetEnvironment("SOB_CHARTTEST") != string.Empty
							 || OS.GetEnvironment("SOB_STRESS") != string.Empty
							 || OS.GetEnvironment("SOB_EDITOR") == "1"
							 || OS.GetEnvironment("SOB_MENUPLAY") == "1"
							 || OS.GetEnvironment("SOB_MENUEDIT") == "1";

			if (OS.GetEnvironment("SOB_PATTERNROOM") != string.Empty && !Session.AutoStartUsed)
			{
				Session.AutoStartUsed = true;
				OpenPatternRoom();
				return;
			}

			if (autoStart && !Session.AutoStartUsed)
			{
				Session.AutoStartUsed = true;

				bool edit = OS.GetEnvironment("SOB_MENUEDIT") == "1"
							|| OS.GetEnvironment("SOB_EDITOR") == "1";

				StartGame(edit);
				return;
			}
		}

		if (_statusAge < 3f)
		{
			_statusAge += (float)delta;
			UpdateStatus();
		}
		else
		{
			int before = _songs.Count;
			_library.Poll();

			if (_songs.Count != before)
			{
				Rebuild();
			}
		}
	}

	private void UpdateStatus()
	{
		_status.Modulate = new Color(1, 1, 1, Math.Clamp(1.5f - _statusAge / 3f, 0f, 1f));
		_status.Text = _statusText;
	}

	private void SetStatus(string text)
	{
		_statusText = text;
		_statusAge = 0f;
		UpdateStatus();
	}

	// ---------------------------------------------------------------------
	// Input (the list widget owns the arrow keys)
	// ---------------------------------------------------------------------

	public override void _UnhandledInput(InputEvent @event)
	{
		if (@event is not InputEventKey key || !key.Pressed || key.Echo)
		{
			return;
		}

		if (_optionsOverlay.Visible)
		{
			if (key.Keycode == Key.Escape)
			{
				CloseOptions();
				GetViewport().SetInputAsHandled();
			}

			return;
		}

		switch (key.Keycode)
		{
			case Key.E:
				StartGame(edit: true);
				break;

			case Key.O:
				OpenOptions();
				break;

			case Key.P:
				OpenPatternRoom();
				break;

			case Key.Escape:
				GetTree().Quit();
				break;

			default:
				return;
		}

		// The scene may have been replaced (StartGame) by now; the viewport is only
		// valid while this node is still in the tree.
		if (IsInsideTree() && GetViewport() is { } viewport)
		{
			viewport.SetInputAsHandled();
		}
	}

	public override void _GuiInput(InputEvent @event)
	{
		// Clicking a song twice activates it; the ItemList reports both itself.
		if (@event is InputEventMouseButton button && button.Pressed && button.ButtonIndex == MouseButton.Left)
		{
			AcceptEvent();
		}
	}

	private void StartGame(bool edit)
	{
		Session.Clear();

		if (_songs.Count > 0)
		{
			Session.SongPath = _songs[_selected];

			if (edit)
			{
				Session.StartInEditor = true;
			}
		}
		else if (edit)
		{
			SetStatus("no track to edit - add one to TestData");
			return;
		}

		Error error = GetTree().ChangeSceneToFile("res://Scenes/Main.tscn");

		if (error != Error.Ok)
		{
			GD.PrintErr($"MainMenu: cannot load the game scene: {error}");
		}
	}
}
