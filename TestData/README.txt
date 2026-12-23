Sound of Bullets — music folder
================================

Drop .mp3 / .ogg / .wav files here (or in the same folder under the user data
directory) and the game analyses them and generates danmaku from the music.

Subfolders are scanned too, so tracks in "Ignored" are still playable — that
folder is only excluded from version control.

At runtime you can also use the writable folder:

    %APPDATA%\Godot\app_userdata\Sound of Bullets\TestData

New files dropped in there are picked up automatically within a second or two
and start playing — no restart required. Dragging a file onto the game window
does the same thing: it is copied here and starts playing.

The game analyses each track and writes a chart (the danmaku timeline) to the
project's Charts/ folder. Charts are plain text and can be edited in game with
Tab, then saved with S.

Tracks appear in the main menu: Enter plays, E opens the chart editor.

Cover art: the menu looks up album/game artwork online and caches it in
user://covers. To pin artwork for a track yourself, put a same-name image next
to its audio file, e.g. "My Song.jpg" or "My Song.cover.png"; it takes priority.

In-game keys:
    M   next track
    N   previous track
    L   rescan the folders
    Tab chart editor
    F10 back to menu
