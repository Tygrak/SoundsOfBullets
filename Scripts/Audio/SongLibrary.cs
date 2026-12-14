using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;

namespace SoundOfBullets.Audio;

/// <summary>
/// Finds playable audio files and keeps the list up to date while the game runs.
///
/// <para>Two roots are scanned:</para>
/// <list type="bullet">
/// <item><description><c>res://TestData</c> — the folder shipped with the project
/// (in an exported build this lives inside the .pck and cannot change).</description></item>
/// <item><description><c>user://TestData</c> — a writable folder
/// (<c>%APPDATA%\Godot\app_userdata\Sound of Bullets\TestData</c>). Dropping a
/// file in here is picked up within a frame or two by a file watcher, so a new
/// song can be added while the game is running.</description></item>
/// </list>
///
/// Every supported file under those roots is listed, including subfolders such as
/// <c>TestData/Ignored</c> — that folder is only excluded from version control
/// (see <c>.gitignore</c>), not from the game.
/// </summary>
public sealed class SongLibrary : IDisposable
{
    private static readonly string[] Extensions = { ".mp3", ".ogg", ".wav" };

    private readonly List<string> _songs = new();
    private readonly List<string> _resRoots = new();
    private FileSystemWatcher? _watcher;
    private string? _userRoot;

    /// <summary>Raised when a rescan found a different set of files.</summary>
    public event Action? Changed;

    public IReadOnlyList<string> Songs => _songs;

    public int Count => _songs.Count;

    public string? UserRoot => _userRoot;

    public SongLibrary()
    {
        _resRoots.Add(ProjectSettings.GlobalizePath("res://TestData"));

        string userDir = ProjectSettings.GlobalizePath("user://TestData");
        _userRoot = userDir;

        try
        {
            Directory.CreateDirectory(userDir);
            _resRoots.Add(ProjectSettings.GlobalizePath("user://TestData"));
        }
        catch (Exception ex)
        {
            GD.PrintErr($"SongLibrary: cannot create {userDir}: {ex.Message}");
        }

        Rescan();
        StartWatcher();
    }

    private void StartWatcher()
    {
        if (_userRoot == null)
        {
            return;
        }

        try
        {
            _watcher = new FileSystemWatcher(_userRoot)
            {
                IncludeSubdirectories = true,
                EnableRaisingEvents = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };

            // The events fire on a background thread; they only set a flag that the
            // main loop consumes, so nothing here touches the scene tree.
            _watcher.Created += (_, _) => _dirty = true;
            _watcher.Renamed += (_, _) => _dirty = true;
            _watcher.Deleted += (_, _) => _dirty = true;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"SongLibrary: file watcher unavailable: {ex.Message}");
        }
    }

    private volatile bool _dirty;

    /// <summary>Polls the watcher flag; rescans when files appeared or vanished.</summary>
    public void Poll()
    {
        if (!_dirty)
        {
            return;
        }

        _dirty = false;
        Rescan();
    }

    public void Rescan()
    {
        var found = new List<string>();

        string resRoot = ProjectSettings.GlobalizePath("res://");

        foreach (string root in _resRoots)
        {
            if (Directory.Exists(root))
            {
                Collect(root, found, isRes: root.StartsWith(resRoot, StringComparison.OrdinalIgnoreCase));
            }
        }

        found.Sort(StringComparer.OrdinalIgnoreCase);

        if (found.Count == _songs.Count)
        {
            bool same = true;

            for (int i = 0; i < found.Count; i++)
            {
                if (!string.Equals(found[i], _songs[i], StringComparison.OrdinalIgnoreCase))
                {
                    same = false;
                    break;
                }
            }

            if (same)
            {
                return;
            }
        }

        _songs.Clear();
        _songs.AddRange(found);
        GD.Print($"SongLibrary: {_songs.Count} track(s)");
        Changed?.Invoke();    }

    private void Collect(string directory, List<string> found, bool isRes)
    {
        IEnumerable<string> files;

        try
        {
            files = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories);
        }
        catch (Exception ex)
        {
            GD.PrintErr($"SongLibrary: cannot scan {directory}: {ex.Message}");
            return;
        }

        foreach (string file in files)
        {
            string relative = Path.GetRelativePath(directory, file).Replace('\\', '/');

            if (!HasSupportedExtension(file))
            {
                continue;
            }

            string path = isRes
                ? "res://TestData/" + relative
                : "user://TestData/" + relative;

            if (!found.Contains(path))
            {
                found.Add(path);
            }
        }
    }

    private static bool HasSupportedExtension(string path)
    {
        foreach (string extension in Extensions)
        {
            if (path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _watcher = null;
    }
}
