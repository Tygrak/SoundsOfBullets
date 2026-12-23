using System;
using System.Collections.Generic;
using Godot;
using SoundOfBullets.Audio;
using SoundOfBullets.Charts;
using SoundOfBullets.Core;
using SoundOfBullets.UI;

namespace SoundOfBullets.Menu;

/// <summary>
/// Main menu: pick a track, then play it, edit its chart, or open the test room.
///
/// The layout lives in <c>Scenes/Menu.tscn</c>; this script fills the list and the
/// detail card, wires the buttons, and refreshes the track list when files change.
/// </summary>
public partial class MainMenu : Control
{
	private ItemList _songList = null!;
	private Label _detailTitle = null!;
	private Label _detailSource = null!;
	private Label _detailMeta = null!;
	private Label _trackCount = null!;
	private Label _status = null!;
	private Button _playButton = null!;
	private Button _editButton = null!;
	private Button _optionsButton = null!;
	private Button? _patternRoomButton;
	private Button _autoplayButton = null!;
	private Control _optionsOverlay = null!;
	private Button _optionsBack = null!;
	private Button? _optionsQuit = null!;
	private MenuCover? _cover;
	private CoverArtFetcher _coverFetcher = null!;
	private string _coverSong = string.Empty;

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

		_songList = GetNode<ItemList>("ListCard/SongList");
		_detailTitle = GetNode<Label>("DetailCard/DetailBody/DetailTitle");
		_detailSource = GetNode<Label>("DetailCard/DetailBody/DetailSource");
		_detailMeta = GetNode<Label>("DetailCard/DetailBody/DetailMeta");
		_trackCount = GetNode<Label>("TrackCount");
		_status = GetNode<Label>("Status");
		_playButton = GetNode<Button>("DetailCard/DetailBody/ActionRow/PlayButton");
		_editButton = GetNode<Button>("DetailCard/DetailBody/ActionRow/EditButton");
		_optionsButton = GetNode<Button>("OptionsButton");
		_patternRoomButton = GetNodeOrNull<Button>("PatternRoomButton");
		_autoplayButton = GetNode<Button>("DetailCard/DetailBody/AutoplayButton");
		_optionsOverlay = GetNode<Control>("OptionsOverlay");
		_optionsBack = GetNode<Button>("OptionsOverlay/Back");
		_optionsQuit = GetNodeOrNull<Button>("OptionsOverlay/QuitButton");
		_cover = GetNodeOrNull<MenuCover>("DetailCard/Cover");

		_coverFetcher = new CoverArtFetcher { Name = "CoverArtFetcher" };
		AddChild(_coverFetcher);

		_playButton.Pressed += () => StartGame(edit: false);
		_editButton.Pressed += () => StartGame(edit: true);
		_optionsButton.Pressed += OpenOptions;

		if (_patternRoomButton != null)
		{
			_patternRoomButton.Pressed += OpenPatternRoom;
		}

		_optionsBack.Pressed += CloseOptions;

		if (_optionsQuit != null)
		{
			_optionsQuit.Pressed += () => GetTree().Quit();
		}

		_optionsOverlay.Visible = false;

		// The autoplay toggle is a development convenience only; release exports
		// never show it and GameRoot ignores the saved flag outside debug builds.
		_autoplayButton.Visible = OS.IsDebugBuild();

		if (OS.IsDebugBuild())
		{
			bool autoplay = GameSettings.AutoplayBot;
			_autoplayButton.ButtonPressed = autoplay;
			UpdateAutoplayLabel(autoplay);
			_autoplayButton.Toggled += OnAutoplayToggled;
		}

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

		if (OS.GetEnvironment("SOB_COVERPREFETCH") == "1")
		{
			PrefetchCovers();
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

	private void OnAutoplayToggled(bool enabled)
	{
		GameSettings.SetAutoplayBot(enabled);
		UpdateAutoplayLabel(enabled);
	}

	private void UpdateAutoplayLabel(bool enabled)
	{
		_autoplayButton.Text = enabled ? "Autoplay: On" : "Autoplay: Off";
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

		_trackCount.Text = _songs.Count == 1 ? "1 TRACK" : $"{_songs.Count} TRACKS";

		if (_songs.Count == 0)
		{
			_selected = 0;
			_editButton.Disabled = true;
			_detailTitle.Text = "No tracks found";
			_detailSource.Text = "EMPTY LIBRARY";
			_detailMeta.Text = "Drop .mp3, .ogg or .wav files into:\n\n" +
							   $"{ProjectSettings.GlobalizePath("user://TestData")}\n\n" +
							   "or into the project's TestData folder.\n\n" +
							   "The Play button starts the built-in stage instead.";
			_coverSong = string.Empty;
			_cover?.SetCover(null);
			SetStatus(string.Empty);
			return;
		}

		_editButton.Disabled = false;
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

		var n = System.Globalization.CultureInfo.InvariantCulture;
		string song = _songs[_selected];
		string songName = System.IO.Path.GetFileNameWithoutExtension(song);
		string? chartFile = ChartStore.FindChartFile(songName);
		bool userSong = song.StartsWith("user://", StringComparison.OrdinalIgnoreCase);
		var meta = new List<string>();

		_detailTitle.Text = songName;
		_detailSource.Text = userSong ? "USER LIBRARY" : "PROJECT LIBRARY";

		int authorScore = 0;
		meta.Add("CHART");

		if (chartFile != null)
		{
			(int Notes, int AuthorScore)? info = ChartInfo(chartFile);

			if (info.HasValue)
			{
				authorScore = info.Value.AuthorScore;
				meta.Add($"{info.Value.Notes.ToString("N0", n)} notes");
			}
			else
			{
				meta.Add("Saved chart");
			}

			meta.Add(System.IO.Path.GetFileName(chartFile));
		}
		else
		{
			meta.Add("Generated on load");
		}

		int best = HighScores.GetBest(songName);

		meta.Add(string.Empty);
		meta.Add("BEST SCORE");

		if (best > 0)
		{
			meta.Add(best.ToString("N0", n));

			if (authorScore > 0)
			{
				string grade = RunResult.GradeForScore(best, authorScore);
				int percent = RunResult.PercentOfAuthor(best, authorScore);
				meta.Add($"Grade {grade}  ·  {percent}% of author score");
			}
		}
		else
		{
			meta.Add("Not played yet");
		}

		_detailMeta.Text = string.Join("\n", meta);
		UpdateCover(song);
	}

	private void UpdateCover(string song)
	{
		if (_cover == null || string.Equals(song, _coverSong, StringComparison.Ordinal))
		{
			return;
		}

		_coverSong = song;
		Texture2D? cached = CoverArtCache.TryGetCached(song);

		if (cached != null)
		{
			_cover.SetCover(cached);
			return;
		}

		// Show the procedural fallback while the lookup runs.
		_cover.SetCover(null);
		string requested = song;

		_coverFetcher.Request(requested, (texture, source) =>
		{
			if (!string.Equals(_coverSong, requested, StringComparison.Ordinal))
			{
				return;
			}

			string name = System.IO.Path.GetFileNameWithoutExtension(requested);

			if (texture != null)
			{
				_cover.SetCover(texture);
				GD.Print($"Cover: {name} <- {source}");
			}
			else
			{
				GD.Print($"Cover: no match for {name}");
			}
		});
	}

	private void PrefetchCovers()
	{
		int total = _songs.Count;
		int done = 0;

		foreach (string song in _songs)
		{
			string requested = song;

			_coverFetcher.Request(requested, (texture, source) =>
			{
				done++;
				string name = System.IO.Path.GetFileNameWithoutExtension(requested);
				GD.Print($"COVERPREFETCH {(texture != null ? "ok" : "FAIL")} {name} <- {source} ({done}/{total})");

				if (done >= total)
				{
					GetTree().Quit();
				}
			});
		}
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
							 || OS.GetEnvironment("SOB_MENUEDIT") == "1"
							 || OS.GetEnvironment("SOB_BENCH") == "1";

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

	public override void _UnhandledInput(InputEvent @event)
	{
		if (@event is InputEventKey key && key.Pressed && !key.Echo
			&& key.Keycode == Key.Escape && _optionsOverlay.Visible)
		{
			CloseOptions();
			GetViewport().SetInputAsHandled();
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

		Session.AutoplayBot = !edit && OS.IsDebugBuild() && GameSettings.AutoplayBot;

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
