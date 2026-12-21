# Third-party assets and code

## Taisei

Project: **Taisei** - https://github.com/taisei-project/taisei
License: MIT (see `taisei-COPYING.txt`, the repository's `COPYING.txt`).

Copyright (c) 2011-2026 Lukas Weber
Copyright (c) 2012-2026 Andrei Alexeyev

### Code ported to C#

| Taisei source | This project |
| --- | --- |
| `src/move.c` | `Scripts/Core/MoveParams.cs` |
| `src/util/geometry.c` (`lineseg_ellipse_intersect`, `lineseg_circle_intersect`, bbox helpers) | `Scripts/Core/Geometry.cs` |
| `src/projectile.c` (spawn/update/angle/collision/graze/viewport cull) | `Scripts/Game/BulletField.cs`, `Scripts/Game/Bullet.cs` |
| `src/projectile_prototypes/basic.inc.h`, `player.inc.h` | `Scripts/Game/BulletPrototypes.cs` |
| `src/player.c`, `src/player.h`, `src/plrmodes/reimu.c` | `Scripts/Game/PlayerController.cs`, `Scripts/Core/Constants.cs` |
| `src/enemy.c`, `src/enemy_classes.c` (fairy movement/circle) | `Scripts/Game/Enemy.cs`, `Scripts/Game/EnemyField.cs` |
| `shader/sprite_bullet.frag.glsl` | `Shaders/bullet.gdshader` |

The code was rewritten in C# against Godot's API, but the structure, constants
and per-frame order intentionally follow the originals so the behaviour can be
compared 1:1. See the comments in each file for the specific source function.

### Assets

All files below were copied from the Taisei repository.

Enemy bullet masks - `atlas/special/proj/` (downloaded as-is):

`ball.webp`, `bigball.webp`, `bullet.webp`, `card.webp`, `crystal.webp`,
`diamond.webp`, `droplet.webp`, `flea.webp`, `pill.webp`, `plainball.webp`,
`pointer.webp`, `rice.webp`, `soul.webp`, `thickrice.webp`, `wave.webp`

Also `apple.png` from `atlas/special/proj/apple.png` (Taisei's `basic.inc.h`
declares the `apple` prototype, which the earlier extraction missed).

Player shots - `atlas/common/proj/`:

`ofuda.png`, `needle.png`

Player character - `atlas/common/player/`:

`reimu_00.png` ... `reimu_10.png`

Enemies - `atlas/special/enemy/`:

`fairy_blue_0..3.webp`, `fairy_red_0..3.webp`, `bigfairy_0..3.webp`,
`hugefairy_0..3.webp`

Bosses - `atlas/common/boss/` (frames 0-5, the "main" idle animation of each
`.ani`): `cirno.frame0000..0005.png`, `hina.*`, `kurumi.*`, `scuttle.*`

Sound effects - `resources/00-taisei.pkgdir/sfx/`:

`bomb_reimu_a`, `enemydeath`, `bossdeath`, `death` (Opus in the repository;
re-encoded here to Ogg Vorbis, which is what Godot decodes, with
`ffmpeg -c:a libvorbis -q:a 5`).

Effects - `atlas/common/` and `atlas/common/part/`:

`fairy_circle.webp`, `fairy_circle_big.webp`, `fairy_circle_red.webp`,
`part/flare.png`

### Licence notes

`taisei-COPYING.txt` is the project's MIT licence. It carves out exactly one
exception: the original soundtrack under `resources/00-taisei.pkgdir/bgm/` is
CC-BY 4.0 (composed by Tuck V). Everything used here — graphics, sound effects
and code — falls under the MIT licence, so the required notice is the one in
`taisei-COPYING.txt`.

No music or dialogue portraits from Taisei are included.

## Azulene bullet sprites

Project: **Azulene** - https://github.com/phsonh/azulene
License: MIT (see `azulene-LICENSE.txt`).

Copyright (c) 2026 Lonely Owl

The following bullet sprites were taken from Azulene's `bullet/` sheets (red
variant, first cell) and converted to Taisei's R/G/B mask layout for this game's
`sprite_bullet` shader, with directional sprites rotated to point up like
Taisei's masks:

`knife.png`, `kunai.png`, `arrow.png`, `heart.png`, `butterfly.png`,
`star.png` (from `star_big`), `star_small.png`, `scale.png`.

`fire.png` is frame 0 of Azulene's 12-frame `fire` strip (each 96x64 frame
rotated and converted the same way, then placed in a 136x136 cell with the
stationary white head centred so the fireball's position and hitbox sit on the
head instead of the flame tail); `fire_1.png` ... `fire_11.png` are the
remaining animation frames.

## SR16 drum samples

Project: **SR16-drum-samples-free-pack** - https://github.com/avarasp/SR16-drum-samples-free-pack
License: MIT (see `SR16-drum-samples-LICENSE.txt`).

Copyright (c) 2026 Alonso Varas

The five one-shot drum samples used by the pattern test room (`Kick.wav`,
`Snare.wav`, `ClosedHat.wav`, `OpenHat.wav`, `Claps.wav`) were copied from
`free-pack/` and renamed to `Assets/Sfx/Drums/kick.wav`, `snare.wav`, `hat.wav`,
`openhat.wav` and `clap.wav`.
