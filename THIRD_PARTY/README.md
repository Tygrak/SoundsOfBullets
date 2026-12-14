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
