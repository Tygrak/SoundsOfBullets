import io

# ------------------------------------------------------------------ MusicSystem
p = r"Scripts/Audio/MusicSystem.cs"
s = io.open(p, encoding="utf-8").read()

s = s.replace("""    private void OnPlaybackFinished()
    {
        if (!_autoAdvance)
        {
            return;
        }

        if (_library.Count > 1)
        {
            Next();
        }
        else
        {
            // Single track: loop it rather than sitting in silence.
            _chartPlayer.Load(_chart, 0f);
            _player.Play();
        }
    }""",
"""    /// <summary>
    /// Set when the track has played to the end. The game scene watches this to show
    /// the results screen; nothing restarts automatically.
    /// </summary>
    public bool SongFinished { get; private set; }

    private void OnPlaybackFinished()
    {
        if (!_autoAdvance)
        {
            return;
        }

        State = MusicState.Finished;
        SongFinished = true;
    }""")

# Reset the flag when a track is (re)selected
s = s.replace("""        _chart = null;
        _chartPath = null;
        _songClock = 0f;
        _chartPlayer.Load(null, 0f);""",
"""        _chart = null;
        _chartPath = null;
        _songClock = 0f;
        SongFinished = false;
        _chartPlayer.Load(null, 0f);""")

io.open(p, "w", encoding="utf-8", newline="\n").write(s)
print("musicsystem: finished flag")

# ---------------------------------------------------------------------- Session
p = r"Scripts/Core/Session.cs"
s = io.open(p, encoding="utf-8").read()

s = s.replace("""    /// <summary>Guards the test-only "skip the menu" hook so it only fires once.</summary>
    public static bool AutoStartUsed { get; set; }""",
"""    /// <summary>Guards the test-only "skip the menu" hook so it only fires once.</summary>
    public static bool AutoStartUsed { get; set; }

    /// <summary>Result of the run that just ended, shown by the results screen.</summary>
    public static RunResult? LastResult { get; set; }""")

io.open(p, "w", encoding="utf-8", newline="\n").write(s)
print("session: last result")
