# Sound of Bullets

A small danmaku (bullet-hell) vertical slice for **Godot 4.7.2 (.NET / C#)**.

The bullet assets, the projectile movement model and the collision/grazing rules
are ported from **Taisei** (https://github.com/taisei-project/taisei), an
MIT-licensed Touhou fangame. Nothing is re-implemented "inspired by": the
formulas, constants and the per-frame update order are taken from Taisei's
source. See [THIRD_PARTY/README.md](THIRD_PARTY/README.md).

Everything is C#; the scenes only hold the node tree, and the HUD, bullet pool,
effects and starfield are built at runtime.

---

## Running

Requires the .NET-enabled Godot build (the project targets .NET 8, which is what
`GodotSharp` 4.7.2 ships):

```powershell
dotnet build
& "C:\Users\Admin\Desktop\Godot_v4.7.2-stable_mono_win64\Godot_v4.7.2-stable_mono_win64.exe" --path .
```

Or open `project.godot` with the Godot 4.7.2 .NET editor and press *Play*.

The game starts on a **main menu** (`Scenes/Menu.tscn`, built from ordinary Godot
nodes: an `ItemList` for the tracks and a detail card): pick a track, then use the
**Play** / **Edit Chart** buttons in the detail card. A small **Pattern Test Room**
button sits at the bottom-left of the menu, the cogwheel at the top right opens
**Options** (volumes, key rebinding, Visuals toggles, and **Quit Game** only
there), and debug builds show a small **Autoplay** toggle above Play / Edit that
lets the bot dodge and shoot the selected chart while skipping high-score saving.
Release exports hide and ignore it. With no tracks on disk, Play starts the
built-in generated stage instead.

The main menu uses a dense rhythm-game dashboard layout: a compact track rail on
the left, a large hero panel on the right with cover art and track stats, and an
animated neon backdrop (drifting speed bands, rotating record rings, shimmering
halftone dots and rising particles, with thin static edge accents).

### Cover art

The artwork box in the hero panel looks up real cover art for the selected track
(`Scripts/Audio/CoverArtLibrary.cs`, `CoverArtFetcher.cs`):

* Metadata comes from the track's sidecar `.lrc` tags (`[ti:]`, `[ar:]`, `[al:]`),
  ID3v2/ID3v1 tags, the file name, and a small override table for local files with
  noisy video-rip tags. A same-name image next to the song
  (`My Song.jpg` / `My Song.png` / `My Song.cover.png`) always wins.
* Game tracks fetch the **game cover**: Steam library/header artwork for games
  such as OMORI and Z.A.T.O., and the official maimai song-jacket feed for maimai
  tracks. Album tracks search Deezer for the matching artist/title and use the
  album cover, with the iTunes Search API as a fallback. Results are scored on
  title, artist and the track's actual audio length (candidates outside a tight
  duration tolerance are rejected), so same-name songs and karaoke/cover/remix
  versions are not accepted by mistake.
* Downloaded art is resized and cached in `user://covers` (`%APPDATA%\Godot\app_userdata\Sound of Bullets\covers`
  on Windows), so later launches work offline. If nothing matches, or while a
  lookup is in flight, the box shows the procedural neon jacket. `ld50-finalwithend`
  currently has no matching online metadata, so it uses that fallback (add a
  `ld50-finalwithend.jpg` next to the MP3 to override it manually).
* `SOB_COVERPREFETCH=1` runs the lookup for every track in the library and exits
  when done, which is handy for filling the cache or checking matches.

When a track finishes the game does **not** loop or jump to the next song: it
shows a results screen (`Scenes/Result.tscn`) with the score breakdown, damage,
graze and boss breaks, plus Replay / Next track / Menu. Charts with a validated
author score show a letter grade with the score percentage on the results screen;
the best score for each song is saved separately in `user://highscores.cfg` and
shown in the main menu's track details.

| Key | Action |
| --- | --- |
| Arrow keys | Move |
| Shift | Focus (slow movement, visible hitbox) |
| Z | Shot |
| X | Bomb (expanding wave, 2s invulnerability) |
| R (hold) | Restart the run; it also rewinds the track and rebuilds chart playback. A bar under the playfield fills while held |
| Esc | Pause menu (Resume / Restart run / Edit chart / Back to menu / options); on the death screen, exit to menu |
| F10 | Back to the main menu |

Audio files can also be dragged and dropped onto the game window: they are copied
into `user://TestData` and start playing.

While focused the player also fires two homing ofuda that steer towards the
nearest enemy with rate-limited turning (they keep their heading instead of
stalling when there is nothing to home in on).

## What is in the slice

- One looping stage: five fairy waves (aimed fans, a spiral tank, curving
  crystals, homing fleas), then a boss with three attack phases. Killing the
  boss starts the next, faster loop.
- 25 enemy bullet types and 2 player shot types. Sixteen enemy masks and both
  player shots come from Taisei's atlas; nine extra masks (`apple` is also
  Taisei's own `basic.inc.h` prototype, the rest are `fire`, `knife`, `kunai`,
  `arrow`, `heart`, `butterfly`, `star`, `star_small` and `scale`) come from
  Azulene and were converted to the same R/G/B mask layout (`fire` uses a
  12-frame anchored animation strip). All are drawn with a port of Taisei's
  `sprite_bullet` shader, so every bullet takes any runtime colour.
- Grazing, death, respawn, bombs, lives, a boss health bar and wave banners.
- **Damage-based score**: points come from the damage you deal (triple on the
  boss) and every hit you take costs a share of them.
- Bombs send out an expanding ring that sweeps enemy fire away and protects you
  for two seconds.
- Each track is split into **sections**, and every section gets its own generated
  pattern block (plus a texture lane), so a chorus does not look like the verse.
- Bullets that split, snake, bounce off the walls or grow as they fly.
- **Lyrics**: timed `.lrc` files drive a vocal layer (a curved crystal ring on every sung line,
  coloured by the line's sentiment). Lyrics load automatically and are fetched from
  LRCLIB when no sidecar exists.
- Boss characters and sound effects from Taisei's atlas (four bosses, picked per
  track).
- Correct swept ellipse collision, so fast bullets never tunnel through the
  player.
- **Loading screen:** while a track is being decoded and analysed a full-window
  overlay shows the song name, the current stage (`DECODING AUDIO` / `ANALYSING
  TRACK`) and a progress bar; the player is hidden and cannot move, shoot, pause or
  restart until the chart is ready. When loading finishes the overlay hides and
  the level banner shows the **song name** (no more "SOUND OF BULLETS" popup; the
  banner on `Restart` and track switches is the song name too).
- **Common pattern library & test room:** reusable patterns live in `Patterns/`
  (two `.sob` files hold all 36 built-ins — `common.sob` with the calm/loud/build/
  aimed/spiral/corner and drum-triggered patterns, and `voidentropy.sob` with all
  16 `voidentropy` phases; split them into more files or add your own in
  `Patterns/` or `user://Patterns` as you like). Each has three tweakable colour
  slots. The **Pattern Test Room** button at the bottom-left of the main menu lets you
  pick any library pattern, recolor it live, choose a common drum beat and BPM, and watch
  it loop for 60 seconds with a moving player and boss; the editor's **Library**
  panel adds an independent copy of a pattern + block into the current chart at
  the play head.
- **Music mode:** any track in `TestData/` is decoded, analysed (tempo, beat grid,
  drum onsets, loudness, brightness, key) and turned into an editable **chart** —
  a timeline of danmaku notes that is played back and can be changed in an
  in-game editor and saved to disk. Drop a new file into the folder while the
  game runs and it starts playing. With no music the classic generated stage runs
  instead.
- Bullets are drawn with `MultiMeshInstance2D` batches, so ~14,000 projectiles
  still cost only a few milliseconds per frame.

## How the port works

### Coordinate space

The playfield is Taisei's 480x560 region placed at (40, 20) inside an 800x600
window (`src/stage.h`). Because the game logic runs in playfield pixels, every
speed, size and radius from Taisei's tables is used unchanged: a bullet with
speed `2.0` covers exactly two playfield pixels per frame.

`Scenes/Main.tscn` sets `World.position = (40, 20)`; the HUD lives on a
`CanvasLayer` in window space at x >= 548.

### Frame clock

Taisei is a fixed-step game: movement tables are "pixels per frame" and every
projectile is spawned with a birth frame. The physics loop runs at **120 Hz**
(`physics/common/physics_ticks_per_second = 120`) for smoother bullet and pattern
motion, while every speed/duration in the game and charts stays authored in the
legacy 60 Hz Taisei frame units. `Sim.TickScale` (0.5) converts rates per physics
tick, `MoveParams.Update` uses the exact fractional recurrence for linear and
asymptotic movement, and the integer legacy `Frame` clock advances every two
physics ticks (movement, collisions, chart note spawning and pattern emission run
on every 120 Hz tick).

Order per physics tick (mirrors Taisei's stage loop):

1. `PlayerController.Update()` - input, movement, shooting.
2. `EnemyField.Update()` - enemy movement/behaviour, off-screen culling.
3. enemy-body collision check.
4. `BulletField.Update()` - projectile movement, rotation, swept collision,
   grazing, culling.
5. `FxField.Update()`, `StageScript.Update()`, `Hud.Sync()`.

### Movement (`Scripts/Core/MoveParams.cs`)

A direct port of `src/move.c`. A whole trajectory is six numbers, and one legacy
60 Hz frame is:

```text
pos       += velocity
velocity   = acceleration + retention * velocity
if attraction != 0:
    to_target = attraction_point - pos
    velocity += attraction * to_target            (exponent 1)
```

At 120 Hz each physics tick advances half of that frame using the fractional form
of the same recurrence; two ticks equal one legacy frame exactly for linear and
asymptotic movement.

Taisei builds every pattern from a handful of factories, which are all here:

| Taisei | `MoveParams` |
| --- | --- |
| `move_linear(v)` | `Linear(v)` |
| `move_accelerated(v, a)` | `Accelerated(v, a)` |
| `move_asymptotic(v0, v1, r)` | `Asymptotic(v0, v1, r)` |
| `move_asymptotic_halflife(v0, v1, hl)` | `AsymptoticHalflife(v0, v1, hl)` |
| `move_asymptotic_simple(v, boost)` | `AsymptoticSimple(v, boost)` |
| `move_towards(v, target, attr)` | `Towards(v, target, attr)` |
| `move_from_towards(origin, target, attr)` | `FromTowards(origin, target, attr)` |
| `move_dampen(v, r)` | `Dampen(v, r)` |

`retention` and `attraction` are real scalars in Taisei but are stored as
complex numbers here, because `move.c` multiplies them with `cmplx` values
(`Cx` in `Scripts/Core/Cx.cs` has a complex `*` operator to match). `Cx.One`
is the complex identity `(1, 0)`; `Cx.Ones` is `(1, 1)` for component-wise
constants.

`Bullet.Rule` is the equivalent of Taisei's `ProjRule`: an optional per-frame
callback that can rotate or steer the velocity before it is applied. The
curving-crystal and homing patterns use it.

### Projectiles (`Scripts/Game/BulletField.cs`)

`BulletField` owns every projectile, following `src/projectile.c`:

- `t = frame - birth`; a positive `timeout` destroys the bullet at `t >= timeout`.
- Movement only runs for `t >= 0`; the sprite angle is
  `arg(pos - prev_pos) + angle_delta`, or `angle += angle_delta` with the manual
  angle flag.
- Collision is computed **before** `prev_pos = pos`.

Collision is a sweep: the player is a point, the bullet is an ellipse rotated to
`bullet.angle + PI/2`, and the tested segment joins the player's motion and the
bullet's motion:

```text
a = player_pos - player_velocity - bullet.prev_pos
b = player_pos - bullet.pos
```

The ellipse test (`Scripts/Core/Geometry.cs`) is
`lineseg_ellipse_intersect` from `src/util/geometry.c`: rotate into the
ellipse's frame, scale Y by `axes.x / axes.y`, then do a segment-vs-circle test.
When `axes.x == axes.y` it short-circuits to the circle test.

Grazing uses the same ellipse with axes `sqrt(scale * size)` where
`scale = 420 / (2 * graze_counter + 1)`, so the same bullet is harder to graze
twice. A graze grants `10 + 10 * graze_counter` points, sets a 12-frame
cooldown (`frame + 12`), and the counter decays one step per 90 frames, capped
at 3 grazes per bullet.

The graze spark is feedback, not a trail: each graze throws three small flecks from the
grazed bullet's position (`Assets/Fx/spark.png`, a 16 px four-point star drawn
additively at 5-7 px for 10-14 frames), whited toward the bullet's colour and moving
4.5-6.5 px/frame roughly in the direction from the player to that bullet, so they fly
outward past the grazed shot; at most 128 are alive at once (`FxField.Graze`). FX
lifetimes are authored in frames and the update clock converts `delta` seconds to
frames, so bursts and sparks disappear when intended.

Off-screen culling is Taisei's viewport test with a margin of half the sprite's
largest side.

Clearing the field (a bomb, or the screen-clear that follows a death) can be
requested while the projectile loop is running — a hit clears bullets from inside
the loop. Those requests are queued and applied once the walk finishes, so the
list a loop is iterating can never shrink underneath it.

### Rendering

Bullets live entirely in a plain list; the visuals are one `MultiMeshInstance2D`
per (sprite, colour) pair. Each frame the instance buffer is rewritten: a
row-major 2×4 transform, an RGBA colour and 4 floats of custom data (the animation
frame for the atlas shader), 16 floats per bullet. Instance alpha carries the
16-frame spawn fade-in, and all instances of a batch are one draw call. Bullets
of a batch share the batch's `ShaderMaterial`. Animated sprites (`fire`) pack their
frames into one horizontal atlas and select the frame per instance, so they stay in
the same batch instead of changing draw order as they animate. Each bullet also
keeps a persistent slot in its batch for its whole lifetime; removing or adding other
bullets never shifts surviving bullets' draw order, so dense overlapping fields do
not flicker.

`Shaders/bullet.gdshader` ports `sprite_bullet.frag.glsl`. Taisei bullet
textures are masks:

- **R** - shadow / glow mask
- **G** - body (edge) mask
- **B** - core mask

and the shader composes `alpha_compose(shadow, edge_color * G + core_color * B)`.
The material parameters follow `projectile_shader_params()`: white core,
shadow threshold 0.5, shadow strength 0.35, shadow brightness
`lerp(1, 0.25, alpha)`, and edge colours shifted by ±0.08 in HSL hue.

Player sprites are `reimu_00..10.png` drawn at Taisei's 8/17 scale. Enemies use
the `enemy/fairy_*` frames plus a spinning `fairy_circle` aura, as Taisei draws
its fairies.

### Player (`Scripts/Game/PlayerController.cs`)

From `src/player.c` and `src/plrmodes/reimu.c`:

- spawn at `(240, 496)` = `(VIEWPORT_W / 2, VIEWPORT_H - 64)`;
- speeds 5.625 px/frame unfocused, 2.5 px/frame focused;
- the input direction is normalised, so diagonals are not faster;
- the position is clamped to a 16 px border (`PLR_MIN_BORDER_DIST`);
- `velocity = pos - last_pos` is handed to the bullet collision code;
- a hit costs a life, grants `PLR_RECOVERY_TIME = 210` frames of invulnerability
  and clears the bullets around the respawn point;
- every hit is delayed by 0.15 s (9 frames) before it resolves (life lost, respawn
  or death): a bomb pressed during the delay cancels the hit entirely (no life
  lost, no hit penalty; the bomb is consumed instead);
- taking a hit refills the bomb stock to at least `PlayerStartBombs` (3) without
  lowering a larger stock. A bomb used during the hit-delay cancels the hit and is
  spent; a hit that actually resolves refills the bombs and locks bombing for
  0.5 s (30 frames) so a bomb cannot be wasted after the hit has already landed
  (death-bombs during the pending window are still allowed);
- bombs clear every enemy bullet and add a short invulnerability window; their
  expanding ring reaches 864 px (16 px/frame for 54 frames), more than the whole
  480x560 playfield's diagonal, so it clears bullets all the way to the corners.

The player has no hit *radius*: in Taisei the bullet's ellipse is tested against
a point, and that is what makes the hitbox feel small and fair.

The sprite always uses Taisei's "main" frames (4-7). Its sideways walk cycle
(0-3) reads as a stiff shuffle at this scale, so the character keeps the floating
pose while moving and only mirrors when going right.

### Enemies and stage

`EnemyField` reuses `MoveParams` for enemy motion, exactly like
`src/enemy.c`/`enemy_classes.c`. `StageScript` is a frame-scheduled event list;
each wave is a closure over the frame clock, so the choreography reads like
Taisei's stage scripts:

```csharp
if (age == 80)
    Patterns.Fan(g.Bullets, e.Pos, g.Player.Pos, 3, 0.55, 1.7, Palette.Red, BulletProto.Rice);
```

## Music-driven danmaku

Put `.mp3`, `.ogg` or `.wav` files in `TestData/` (see
[TestData/README.txt](TestData/README.txt)). They are also read from
`user://TestData` — on Windows
`%APPDATA%\Godot\app_userdata\Sound of Bullets\TestData` — which is watched at
runtime, so dropping a track in while playing switches to it within a second or
two; drag-and-drop onto the window does the same thing. Folders named `Ignored`
are skipped.

### Analysis pipeline (`Scripts/Audio`)

1. **Decode** — `AudioStreamPlayback.MixAudio()` mixes the stream into memory,
   so mp3/ogg/wav all produce PCM without a native decoder. The mixer runs at the
   output rate (44.1 or 48 kHz); `AudioDecoder` resamples to 22.05 kHz with linear
   interpolation using the exact fractional ratio. (Getting this wrong stretches
   the track and skews the tempo by 8.8% on 48 kHz devices.)
2. **STFT** — 1024-sample Hann windows, 256-sample hop: 46 ms window, 11.6 ms
   hop, ~86 analysis frames per second.
3. **Features per frame** — spectral flux (broadband onsets), flux restricted to
   the kick (32-125 Hz), snare (160-460 Hz) and hi-hat (6-10.5 kHz) bands, RMS
   loudness, spectral centroid (brightness) and a 12-bin chroma.
4. **Onsets** — the flux curve is thresholded against a local mean, peaks are
   picked with a refractory gap, and each onset is labelled kick/snare/hat by
   which band *jumped relative to its own recent level*. Comparing raw band
   energy always picks the hi-hat, because it is broadband and constant.
5. **Tempo** — autocorrelation of the onset envelope over 70-200 BPM, a
   log-Gaussian preference for ~118 BPM, then a comb-filter check against the
   half and double tempo to fix octave errors. A phase search places the beat
   grid; every beat is also emitted as an event so quiet bars still pulse.
6. **Key** — Krumhansl-Schmuckler correlation of the average chroma against major
   and minor profiles.
7. **Per-bar intensity** — a blend of loudness, onset density and brightness,
   scaled to the 90th percentile so one loud chorus does not flatten the rest.
8. **Sections** - bars are described by eight core features (loudness, onset
   density, kick/snare activity, bass/low/mid/high band energy) plus three
   lightly weighted texture features (brightness, air band, hi-hat activity).
   A penalised piecewise-linear change-point fit finds sustained changes, so
   the section count is data-driven instead of a fixed "one per 18 s" target:
   gradual builds fit one line and stay together, while real drops,
   entrances and instrumentation changes earn boundaries. Weak trend kinks are
   merged away, and each boundary is refined on the frame-level signal so a
   change in the middle of a bar (drums entering, say) snaps to the onset.
   Each section is ranked against the others on density, bass, mid, brightness
   and loudness for its label, and carries its own measured energy, brightness,
   onset density and flux mix into the chart generator.
9. **Instrument entrances** — per-band envelopes are smoothed and compared with
   their own quiet level; a band that comes back after 1.5 s of silence is
   reported as an entrance, which becomes an accent ring in the chart.
10. **Layer changes** — the complement of an entrance, for a new instrument that
    starts *on top of* an already busy band (a piano over a guitar bed never goes
    quiet, so an entrance test cannot see it). The analyser keeps 64 quarter-octave
    bands (40 Hz upward) as per-frame log energies, averages them into 0.25 s
    blocks, and reports a step where three adjacent bands rise at least 0.30 log
    units against the previous 2 s *and stay there* for the next 3 s (2.5 s
    cooldown). `SOB_ANALYZE=1` prints `ANALYSE layers:` with time, centre
    frequency and strength. Detected changes add an accent ring (and a second shape
    for strong ones) on top of the section's pattern.
11. **Pitch** — per frame, the strongest spectral peak between 70 Hz and 1.2 kHz
    becomes a MIDI note. Onsets carry it, and the chart uses it to place the
    melodic chains of sparse passages (higher note = higher on the field).

All of it runs incrementally (`Step()` per frame) behind a progress readout, so
loading a four-minute track never drops a frame.

Timestamps are **file** times, including any leading silence. `puke (106_ true
speed).mp3`, for example, has 1.36 s of silence before the first sound, so a
change heard "at 53.8 s into the music" sits at 55.2 s in file time.

### From analysis to a chart (`Scripts/Charts`)

The analysis does not drive the bullets directly. It authors a **chart** through
`ChartGenerator`, which `ChartPlayer` plays back. Auto-generated charts reuse the
actual pattern library (`Patterns/common.sob`, `Patterns/common2.sob`, and user
`.sob` overrides) as **pattern blocks** instead of expanding thousands of raw
notes.

For every detected section the generator measures a feature vector:

- **energy** - average bar intensity, loudness and the section energy;
- **brightness** - mean spectral centroid mapped to 0..1;
- **density** - normalised onset/spectral-flux activity;
- **onset mix** - shares of kick / snare / hi-hat / melodic flux (logged for
  diagnostics);
- **sparseness** - how much of the section is quiet/thin;
- **key + BPM** - from the whole-track analysis.

Each library pattern family has a profile on the same axes (energy, brightness,
density and mood). Selection is the weighted nearest family profile plus a small
mood prior - not a cyclic rotation. Continuity is deliberate: if the family
already playing is still within a small margin of the best match for the next
section, the generator keeps that family instead of switching to a different one.
A sufficiently large change picks a new best match, so an intro build stays on
one family and switches when the drums actually enter, while a drop or breakdown
switches family. There is no forced "never repeat the previous pattern" rule.

Within the selected family, patterns evolve instead of replaying identically:

- patterns can declare `family:<base-name>`; patterns sharing a family are
  variations of the same idea (the base pattern itself counts as the family's
  first member);
- a family changes variation only after its current variant has been active for
  about 20 seconds; short sections keep developing the same variation, so
  variants stay long and do not cycle back repeatedly within a song;
- sections longer than about 20 bars are split into ~16-bar lane-0 chunks
  (a 48-second inferno section becomes two ~24-second chunks) so a long groove
  still evolves while staying in the same musical family;
- variation order is deterministic: the base pattern first, then variants
  alphabetically;
- slow-bullet patterns get a lead-out only when the next main block is a
  **different** family: the generator inspects the pattern's slowest `speed=`
  (including `rand(...)` minimums) and stops spawning it early (up to ~2.75 s,
  capped at 30% of the block), leaving a short gap before the new family begins.
  When the next block is another variation of the same family, the block runs to
  its full end so variations flow straight into each other. Bullets already in
  flight keep flying naturally; nothing is cleared or faded;
- the final sleep-cadence multiplier is capped at **2x** when bullets also move
  faster, and at **1.5x** when bullets move slower or stay the same;
- `chart.Sections` are named after the library pattern family each section uses
  (for example `full_width_slow_rain` or `rising_spiral`) instead of the old
  mood label.

The chosen library pattern is copied as a section variation (`auto_sN_<mood>`)
with comments listing its source pattern and the measured section features:

- `{color1}` ... `{color8}` are rendered with a palette derived from the song's
  key and the section's energy/brightness;
- `sleep` cadences keep the source pattern's library cadence class and are only
  nudged by up to ±8% from section energy, onset density and song BPM;
- literal `speed=` values are nudged by up to ±8% from energy, brightness and
  BPM;
- the palette drifts with measured section change (a tiny shift between sonically
  similar sections, up to ~1.8 semitones on a real change) plus a subtle
  per-variation hue shift;
- a section-change flourish, entrance/layer-change accent blocks and lyric
  curved-ring/ring blocks are added as short pattern blocks.

Generated block layout:

- lane 0: section main family (`auto_sN_<mood>`, then numbered chunks for long
  sections, each an adapted variation of a library pattern)
- lane 2: section flourish + entrance/layer-change accent blocks
- lane 3: lyric curved-ring/ring blocks (`auto_lyric_*`)

`SOB_ANALYZE=1` prints the generated chart summary
(`CHART patterns=... blocks=... drums=... notes=... sections=...`), and
`SOB_SCRIPTDEBUG=1` prints the candidate families, whether each section kept or
switched family, and which variation each chunk selected. Because the saved chart contains `pattern ... end`,
`block ...` and `drums ...` sections, it can be opened in the editor and
improved by hand: edit a section's pattern directly in the Patterns panel,
add/remove blocks on lanes, or press **Regenerate** to rebuild from the audio.
Existing saved charts are never overwritten unless you explicitly
regenerate/save.

Every track gets a colour from its dominant pitch class and sprites from its
brightness, so each song has a consistent visual identity. Playback is driven by
`AudioStreamPlayer.GetPlaybackPosition()` (plus 20 ms of latency compensation),
not a wall clock, so notes stay aligned with the audio even if the frame rate
dips.

The conductor is the boss of a music run. It is drawn with one of Taisei's boss
characters — cirno, hina, kurumi or scuttle, chosen from a hash of the track name
so songs look different. Its health bar is fixed at `boss_hp` from the chart
header (`1000000` by default; it does not scale with song length or note count).
Shooting it is the main score source, and emptying the bar pays a 50,000
bonus and refills it instead of ending the song. A thin bar underneath shows how
far into the track you are.

**Boss movement** is evaluated by `BossTrack` from the chart clock, so gameplay,
pause and the chart editor all see the same position. With no cues the boss does
the original sine patrol `x = 240 + 84 sin(0.55t), y = 96 + 16 sin(0.9t)`. Cues on
the chart timeline can switch at any time to:
- `patrol` - smoothly move onto the absolute sine patrol path (default, or configured
  with `x=`/`y=` centre in 0..1, `amp_x=`/`amp_y=` in pixels, `freq_x=`/`freq_y=` in
  rad/s, and `speed=` approach speed in px/frame; `speed=0` snaps) and then follow
  that path. No sudden jump: the approach eases in and out, then tracks the path exactly;
- `stay` - stop and hold the current position;
- `move x,y speed=s` - move toward normalised position `(x, y)` at `s` pixels per
  frame (default 2.0; `s=0` snaps there), then hold until the next cue.
Cues can be hand-placed in the editor's **Boss** panel (`Patrol @ head`, `Stay @
head`, `Move @ head`), edited with the playfield gizmo (drag the marker to set X/Y)
and the time/speed/patrol parameter spin boxes, or written in the chart file as
`boss <time> patrol [x=0.5 y=0.1714 amp_x=84 amp_y=16 freq_x=0.55 freq_y=0.9 speed=2]`
/ `boss <time> stay` / `boss <time> move 0.35,0.2 speed=2.5`.
Pattern scripts can also control movement with `boss_patrol(x=50, y=17, amp_x=84,
amp_y=16, freq_x=0.55, freq_y=0.9, speed=2)`, `boss_stay()` and
`boss_move({x, y}, speed=2.5)` (percentage vector or x,y numbers 0-100); those
compile into block-owned cues that recompile with the block. The boss lane shows
markers coloured purple (patrol), teal (stay) and amber (move). The editor preview
now spawns and updates the conductor too, so the boss visibly moves while scrubbing
and playing.

Generation is deterministic (seeded), so regenerating the same track gives the
same chart.

### Chart files

Charts are plain text and written to `<project>/Charts/<song>.chart` (with
`user://Charts/` as a fallback when the project folder is read-only). The format is
built for hand authoring: one command per line, named fields, comments, and a
reusable-pattern block.

```
# Kantina - hand-authored chart (Sound of Bullets chart v2)
title Kantina
bpm 109.8
offset 0.372
beats 4

section 79.000 chorus
lyric 79.300 Resigned to sit behind the others, smile it's not so

# Eight fast aimed shots: each one aims at the player where they are *now*,
# so a steady sideways walk turns the chain into a stream.
pattern stream8
  form=stream
  aim=player
  count=8
  gap=0.11
  speed=3.2
  spread=6deg
  sprite=rice
  color=#c8a2ff
end

# place a pattern (any field can be overridden per placement)
at 2.372 stream8 from=0.34,0.20
at 5.558 stream8 from=0.66,0.20
at 12.0 stream8 count=12 gap=0.09 speed=3.6

# one-off shapes and individual bullets
at 45.0 ring count=12 speed=2.0 angle=0deg
bullet at=46.5 from=0.5,0.15 aim=player speed=3.0 spread=4deg

# simultaneous bullets
group 50.0
  bullet from=0.30,0.15 angle=60deg speed=2.0
  bullet from=0.70,0.15 angle=120deg speed=2.0
end

# eight shots, one per beat
repeat 8 every 0.546 start 60.0
  bullet from=0.5,0.15 aim=player speed=3.2 spread=4deg
end
```

Commands: `pattern <name> … end`, `at <time> <pattern|form> [fields]`,
`note`/`bullet [at=<time>] [fields]`, `group <time> … end`,
`repeat <n> every <s> [start <t>] … end`, `section <time> <name>`,
`lyric <time> <text>`, `boss <time> patrol|stay|move <x>,<y> [speed=px]`,
`background <time> color=#rrggbb particles=on|off fade=1.5`,
`particles <time> style=stars|snow count=130 scale=1 speed=1 color=#rrggbb fade=1.5`, and the
`title`/`bpm`/`offset`/`beats`/`song`/`generator`/`volume`/`boss_hp`/`boss_sprite`/`author_score`
headers. `boss_sprite` selects the boss character:
- a built-in id: `cirno`, `hina`, `kurumi` or `scuttle`;
- one custom image path, drawn static;
- or a comma-separated list of image paths, one per animation frame.

`boss_sprite_fps <fps>` sets the frame rate (default `5.5`; `0` holds the first frame
only) and `boss_sprite_scale <factor>` scales it (`0` = automatic: built-ins use
their atlas scale, custom images draw 1:1). Custom paths can use `user://` (writable
in a published game), `res://`, or absolute filesystem paths. Example:

```sob
boss_sprite user://bosses/my_boss.png
boss_sprite_fps 0
boss_sprite_scale 0.8
```

```sob
boss_sprite user://bosses/idle_0.png,user://bosses/idle_1.png,user://bosses/idle_2.png
boss_sprite_fps 8
```

Omitting `boss_sprite` picks a built-in one from the song name. `author_score <n>`
stores the chart's validated author score (written by the editor's Validate flow).

`background <time> [fields]` changes the playfield background colour and whether
particles are visible; `particles <time> [fields]` separately controls the particle
system. Both fade smoothly into the new look and omitted fields keep their previous
value.

`background` fields: `color=#rrggbb`, `particles=on|off`, `fade=<seconds>`
(default 1.5; `0` is immediate).
`particles` fields: `style=stars|snow` (`stars` = points, `snow` = slow swaying
circles), `color=#rrggbb` (particle colour; alias `colour`/`particle_color`),
`count=<n>` (0-512, default 130; aliases `number`/`amount`), `scale=<multiplier>`
(default 1; alias `size`), `speed=<multiplier>` (default 1; 0 stops movement) and
`fade=<seconds>`.

```sob
background 0 color=#000000 particles=on fade=0
particles 0 style=snow count=190 speed=0.3 color=#d8ecff scale=1 fade=0
background 45 color=#241038 fade=2.5
particles 45 style=stars count=130 speed=1 color=#ffd6f0 fade=2.5
background 90 particles=off fade=1
```

`Scene - Out of love.chart` uses the first two lines: an all-black background with
190 slow snow circles for the whole song. Background/particle cues are live-reloaded
by the chart editor and work during scrubbing/preview too.

Fields: `form` (`ring`, `fan`, `stream`, `homing`, `spiral`, `waver`,
`bouncer`, `grower`, `splitter`), `from=x,y` (normalised to 480x560), `aim=player`,
`count`, `speed` (px/frame), `angle` and `spread` (bare radians, `deg` suffix
accepted; default `0`, no spread unless set), `gap` (seconds between stream bullets), `sprite`, `color`, `curve`,
`turn`, `life`, `width`, `warn`. Unknown fields are ignored, so files stay forward
compatible; malformed lines are reported and skipped.

A `stream` with `gap` expands at load time into one note per bullet, each aimed at
the player at spawn: that is the "streaming" dodge — a fast chain aimed at you that
a steady sideways move turns into a tidy trail.

`Charts/Kantina.chart` is authored by hand this way (the generator that writes it
lives in `tools/make_kantina_chart.py` so the musical decisions are visible). Its
structure follows the **measured loudness curve** rather than the analyser's section
labels: `SOB_ANALYZE=1` prints the whole-track level at 0.25 s (`ANALYSE
loudquarter`), which for Kantina gives quiet blocks at 77.5–111.25 and
163.5–203.25 plus the outro from 249.75, and loud blocks at 41–77.5, 111.25–163.5
and 203.25–249.75. Loud blocks get fast aimed streams, fans and rings; quiet blocks
get a calm texture instead — a slow (1.15 px/frame) 12-bullet `wave` ring every six
beats, plus one aimed `droplet` per beat alternating ±16° so it drifts wide of a
stationary player — which keeps roughly 25–30 slow bullets on screen without ever
looking like the loud blocks. The 0–22 s intro is one aimed bullet per detected
guitar attack (times taken from the analysis, coloured by pitch), which is why it
lines up with the guitar instead of a beat grid. The “wait, wait, wait, wait don’t
go!” lines (110.92, 126.20, 197.57, 215.72 s) each get four aimed volleys at
±18° offset (`offset=deg`): they are aimed at the player but pass wide of a
stationary one, so they have to be dodged by moving.

`Charts/puke (106_ true speed).chart` is the other full hand-built chart
(`tools/make_puke_chart.py`, drum onsets in `tools/puke_events.csv`). It runs on
the measured 117.27 BPM / 0.035 s grid with 66 blocks across 4 lanes: a quiet
rain/curved-ring intro, a kick/snare pickup, counter-rotating double pinwheels and
speed-modulated petal flowers in the choruses (geometry ideas adapted from the
MIT-licensed Phaser "Bullet Hell Patterns" tutorial and
BenedictBulletHell.Patterns), a soft-homing + rain verse, wavering "static"
bullets in the build, staggered ring tunnels, a snare-roll trigger burst on
"pulling teeth", a twin aimed stream + fast pinwheel + petals in the final hook,
and a drifting/fading outro. It also uses boss-movement cues to drift the boss
left/right between sections and a lyric accent block at every line.

Block scripts use a C#-like pattern language (`pattern <name> ... end`):

```sob
pattern spiral
  start:                 // once, when the block starts
    a = 69
    color = pink         // default colour inherited by later shots

  default:               // a coroutine that loops until the block ends
    shot(boss, 0 + a, color=red)
    shot(boss, 90 + a, color=black)
    a += 7.7
    sleep 0.3

  default2:              // extra defaults run concurrently
    shot_aimed(boss, player)
    sleep 1.5

  kick:                  // one-shot trigger on every detected kick onset
    shot({random_x(0, 100), 0}, 0, size=small)
end
```

- **Labels**: `start:` runs once at block start; `default:` / `default2:` / ... are
  concurrent loops (each with its own `sleep` pace); `kick:`, `snare:`, `hat:`,
  `drum:` (or `on_kick:` etc.) fire on detected drum onsets in the block. If a
  pattern has no `default:` and no `start:`, its statements are the default loop.
- **Control flow**: `if (...) { } else if (...) { } else { }`, `for (i = 0; i < n; i++) { }`,
  `while (...) { }`, `break`, `continue`, braces or single-statement bodies.
  Statements end at newlines or `;`, so `a = 1; shot(boss, 0); sleep 0.2` works.
  Variables assigned in `start:` (or at top level) are shared by all coroutines;
  variables first assigned inside a `default:` / drum coroutine — including its
  `for` loop counters — are local to that coroutine, so concurrent defaults can
  each use `for (i = ...)` without interfering.
- **Functions**: `shot(from, angleDeg, named...)` and `shot_aimed(from, player, named...)`.
  `angle` is degrees relative to straight down: 0 = down, 90 = left, 180 = up,
  270 = right. `sleep seconds` waits.
- **Named arguments**: `color=` (names like `red`, `black`, `teal`, ... or `#rrggbb`),
  `size=` (`tiny`/`small`/`medium`/`big`/`large`/`huge`), `sprite=`, `speed=`,
  `form=` (`ring`, `fan`, `stream`, ...), `count=`, `spread=` (degrees; default 0),
  `gap=`
  (seconds), `offset=` (degrees, aimed shots), `curve`, `turn`, `life`, `width`, `warn`,
  `growth=` (grower scale gained per second; default 0.72),
  `max_scale=` (grower maximum size multiplier; default 2.6),
  `scale=` (general sprite/collision scale multiplier; default 1),
  `split_scale=`/`split_sprite=`/`split_color=` (splitter piece size/sprite/colour; piece scale defaults to the splitter's `scale=`, other pieces default to the splitter's own),
  `bounce=` (bouncers: `all` default, `sides`/`left_right`/`horizontal`/`lr`
  for both side walls, `left` for left wall only, `right` for right wall only,
  or `no_bottom`), `bounces=` (bouncers: maximum wall
  reflections; omitted/`-1` = unlimited, `0` = straight).
- **Defaults**: omitting `color=`/`size=`/`sprite=`/`speed=` uses the current
  variable of that name; assign it (`color = teal`) or set it on the pattern
  header (`pattern calm color=#9fd0ff`).
- **Sprites**: `ball`, `bigball`, `bullet`, `card`, `crystal`, `diamond`,
  `droplet`, `flea`, `plainball`, `rice`, `soul`, `thickrice`, `wave`, `pointer`,
  `pill`, `apple`, `fire`, `knife`, `kunai`, `arrow`, `heart`, `butterfly`,
  `star`, `star_small`, `scale`.
- **Positions** (arena is 480×560 px): `from` can be `boss` or an offset from
  the boss in pixels — `boss + <5, 0>`, `boss - <0, 8>`, or `p = <5, 0>; shot(boss + p, 0)`;
  a percentage vector `{x, y}` (0–100 of the arena, `{0,0}` top-left, `{100,0}`
  top-right); a pixel vector `<x, y>` (absolute pixels from the top-left, e.g.
  `<240, 0>` top-centre); or a preset (`top`, `left`, `right`, `bottom`, `center`).
  `shot({random_x(0, 100), 0}, 0)` shoots from a random x along the top edge.
  `random_x(a,b)` / `random_y(a,b)` give random percentages; `random(a,b)` gives a
  flat random number (all deterministic per block), and `randi(a,b)` gives a random
  integer from `a` inclusive to `b` exclusive (`randi(1, 4)` -> 1, 2 or 3). Outside `motion(...)`,
  `rand(...)`/`random(...)` is evaluated once per expression run, except that a
  multi-bullet shot's `speed=` expression is evaluated once per bullet. So
  `shot(..., form=ring, count=160, speed=rand(1.5, 2.3))` gives **each bullet its
  own random speed**, and `count=` has no upper cap (the runtime bullet limit is
  `SOB_MAXBULLETS`, default 20000). `rand(...)` inside `motion(...)` is likewise
  evaluated once per bullet. `x=`/`y=` named arguments stay
  normalised 0–1. Notes from `boss + <dx, dy>` are stored as `from=boss` plus
  `boss_offset=dx,dy` in the chart format, and the offset is applied to the live
  boss position at spawn time. Likewise `player + <dx, dy>` (or
  `from=player`) spawns from the live player position plus a pixel offset
  (`from=player`, `player_offset=dx,dy`). `cull_margin=` extends how far outside
  the arena a bullet may be before it is culled (pixels).
- **Expressions**: numbers, variables, `+ - * / %`, comparisons, `&& || !`,
  parentheses, vectors `{x, y}`, functions `sin cos tan abs min max clamp floor
  ceil round sqrt rand randi random rad deg vec`, built-in variables `len`, `start`,
  `end`, `time`, `beat`, `pi`, `tau`, `color`, `size`, `speed`, `sprite`, `form`,
  `count`. `time` is seconds since the song/chart started playing (absolute
  chart time, so it keeps running across blocks and works in expressions like
  `a += 10.6+sin(time/6)*6`); `beat` is beats since the block started. Comments
  are `//`, `/* ... */` and `#` (hex colours `#rrggbb` still work).
- **Bullet motion scripts**: give any `shot` a `motion=motion(...)` timeline (the
  same motion applies to each bullet in a ring/fan/stream, with its own starting
  angle and the shot's `speed` as base speed). Segment functions:
  - `move(seconds)` / `move()` — travel straight at base speed for a duration (or
    forever).
  - `speed(factor, seconds)` / `speed(factor)` — travel at `base speed * factor`
    for a duration (or forever). Example:
    `motion=motion(move(0.25), speed(0.1, 1.0), move())` flies 0.25 s, crawls at
    1/10 speed for 1 s, then resumes at original speed in the same direction.
  - `stop(seconds)` / `stop()` — stand still for a duration (or forever).
  - `hold()` — stand still until the bullet's group is released. Give the shot
    `group=wave1` (a bare identifier or text variable) and call
    `release(wave1)` from the pattern at the moment the group should resume;
    release events are block-scoped and repeatable, so a looping pattern can
    spawn waves over a second, let each bullet stop after `rand(0.4, 0.6)` s and
    release the whole group together.
  - `turn(degrees[, seconds[, factor]])` — instant turn when `seconds` is omitted
    or 0, otherwise move while turning by total `degrees` over `seconds` at
    `factor` speed. `curve(degrees, seconds[, factor])` is the same gradual form.
  - `motion(...)` evaluates immediately per shot, so `move(rand(0.4, 0.6))` gives
    each spawned bullet its own random delay. Motion works with `ring`, `fan`,
    `stream`, `spiral` and single shots (and runs every 120 Hz physics
    tick, so timed turns/curves stay smooth).
- Old piperless scripts (`var`/`set`/`shoot key=value ...`/`repeat step=...`/
  `repeat drums=K,S for=len`) are still understood for older chart files.

Charts store drum onsets in a compact `drums <time>:<K|S|H|O> ...` line (detected
by the analyser with an adaptive median threshold and attack-start timing), so
drum-synced patterns need no audio analysis at playback time and show up as
coloured ticks above the spectrogram.

The calm pattern layers a slow **rain** over the existing rings and aimed droplets:
every 0.14 s a droplet falls from a random x at the top of the screen at
0.9–1.9 px/frame (`shot(boss, 0, x=rand(0.05,0.95), y=0.02, speed=rand(0.9,1.9),
sprite=droplet, color=#9fd0ff)`). Riff blocks after the drums enter (7.48–22.23 s)
also carry a `drums_riff` block on lane 3 that fires a small aimed fan on every
kick and snare (`kick:` / `snare:` labels).

**VS Code support**: `tools/vscode-sob-patterns/` is a full extension for `.sob`,
`.sobpattern` and `.chart` files - syntax highlighting, IntelliSense completion
(labels, keywords, `shot`/`shot_aimed` snippets, named arguments, colours, sizes,
forms, sprites, built-ins, variables declared in the pattern, pattern names,
`motion(...)`/`release(...)` snippets and value-aware `motion=` choices),
hover docs (distinguishing calls like `curve(...)` from fields like `curve=`),
signature help, snippets and an outline. Copy it to
`%USERPROFILE%\.vscode\extensions\sound-of-bullets.sob-patterns-0.1.0` and reload
VS Code (see the extension's README). The in-game pattern editor shares the
highlighting and vocabulary; Ctrl+Space completes there too.

Saving an untouched chart from the editor writes the file back verbatim; editing a
note rewrites it as expanded `note` lines, because the pattern blocks no longer
describe what is on disk. Rewritten charts list `block` lines by start time (then
end and lane) and hand-placed `note` lines by time, so the file reads like the
timeline no matter in which order the blocks were added or dragged.

**Chart import**: `Import` in the editor (or `ChartImporter.Import`) converts
osu! beatmaps (`.osu`, standard/mania), StepMania/Etterna (`.sm`, `.ssc`) and Quaver
(`.qua`) charts. Online converters such as Cascade or UBE can turn other formats
(osu! packs, BMS, Malody) into those. Each hit becomes an aimed bullet from its
column, so the rhythm chart becomes an editable danmaku chart.

Older pipe-separated v1 files (`t|x|y|kind|…`) still load. Notes with the same
timestamp keep their order (the sort is stable), and numbers are written with the
invariant culture so charts are identical on every locale.

A saved chart is loaded automatically next time that track plays; `Regenerate`
rebuilds from the audio and `Reload` re-reads the file from disk.

### Chart editor (`Scripts/Editor`)

Open it from the **pause menu** (`Edit chart`). Everything is mouse driven:

* **Timeline** along the bottom has two lanes. The lighter **ruler** on top holds
  the beat/second labels and sections: click or drag it to move the play head.
  The **note lane** below shows one colour-coded tick per note: a click on a tick
  selects that note (and parks the play head on it), a click anywhere else scrubs.
  A click never lands in a dead zone, even when a spent section puts a tick every
  four pixels. Section names and lyric lines are marked; the mouse wheel (or the
  `-`/`+` buttons) zooms the visible window.
* **Play** (or Space) resumes the audio *and* the chart from the play head, so the
  patterns previewed are the ones at that moment. While the editor is open the chart
  keeps spawning and bullets keep flying, but the player is hidden and cannot be hit.
  Pause freezes on the audio position; scrubbing during playback jumps the song and
  keeps playing.
* **Clicking a marker selects that one note** and the panel on the right shows only
  its properties: `Kind`, `Sprite`, `Aim` and `Tint` are dropdowns; `Time`, `Count`,
  `Speed`, `Spread`, `Angle`, `Pos X/Y`, `Curve`, `Life` and `Width` are spin boxes.
  Nothing is selected when the editor opens.
* **Gizmo**: the selected note is drawn on the playfield as a dot with a direction
  arrow. Drag the dot to move it, drag the arrow to aim it.
* **Pattern blocks**: duration blocks sit on **four lanes** under the note ticks by
  default. Dragging a block down past lane 4, adding a block that needs lane 5+, or
  loading a chart with blocks on higher lanes reveals the extra lanes on demand (up
  to **12** lanes); they collapse back to 4 when no longer used. Drag the body to
  move it in time, drag it up/down to change lane, drag either edge to resize. The
  currently selected block (then shift-picked blocks) wins hit-testing over any other
  nearby block, so resizing never grabs the wrong one.
  Shift-click adds to the selection and keeps the previously selected block/note
  picked; **box selection** also works: drag from empty space in the note lane (or
  block lane) to draw a selection rectangle that picks every hand-placed note and
  overlapping pattern block inside it; hold Shift while dragging to add the box to
  the existing selection. A plain click on empty space still moves the play head.
  `Duplicate`, `Delete` and Ctrl+C apply to the whole selection; undo/redo with
  Ctrl+Z / Ctrl+Shift+Z / Ctrl+Y. `Add block` starts exactly at the play head (no
  beat-grid quantising).
* **Clipboard**: Ctrl+C copies the selection (notes, blocks and boss movement
  cues, as a group when multiple are picked), Ctrl+V pastes it at the play head
  (blocks are recompiled so their notes come with them, and pasted boss cues keep
  their movement parameters), Ctrl+X cuts; Delete removes the selection.
* **Pattern editor** (`Patterns` button): a real text editor (`CodeEdit`) with
  syntax highlighting, line numbers, and autocomplete (Ctrl+Space) for keywords,
  fields (`form=`, `from=`, `speed=`, ...), values, sprites, forms, functions,
  variables, drum kinds and pattern names. `Apply` (or Ctrl+Enter) writes the
  text back into the pattern and recompiles every block using it; `New` starts a
  fresh script pattern.
* **Boss movement** (`Boss` button, and the `boss` lane under the note ticks):
  select a cue marker or pick one from the panel; add cues at the play head with
  `Patrol @ head` / `Stay @ head` / `Move @ head`, edit mode, time and speed
  (px/frame; for patrol this is the smooth approach speed, 0 snaps), delete, or drag
  the boss marker on the playfield with the gizmo to set its exact X/Y. Patrol cues
  expose centre `x`/`y` (%), `amp` in pixels and `freq` in rad/s; with defaults it
  smoothly returns to the absolute default sine path. The previewed conductor
  follows the same cues live.
  The panel's **sprite** dropdown chooses a built-in boss (`Auto (by song)`,
  `Cirno`, `Hina`, `Kurumi`, `Scuttle`) or `Custom...`; the custom path box accepts
  one image or comma-separated animation frame paths, and the `fps` / `scale`
  spin boxes control animation (0 fps = static) and size (0 = automatic). These are
  saved in the chart file as `boss_sprite`, `boss_sprite_fps` and
  `boss_sprite_scale` and work in normal play too.
* **Versions**: `Save ver` snapshots the current chart as `Charts/<song>.v1.chart`,
  `v2`, ...; the version dropdown lists the main chart and every saved version and
  `Load` opens the chosen one. `Import` converts an osu!/StepMania/Quaver chart.
* **Live reload**: while the editor is open it watches the active chart file on
  disk (every 0.2 s). Saving the chart in VS Code (or changing a version file)
  reloads the preview on the fly, keeping the play head and the paused/playing
  state; selections and undo history are cleared because the chart object was
  replaced. A changed file that cannot be parsed leaves the current chart alone and
  shows `live reload failed`.
* **Pattern library** (`Library` button): searchable list of every pattern in
  `Patterns/` with name/tag/description search, a description pane, and three
  colour pickers. Select a pattern and press `Add to chart at play head` (or
  double-click it). This copies the rendered pattern script into the chart under
  its own name (a `_2` suffix if that name already exists) and places a block for
  it at the play head on the first free lane, then returns to the main editor
  panel showing the new block and a status line. The copy is completely independent
  of the library and can be edited in `Patterns` or resized/moved like any other
  block.
* **Validate** (`Validate` button): saves the current chart, then starts a real
  full run from the start of the song with normal scoring and hits. When the song
  ends, the result screen shows the candidate author score: your final score with
  all hit penalties added back (continue fees are still kept). `Accept score`
  writes `author_score <n>` into the chart file and returns to the editor; `Back to
  editor` (or Esc) discards the candidate. You can validate again later to replace
  the saved author score.
* **Test from Playhead** (`Test from Playhead` button): closes the editor and
  immediately plays from the current play head with 3 lives and 3 bombs. Hold R
  returns to the same play head instead of the start of the song; Esc while testing
  goes straight back to the chart editor at that same play head. Reaching the end of
  the song returns to the chart editor instead of the results screen and never
  records a score or high score. Chart edits stay in memory while testing; save them
  with `Save` as usual.
* Buttons: `Add note`, `Duplicate`, `Delete`, `Validate`, `Save`, `Regenerate`,
  `Add block`, `Patterns`, `Boss`, `Library`, `Test from Playhead`. Space toggles
  playback; Esc closes open panels or opens the pause menu.

### Pattern library and test room

Library patterns are `.sob` files in `Patterns/` (project) or `user://Patterns`
(user overrides by name). They use the same `pattern <name> ... end` syntax as
charts; one file can hold any number of patterns. The built-in library ships as
`Patterns/common.sob` (20 common patterns) and `Patterns/voidentropy.sob` (16
converted phases). Library metadata lives in the pattern header fields:

```sob
pattern full_width_slow_rain
colors:#9fd0ff,#b7e3ff,#ff7fd2
tags:common,calm,rain
desc:"Slow full-width rain: a wave ring with two aimed side droplets..."
default:
  shot(boss, 0, form=ring, count=14, speed=1.6, sprite=wave, color={color1})
  ...
end
```

Inside a block, before the script, `colors:` sets up to eight comma-separated
colour slots, `tags:` lists tags, `family:` labels a variation family (patterns
with the same family are rotated by the generator), and `desc:` is a short
description (quoted values may contain spaces). Any pattern header fields (e.g.
`pattern foo speed=2`) are carried over as pattern defaults when copied into a
chart. A single script file without a `pattern` header still loads, using its
filename as the pattern name.

`Patterns/common_variations.sob` adds three variations each of the common
`full_width_slow_rain`, `rising_spiral` and `scarlet_shoot` families plus two
variations of `cirno_icicle_curtain`, all with kick/snare/hat triggered accents:

- `full_width_slow_rain_curtain`, `full_width_slow_rain_lantern`,
  `full_width_slow_rain_petals`
- `rising_spiral_ring` (rotating rings from the boss),
  `rising_spiral_top_rings` (rings from random positions across the top of the
  screen), `rising_spiral_lattice` (alternating curved arms and big orbs)
- `cirno_icicle_curtain_hail` (heavier crystal hail with weaving bouncer
  diamonds), `cirno_icicle_curtain_mirror` (curved icicle sheets with mirrored
  bouncers)
- `scarlet_shoot_embers` (twin heavy orbs + ember rings),
  `scarlet_shoot_halo` (pulsing rings + aimed fire fans),
  `scarlet_shoot_comet` (curved fire comets + rotating rings)

`{color1}` … `{color8}` are replaced with the chosen colour slots
when previewing or adding to a chart (unused slots keep the pattern's `colors:`
defaults). Entries are listed alphabetically.
Included common entries: `full_width_slow_rain`, `aimed_stream_riff`,
`accelerating_aimed_stream`, `calm_ring_and_droplets`, `calm_double_ring_rain`,
`loud_streams_and_fans`, `build_fans_and_rings`, `rotating_four_rays`,
`alternating_aimed_fans`, `rising_spiral`, `crystal_lace_counter_spiral`,
`corner_pinch_left`, `corner_pinch_right`, `aimed_scream_volleys`,
`end_scream_wide`, and the drum-triggered set `drum_curve_bursts`,
`drum_kick_pulse`, `drum_snare_fan`, `drum_hat_drizzle` and `drum_full_kit`
(kick/snare/hat blocks that fire when chart drum onsets match).
`Patterns/common_variations.sob` adds the family variations listed above. Motion-script
examples live in `Patterns/common.sob` as `motion_slow_speed_change`,
`motion_group_release`, `motion_timed_turns` and `motion_curved_arcs`.
`Patterns/common2.sob` adds nine more showcase patterns inspired by Touhou 6
spell-card ideas: `starbow_rainbow`, `sakuya_time_stop`, `perfect_freeze`,
`maze_of_love`, `scarlet_shoot`, `meiling_rainbow_wind`,
`cirno_icicle_curtain`, `flandre_four_of_a_kind` and `player_orbit_pulse`. All 16
voidentropy phases are included as
`void_phase00_snipe` … `void_phase15_ending_aura` (ring/fan/stream/rain/spiral
equivalents using the library's `boss` emitter; phase 9 reproduces the original
player-centred 15/18/8/9/4-bullet rings around the live player, and phase 15,
which has no projectiles in the original, is a slow curved ring).

The **Pattern Test Room** (small button at the bottom-left of the main menu) shows a file selector
that groups the library per `.sob` file (`common.sob`, `common2.sob`,
`common_variations.sob`, `voidentropy.sob`, ...), the pattern list for that file, a BPM slider (40–300),
drum beat selector (defaults to `No drums`), boss movement
selector (`Patrol (default)` or `Static`), eight colour
pickers (slots 1–8), the description/tags and a 60-second timer. Boss patrol uses the same
default sine path as charts (other chart boss modes are `Stay` and `Move` cues on
the chart timeline); `Static` holds the boss at the top-centre anchor. Drum beats are common rhythms (`Basic 4/4`,
`Four on the floor`, `Rock beat`, `Half-time`, `Breakbeat`, `Kick only`,
`Snare only`, `Hi-hat only`, `No drums`) converted into synthetic kick/snare/hat
onsets at the chosen BPM, played audibly through MIT-licensed SR-16 drum samples
(`Assets/Sfx/Drums/`, see `THIRD_PARTY/README.md`) so drum-triggered patterns can
be previewed; changing BPM, beat, colours or pattern restarts the preview with
the new settings. `Take hits (vulnerable to bullets)` enables real collisions
(0.15 s hit delay, bombs, lives and respawn; auto-continues if lives run out) for
testing dodging, while it stays off by default so the player is invulnerable.
`Space` (or `P`) pauses/resumes the preview without clearing bullets. `Show hitboxes (H)`
toggles the Pattern Test Room hitbox overlay: it draws every enemy bullet's actual
collision ellipse in green and the player's collision point in pink. The overlay
is only shown in the Pattern Test Room; the checkbox starts enabled with
`SOB_HITBOXES=1`. It runs
with no music or decoding, uses the conductor as the boss, hides the HUD, makes
the player movable with the arrow keys/WASD, and loops the pattern when the
60 seconds are up. `Replay` / `R` restarts
it, `ESC` or `Back to menu` returns. The room watches `Patterns/*.sob` and
`user://Patterns/*.sob` and automatically reloads the list and recompiles the
current pattern when a library file is saved on disk (keeping the selected
pattern and colour tweaks), just like the chart editor's live reload.
(`SOB_ROOMBPM`, `SOB_ROOMDRUMS` and `SOB_ROOMBOSS` set the initial BPM/beat/boss
mode for tests/captures.)

Saving writes to the project's `Charts/` folder, so the file can be opened in any
text editor or committed next to the project.

The analyzer is validated with a synthetic drum loop
(`tools/make_synth_test.py` writes a 140 BPM wav with kick/snare/hat): it reports
139.5 BPM and exactly 8 snares for a four-bar loop.

## Lasers and exotic bullets

Lasers are implemented as beams rather than projectiles (`Scripts/Game/LaserField.cs`):
three phases (thin warning line, short swell, damaging beam, fade), their own draw
pass and their own collision (distance from the player to the sampled beam), with
curved beams sampled into a polyline.

**The generator no longer places any.** Boss beams that sweep are extremely easy to
make undodgeable — two sweeps entering from opposite edges close the gap between
them, which is exactly what happened in *Kantina* — so auto-generation leaves them
out entirely. The chart format and the editor still support `laser`, `sweep` and
`curve` notes if you want to place one by hand, and a fairness pass
(`LimitLasers`) enforces that only one beam is ever on screen at a time, caps its
rotation to ±0.85 rad and gives wide beams a long warning.

| Chart kind | Behaviour |
| --- | --- |
| `laser` | straight beam, fixed angle |
| `sweep` | beam whose angle rotates while it fires (`speed` = rad/s) |
| `curve` | beam bent into an arc (`curve` = radians per 100 px) |

Notes carry `width` (beam half-width) and `warn` (frames of warning), so the same
kind covers a thick slow boss beam and a thin fast one.

Exotic projectiles are chart kinds too, implemented as per-bullet behaviour rules:

| Kind | Behaviour |
| --- | --- |
| `splitter` | spawns one parent that bursts into `count` pieces after `life` frames (default 45), with the piece ring rotated to the parent's heading; pieces use `split_sprite=`, `split_color=` and `split_scale=` (absolute scale multiplier; defaults to the parent's `scale=`) |
| `waver` | snakes sideways while travelling |
| `bouncer` | reflects off the playfield walls; `bounce=sides` (or `left_right`/`horizontal`/`lr`) reflects both side walls, `bounce=left` left wall only, `bounce=right` right wall only, `bounce=no_bottom` skips the bottom edge, and `bounces=N` limits the number of reflections (default unlimited, `0` = no bounce) |
| `grower` | grows while it flies (a bigger hitbox over time); `growth=` sets scale gained per second (default 0.72), `max_scale=` sets the maximum size multiplier (default 2.6×), while `curve=` is the legacy per-frame rate (`curve × 30` per frame) |

The generator sprinkles the bullet variants into the families that suit them —
growers in `wall`, wavers in `needle`, splitters in `pulse` — at roughly one in
three to one in five occurrences, so they stay rare.

## Lyrics and genre

**Lyrics.** A `<song>.lrc` next to the track (project or user data) is loaded
automatically, and the chart gains a vocal layer: every line starts with a curved crystal ring
whose size follows the line's length, and its colour follows the line's sentiment —
gold for positive lines, blue for negative ones (a small valence word list does the
scoring). Strong lines also throw a ring. Lyric lines are saved with the chart
(`lyric=12.0|the words`) and drawn on the editor timeline.

**Fetching lyrics.** Lyrics are loaded automatically as part of the analysis: a
sidecar is used if present, otherwise the track is looked up on
[LRCLIB](https://lrclib.net) once per session and the result saved as a sidecar
before the chart is generated — no button needed. `Y` re-runs the lookup (useful
after editing a file name, or when a previous lookup missed). A failed lookup is
remembered for the session so it does not retry on every regeneration. It is free and keyless, returns LRC (`[00:17.12]
text`), and only wants a `User-Agent` and gentle rates — which is why the game only
calls it on request.

Matching is the interesting part, because file names are inconsistent
(`yeule - inferno` is artist-title, `Slime - Gezebelle Gaburgably` is
title-artist, `puke (106_ true speed)` has no artist at all):

1. the name is split on `" - "` (underscores normalised, spaces collapsed);
2. up to six candidate requests are tried in order — `/api/get` with the names both
   ways round and the track's own duration, then `/api/search` with `track_name`,
   `q="<title artist>"`, the title without its brackets, and finally the bare title;
3. every returned record is scored and **verified**: the duration must be within
   2 % of the decoded track (clamped to 2-5 s), the names must agree in either order, and the
   title must be an exact match rather than a containment one before it wins.
   Otherwise it is rejected — a wrong lyric sheet is worse than none.

The sidecar is written with `[ti:]` / `[ar:]` headers so you can see which record
was chosen.

Measured on this project's tracks: `yeule - inferno`, `Slime - Gezebelle
Gaburgably`, `puke (106_ true speed)` and `Kantina` all resolve to the correct
record with synced lyrics; `TO SEE THE OTHER SIDE`, `what is your name_ - U & I`
and `ld50-finalwithend` have no record on LRCLIB at all (verified with direct API
queries), so those report "no lyrics for this track" and can be filled in with a
hand-written `.lrc`.

Research notes for the other options: *Genius* needs OAuth and does not return full
lyrics; *Musixmatch* is paid; *lyrics.ovh* is keyless but has no timings;
*MusicBrainz* (`/ws/2/recording?query=...&fmt=json&inc=genres`) is the best keyless
genre source but allows one request per second and is non-commercial; *Deezer*'s
public API has album-level genres under a restrictive ToS. LRCLIB was the only
option that is free, keyless and time-synced, so that is the one wired in.

**Genre.** Rather than depend on a network, the analyser guesses a genre from
tempo, loudness, brightness and onset density (`ambient`, `pop`, `rock`,
`electronic`, `metal`, `drum & bass`). It appears in the chart header and the
console summary. Because a network genre would only be a nicer version of the same
signal, the local guess is the default and the online lookups stay optional.

## Scoring

Score is damage first, and mistakes cost you:

```
score = 10 * damage dealt + kill bonuses + graze - hit penalties - continue fees
final = score + perfect bonus (100,000 when 0 bombs used and 0 hits taken)
```

* **Damage** is the main source. Every hit point dealt is 10 points, and damage to
  a boss counts **triple**, so the conductor (music mode) and the stage boss
  (classic mode) are what you want to be shooting.
* **Hits** cost 15% of the points you have earned *at that moment*, with a 2,500
  floor. An early mistake is cheap; a mistake late in a good run is not, and the
  score can never go negative.
* **Graze** pays 10-30 points per graze and **kills** pay 500 (20,000 for a boss).
  They are deliberately small next to damage.
* **Bombs** expand a ring to the far edges of the arena (864 px reach) that clears
  enemy bullets and deals 300 damage to anything caught in it. Using one during the
  0.15 s after any hit cancels that hit entirely, so keep a bomb in reserve.
* **Dying** (losing the last life) pauses everything like the pause menu and shows
  `YOU DIED`: hold **R** to restart, or press **Enter** to continue. Continuing puts
  you back at 3 lives (and refills bombs to at least 3) and takes **50% of your
  score** as a continue fee. Each continue stacks.
* **Perfection bonus**: finishing with **0 bombs used and 0 hits taken** adds a big
  **+100,000** bonus on the results screen.
* Emptying a boss bar pays 50,000 and refills it. It is otherwise just a flourish:
  no screen clear and no sound.

The results screen shows a card with the score breakdown: damage dealt, graze,
breaks, hit penalties, continue fees, the perfection bonus and the total
score, plus run stat tiles for hits taken, damage/sec, bombs used and graze count.
If the chart has an `author_score`, the badge shows a grade and the score
percentage (`GRADE A - 87%`) based on how close the run got to it: **S+** above
the author score, **S** within 2%, **A** down to 90%, **B** 80%, **C** 70%,
**D** 60%, **E** 50%, and **F** below 50%. The best score per song is saved in
`user://highscores.cfg` (not in the chart) and shown in the main menu alongside
its grade and percentage. The
HUD during play shows total score, `DMG` (damage points), graze, lives and bombs.

## Options

**Esc** in game opens a pause menu with Resume / Restart run / Back to menu and the
options panel. The main menu's top-right cogwheel button shows the same panel.

- **Volume** sliders for Master, Music and Effects. These are separate audio buses
  (`Music` and `Sfx` are created at startup if missing and send to `Master`), so the
  music can be lowered without losing the bomb.
- **Controls**: click a key to rebind it, press the new key, Esc cancels. Binding a
  key that another action uses takes it away from that action (which falls back to
  its default), so the input map stays unambiguous.
- **Visuals**: `Boss position blob` and the master `Falling particles` toggle.
  Turning falling particles off hides them everywhere, even on charts whose
  `particles` cues request them. Background and particle colours/styles/count/speed
  are per-chart via the `background`/`particles` chart commands.
- **Quit Game**: in the main menu's Options overlay beside Back; in the pause
  menu it sits below `Back to menu`. Changes apply live even while the options panel is open
  over a paused run.

Settings are written to `user://settings.cfg` as soon as they change:

```
[audio]
master=0.85
music=0.85
sfx=0.9
[display]
boss_blob=true
background_particles=true
[gameplay]
autoplay_bot=false
[keys]
shoot=Z
bomb=X
...
```

## Performance

Bullets are not scene nodes. Each (sprite, colour) pair owns one
`MultiMeshInstance2D` whose instance buffer is rebuilt every frame — 16 floats
per instance (a row-major 2×4 transform plus RGBA plus 4 custom-data floats) — so
the whole field is a handful of draw calls. Instance alpha carries the spawn
fade-in. Animated bullets keep a single batch per sprite/colour and select their
atlas frame through custom data; instance slots persist for each bullet's lifetime
so overlapping draw order is stable (no flicker when animations advance or other
bullets are removed).

Measured with `SOB_STRESS` on this machine:

| Bullets | Bullet update | Whole physics frame |
| --- | --- | --- |
| 3,000 | 0.6 ms | 0.8 ms |
| 4,000 | 1.2 ms | 1.4 ms |
| 12,000 | 2.4 ms | 2.6 ms |
| 14,000 | 3.5 ms | 3.6 ms |

Each batch also gets a generous custom AABB and canvas rect. Without them the
renderer recomputes bounds from instance data only at upload time, and a batch can
be culled for a frame while bullets are flying outside its stale box — which looks
like bullets flickering out. Buffer growth uses `Array.Resize`, so instances
already written in a frame survive a capacity increase.

Projectiles whose velocity can never change bake their sprite rotation at spawn,
skipping an `atan2` and two trig calls per bullet per frame; collisions first do a
cheap distance reject, so only bullets near the player run the ellipse sweep; dead
bullets are swap-removed from the list instead of shifting it.

Gameplay avoids per-frame managed allocations: the HUD and boss-sprite resolution
cache their previous values, environment switches are read once at startup, and the
boss-X blob reuses its polygon buffer. Every bullet batch a chart can spawn (plus
player shots) is warmed for one frame behind the opaque loading screen, so shader
compilation, atlas creation and texture uploads happen before gameplay starts.

`SOB_BENCH=1` runs a deterministic frame-pacing benchmark of the selected chart
(see the debug hooks below): it drives the chart clock from the physics step, disables
player collisions, and prints per-frame percentiles, dropped-frame counts (frames over
16.67 ms / 33.33 ms), peak bullet/batch counts and GC/allocation totals when the chart
ends. Run it windowed with `--position 4200,3200 --fixed-fps 60 --disable-vsync` for the
fastest full-song pass.

Latest all-song benchmark (windowed, `--fixed-fps 60 --disable-vsync`):

| Chart | Frames | Avg ms | p99 ms | p999 ms | Max ms | Dropped >16.67 / >33.33 | GCs |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Kantina | 17,074 | 3.503 | 4.510 | 5.273 | 8.588 | 0 / 0 | 0 |
| ld50-finalwithend | 6,285 | 3.513 | 4.483 | 4.966 | 7.267 | 0 / 0 | 0 |
| OMORI OST - 086 Worlds End Valentine | 8,858 | 3.617 | 4.712 | 5.647 | 7.024 | 0 / 0 | 0 |
| puke (106% true speed) | 12,055 | 3.616 | 4.690 | 5.200 | 7.863 | 0 / 0 | 0 |
| Scene - Out of love | 9,339 | 3.726 | 4.791 | 5.447 | 8.776 | 0 / 0 | 0 |
| maimai rintaro soma | 10,442 | 3.463 | 4.434 | 4.898 | 7.905 | 0 / 0 | 0 |

No chart drops a frame at 60 Hz. On first load the opaque loading overlay is held past
the engine/OS cold-start settle window (audio is paused so the opening bars are not
skipped) and one collection is run behind it, so startup work does not land in gameplay.

## Debug hooks

Set these environment variables before launching (they are inert otherwise):

| Variable | Effect |
| --- | --- |
| `SOB_GOD=1` | The player cannot be hit (for screenshots / pattern testing) |
| `SOB_AUTOFIRE=1` | Shots are always fired |
| `SOB_CAPTURE=<frame>` | Saves the window to `user://capture.png` on that frame |
| `SOB_PERF=1` | Prints per-frame bullet/physics timings every 120 frames |
| `SOB_BENCH=1` | Runs a deterministic full-song frame benchmark and prints percentiles, dropped frames, peak bullets/batches and GC stats at the end |
| `SOB_STRESS=<n>` | Keeps `n` bullets alive, for performance measurement |
| `SOB_SONG=<substring>` | Starts with the first track whose path matches |
| `SOB_ANALYZE=1` | Prints the full music analysis (tempo, onsets, bars, key) |
| `SOB_CHARTTEST=1` | Round-trips the generated chart through the file format and checks dispatch |
| `SOB_EDITOR=1` | Opens the chart editor as soon as a chart is ready |
| `SOB_EDITORPATTERN=1` | Opens the pattern text editor with `SOB_EDITOR=1` (for captures) |
| `SOB_EDITTEST=1` | Scripted editor run: injects key events and prints the result |
| `SOB_DAWTEST=1` | Scripted DAW check: clipboard, lane drag, pattern editor/autocomplete, versions, import |
| `SOB_PATTERNTEST=1` | Checks the C#-like pattern language (labels, concurrent defaults, drums, if/for/while, vectors, randoms) |
| `SOB_RELOADTEST=1` | Writes the chart file while the editor is open and checks live reload (paused and playing) |
| `SOB_SCRIPTDEBUG=1` | Prints per-block script compile stats (notes, steps, warnings) |
| `SOB_LOADINGTEST=1` | Checks the loading overlay (frozen player, progress, song-name banner, mid-run track switch) |
| `SOB_LOADINGCAPTURE=<frame>` | Saves a screenshot of the loading overlay on that loading frame |
| `SOB_RESTARTHOLDTEST=1` | Holds R through a reset and checks it needs a release + new press before resetting again |
| `SOB_EDITFIXTEST=1` | Editor checks: exact Add block start, dynamic lanes to 12, shift-click selection, selected-block priority, live editor boss + boss cue gizmo, adding a library pattern |
| `SOB_EDITPLAYTEST=1` | Editor test-play check: Test from Playhead lives/start, Reset returns to play head, song end returns to editor without results |
| `SOB_BULLETORDERTEST=1` | Checks animated bullets share one batch and keep stable instance slots through animation/removal |
| `SOB_PATTERNROOM=<name>` | Opens the Pattern Test Room directly on the first matching library pattern (for captures/tests); `SOB_ROOMBPM`, `SOB_ROOMDRUMS` and `SOB_ROOMBOSS` set the initial BPM, beat and boss mode |
| `SOB_LIBRARYTEST=1` | Loads and compiles every pattern library entry with custom colours (and synthetic drums) |
| `SOB_GENTEST=1` | Generates a synthetic multi-section chart and checks pattern-block round-trip/save/reload |
| `SOB_ROOMTEST=1` | Checks the pattern room starts, runs, switches pattern, recolours live, changes BPM/drum beat and switches boss movement modes |
| `SOB_DEATHBOMBTEST=1` | Checks hit delay/bomb lock, death screen pause, Enter continue (3 lives, -50% score) |
| `SOB_SEEKTEST=1` | Scrubs, resumes, and checks the audio clock, the chart clock and the spawned bullets |
| `SOB_CLICKTEST=1` | Clicks the timeline with real mouse events (ruler seek, tick select, tick drag) |
| `SOB_BOT=1` | An automated dodger plays the chart instead of the keyboard |
| `SOB_BOTREPORT=1` | Prints per-family seconds, notes, variants, hits, clearance, pressure, boxed % |
| `SOB_BOTLEVEL=2` | Handicaps the bot (focus speed, 14-frame lookahead, re-decides every 5 frames) |
| `SOB_MUTE=1` | Mutes the master bus (any test flag below does this automatically) |
| `SOB_SOUND=1` | Forces audio back on during a test run |
| `SOB_SKIPMENU=1` | Starts the first track straight away, skipping the menu |
| `SOB_AUTOFIRE=1` / `SOB_FOCUS=1` | Hold shot / focus, for automated runs |
| `SOB_BOMBFRAME=<frame>` | Fire a bomb at that frame (for capturing the wave) |
| `SOB_CAPTURE=100,600` | Save several frames as `capture_<frame>.png` |
| `SOB_CAPTUREAT=<seconds>` | Save one frame when the song reaches that time |
| `SOB_OPENPAUSE=1` / `SOB_OPENOPTS=1` | Open the pause menu / options overlay |
| `SOB_SETTINGSTEST=1` (write) / `=2` (read) | Exercise the settings file |
| `SOB_LYRICSTEST=<query>` | Fetch lyrics at startup (`1` = use the track name) |
| `SOB_MENUPLAY=1` / `SOB_MENUEDIT=1` | Menu picks play / edit automatically |
| `SOB_COVERPREFETCH=1` | Looks up/caches cover art for every library track, printing each match, then quits |

### Automated gameplay testing

`SOB_BOT=1` hands the controls to a human-like dodger. It stays in focus mode by
default, plans in short chunks (~6 Hz) using only the eight directions a keyboard
can produce (plus standing still), holds its direction between decisions, and
stands still whenever its spot is safely clear instead of chasing maximum
clearance. A movement direction is held for at least 15 legacy frames before it
can switch to another direction, so the bot taps or holds instead of twitching
through several angles in half a second; stopping is always allowed, and it may
break the hold early only when continuing would actually collide or enter a tight
gap while a clearly safer path exists. It is kept inside an inset play area with
strongly rounded corners so it cannot camp in screen corners, with a calm
lower-middle home zone it drifts back to when safe. Each decision batches enemy bullets once and scores the candidate paths
over a short ~0.37 s lookahead, using each bullet's hitbox plus a safety margin,
exact asymptotic/accelerated extrapolation for simple moves, and extra margin for
curved/scripted bullets. An emergency bomb is only spent when the exact next-tick
swept ellipse test predicts a real collision. It never dies — hits are counted and
it recovers after 60 frames — and in bot mode the chart clock is driven by the
frame clock rather than the audio device, so a whole 200 s track can be run
headless in seconds. In debug builds (and debug exports) the main menu's
**Autoplay** toggle uses the same dodger with auto-fire enabled and the normal
audio clock; autoplay results show `AUTOPLAY / SCORE NOT SAVED` and never touch
the high-score file. With autoplay on, the OMORI chart benchmark measures avgMs
3.91, p99 5.15, max 9.33, 0 dropped frames and 0 GCs, and the full chart bot run
reports 0 hits (2 emergency bombs).

```powershell
$env:SOB_SONG="puke"; $env:SOB_SKIPMENU="1"; $env:SOB_BOT="1"; $env:SOB_BOTREPORT="1"
Godot_...console.exe --headless --path . --fixed-fps 60 --quit-after 12100
```

Every 20 s it prints one line per pattern family:

| Column | Meaning |
| --- | --- |
| `secs` / `notes` | time spent in that family and how many chart notes it authored |
| `variants` | distinct `kind/proto/count/speed` signatures — the literal variety |
| `hits` | times the dodger was touched (0 = feasible, ≥1 = it found no path) |
| `min` / `avg` | closest bullet distance in that family (pixels) |
| `press` | bullets within 120 px, weighted by closeness |
| `near%` | frames with a bullet inside 40 px |
| `open%` | frames with nothing inside 150 px |
| `boxed%` | frames where no direction offered 5 px of room |

Rule of thumb: `boxed%` above a few percent or `hits > 0` means a family is too
tight; `open%` near 100 means nothing is happening. `SOB_BOTLEVEL=2` handicaps the
bot (focus speed, 14-frame lookahead, one decision every 5 frames) and is the
better proxy for a casual player; level 1 is the feasibility check.

### Testing without disturbing the desktop

Any `SOB_*` test flag (`SOB_CAPTURE`, `SOB_STRESS`, `SOB_CHARTTEST`, `SOB_EDITTEST`,
`SOB_ANALYZE`, `SOB_PERF`, `SOB_GOD`, `SOB_SKIPMENU`, `SOB_SONG`, `SOB_RESTARTFRAME`,
`SOB_BOMBFRAME`, `SOB_LYRICSTEST`, …) mutes the master bus automatically — the list
lives in `DebugFlags.TestFlags` so new hooks cannot silently start making noise — the
decoder and analyser read the mixed stream, not the device, so the tests are
unchanged. Playback position still advances, so chart playback stays in sync.

Use `--headless` when no screenshot is needed (no window at all), and
`--position` to park the window off-screen when one is:

```powershell
# no window, silent
Godot_...console.exe --headless --path . --fixed-fps 60 --quit-after 900

# renders (for SOB_CAPTURE) but sits outside the visible desktop, silent
Godot_...console.exe --path . --position 4000,3000 --fixed-fps 60 --quit-after 1200
```

`--headless` uses a dummy audio device whose playback position never advances, so
anything that depends on the song clock (chart playback, `SOB_SEEKTEST`, the editor's
Play button) must be checked in a windowed `--position` run.

The capture is useful for headless-ish visual checks:

```powershell
$env:SOB_GOD="1"; $env:SOB_AUTOFIRE="1"; $env:SOB_CAPTURE="2100"
& "C:\Users\Admin\Desktop\Godot_v4.7.2-stable_mono_win64\Godot_v4.7.2-stable_mono_win64_console.exe" `
    --path . --fixed-fps 60 --quit-after 2105
```

**Never stop Godot with `Get-Process *Godot* | Stop-Process`.** The editor is the
same executable as the test binary, so that kills open editor windows. Use
`tools\stop-test-godot.ps1` (`-DryRun` to preview): it only stops processes that
are headless or parked at `--position 4200,3200` and never ones started with
`--editor`. Test runs also finish on their own via `--quit-after`.

## Layout

```text
Assets/Bullets/     enemy bullet masks (Taisei + Azulene) + player shot sprites
Assets/Enemies/     fairy / bigfairy / hugefairy frames
Assets/Fx/          fairy circles, flare particle
Assets/Player/      reimu_00..10
Scenes/Main.tscn    node tree only
Scripts/Core/       Cx, MoveParams, Geometry, constants, debug flags, input setup
Scripts/Audio/      decoder, resampler, FFT, song analysis, song library, music system,
                    lyrics (LRC parsing, sentiment, LRCLIB fetch), cover-art lookup/cache
Scripts/Charts/     chart model + file format, pattern language + library, generator,
                    player, storage
Patterns/           common pattern library (.sob files, up to eight colour slots each)
Scripts/Editor/     in-game chart editor
Scripts/Menu/       main menu and results screen
Scripts/Game/       player, bullets, enemies, patterns, stage, fx, starfield, lasers
Scripts/UI/         HUD, loading/death/pattern-room overlays
TestData/           drop songs here (subfolders included; Ignored/ is only
                    excluded from git, not from the game)
Charts/             saved charts (plain text, one file per track)
Scenes/Menu.tscn    main scene: rhythm-dashboard track select (UI is in the scene)
Scenes/Result.tscn  results screen
Assets/Bosses/      four Taisei boss characters, 6 idle frames each
Assets/Sfx/         Taisei sound effects (converted to Ogg Vorbis)
tools/              synthetic drum-loop generator used to validate the analyzer
Shaders/            bullet.gdshader (port of sprite_bullet)
THIRD_PARTY/        Taisei/Azulene/SR16 licenses + asset provenance
```

## License

The ported code and assets from Taisei and Azulene are MIT licensed; the full
license texts are in `THIRD_PARTY/taisei-COPYING.txt` and
`THIRD_PARTY/azulene-LICENSE.txt`. See `THIRD_PARTY/README.md` for the per-file
provenance.
