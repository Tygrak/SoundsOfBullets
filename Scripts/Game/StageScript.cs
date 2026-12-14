using System;
using System.Collections.Generic;
using Godot;
using SoundOfBullets.Core;

namespace SoundOfBullets.Game;

/// <summary>
/// Choreographs the stage: waves of enemies, then a boss, then the next, harder
/// loop. Everything is timed in frames (60 per second), like Taisei's stage
/// scripts.
/// </summary>
public sealed class StageScript
{
    private readonly GameRoot _game;
    private readonly List<(int Frame, long Seq, Action<GameRoot> Action)> _events = new();
    private readonly RandomNumberGenerator _rng = new();

    private long _seq;
    private int _loop;
    private double _speedScale = 1.0;

    public StageScript(GameRoot game)
    {
        _game = game;
        _rng.Seed = 0xC0FFEE;
        ScheduleLoop(120);
    }

    private void Schedule(int delay, Action<GameRoot> action)
    {
        _events.Add((_game.Frame + delay, _seq++, action));
        _events.Sort((a, b) => a.Frame != b.Frame ? a.Frame.CompareTo(b.Frame) : a.Seq.CompareTo(b.Seq));
    }

    public void Update()
    {
        while (_events.Count > 0 && _events[0].Frame <= _game.Frame)
        {
            Action<GameRoot> action = _events[0].Action;
            _events.RemoveAt(0);
            action(_game);
        }
    }

    /// <summary>Called by <see cref="GameRoot"/> when the boss dies.</summary>
    public void OnBossDefeated()
    {
        _loop++;
        _speedScale = Math.Min(1.6, 1.0 + _loop * 0.12);
        Schedule(180, _ => { });
        ScheduleLoop(180);
    }

    private void ScheduleLoop(int startDelay)
    {
        int t = startDelay;

        Schedule(t, g => g.ShowBanner($"WAVE {_loop + 1}", Palette.Teal));
        t += 60;

        Schedule(t, WaveStreamFairies);
        t += 300;

        Schedule(t, WaveAimedFairies);
        t += 320;

        Schedule(t, WaveSpiralTank);
        t += 380;

        Schedule(t, WaveCurvedFairies);
        t += 340;

        Schedule(t, WaveHomingBats);
        t += 360;

        Schedule(t, SpawnBoss);
    }

    // ---------------------------------------------------------------------
    // Waves
    // ---------------------------------------------------------------------

    /// <summary>Fast divers that brake, fire one aimed fan and dive off the bottom.</summary>
    private void WaveStreamFairies(GameRoot g)
    {
        for (int i = 0; i < 5; i++)
        {
            int index = i;

            Schedule(90 + i * 20, gg =>
            {
                Cx start = new(70 + index * 85, -40);
                var move = MoveParams.AsymptoticSimple(new Cx(0, 2.4), 2.5);

                gg.Enemies.Spawn(start, move, 45, 24, EnemyStyle.FairyBlue, (e, age) =>
                {
                    if (age == 80)
                    {
                        Patterns.Fan(gg.Bullets, e.Pos, gg.Player.Pos, 3, 0.55, 1.7 * _speedScale, Palette.Red, BulletProto.Rice);
                    }

                    if (age == 170)
                    {
                        e.Move = MoveParams.Accelerated(new Cx(0, 0.6), new Cx(0, 0.035));
                    }
                });
            });
        }
    }

    /// <summary>Two lines of fairies that fire aimed five-way fans from the sides.</summary>
    private void WaveAimedFairies(GameRoot g)
    {
        for (int side = 0; side < 2; side++)
        {
            int s = side;

            Schedule(40 + side * 60, gg =>
            {
                Cx start = new(s == 0 ? 60 : 420, -30);
                Cx stop = new(s == 0 ? 110 : 370, 150);

                var move = MoveParams.FromTowards(start, stop, new Cx(0.02, 0.02));

                gg.Enemies.Spawn(start, move, 160, 26, EnemyStyle.FairyRed, (e, age) =>
                {
                    if (age > 60 && age % 50 == 0)
                    {
                        Patterns.Fan(gg.Bullets, e.Pos, gg.Player.Pos, 5, 0.8, 2.1 * _speedScale, Palette.Pink, BulletProto.Bullet);
                    }

                    if (age == 260)
                    {
                        e.Move = MoveParams.Linear(new Cx(s == 0 ? -1.2 : 1.2, -1.6));
                    }
                });
            });
        }
    }

    /// <summary>A tanky enemy in the centre spinning a two-armed spiral.</summary>
    private void WaveSpiralTank(GameRoot g)
    {
        Schedule(30, gg =>
        {
            var start = new Cx(240, -40);
            var move = MoveParams.FromTowards(start, new Cx(240, 130), new Cx(0.015, 0.015));

            gg.Enemies.Spawn(start, move, 900, 34, EnemyStyle.BigFairy, (e, age) =>
            {
                if (age > 70 && age < 500 && age % 4 == 0)
                {
                    double phase = age * 0.09;
                    Patterns.Spiral(gg.Bullets, e.Pos, phase, 2.0 * _speedScale, Palette.Orange, BulletProto.Ball);
                    Patterns.Spiral(gg.Bullets, e.Pos, phase + Math.PI, 2.0 * _speedScale, Palette.Yellow, BulletProto.Ball);
                }

                if (age == 520)
                {
                    Patterns.Ring(gg.Bullets, e.Pos, 16, 1.6, Palette.Amber, _rng.Randf());
                    e.Move = MoveParams.Accelerated(new Cx(0, -0.5), new Cx(0, -0.02));
                }
            });
        });
    }

    /// <summary>Corner fairies firing fans of curving crystal bullets (velocity rotation rule).</summary>
    private void WaveCurvedFairies(GameRoot g)
    {
        for (int i = 0; i < 2; i++)
        {
            int side = i;

            Schedule(60 + i * 50, gg =>
            {
                var start = new Cx(side == 0 ? 90 : 390, -30);

                gg.Enemies.Spawn(start, MoveParams.AsymptoticSimple(new Cx(0, 1.5), 1.5), 220, 28, EnemyStyle.FairyBlue, (e, age) =>
                {
                    if (age > 50 && age % 70 == 0)
                    {
                        double curvature = side == 0 ? 0.022 : -0.022;
                        double baseAngle = (gg.Player.Pos - e.Pos).Arg;

                        Patterns.CurvedFan(gg.Bullets, e.Pos, 7, 1.1, 2.2 * _speedScale,
                            curvature, baseAngle, Palette.Blue, BulletProto.Crystal);
                    }
                });
            });
        }
    }

    /// <summary>Slow homing fleas that turn towards the player for a second.</summary>
    private void WaveHomingBats(GameRoot g)
    {
        for (int i = 0; i < 3; i++)
        {
            int index = i;

            Schedule(50 + i * 45, gg =>
            {
                var start = new Cx(150 + index * 90, -25);
                var move = MoveParams.FromTowards(start, new Cx(start.X, 110), new Cx(0.01, 0.01));

                gg.Enemies.Spawn(start, move, 130, 26, EnemyStyle.FairyRed, (e, age) =>
                {
                    if (age == 70 || age == 100)
                    {
                        Patterns.Homing(gg.Bullets, e.Pos, gg.PlayerTarget, 5, 1.4,
                            1.7 * _speedScale, 0.05, 120, Palette.Crimson, BulletProto.Flea);
                    }
                });
            });
        }
    }

    // ---------------------------------------------------------------------
    // Boss
    // ---------------------------------------------------------------------

    private void SpawnBoss(GameRoot g)
    {
        g.ShowBanner("BOSS", Palette.Crimson);

        var start = new Cx(240, -60);
        var move = MoveParams.FromTowards(start, new Cx(240, 130), new Cx(0.012, 0.012));

        Enemy? boss = g.Enemies.Spawn(start, move, 5200 * (1.0 + _loop * 0.5), 44,
            EnemyStyle.HugeFairy, BossBehaviour, isBoss: true, name: "Great Fairy");

        g.BossName = boss?.Name ?? "BOSS";
    }

    private void BossBehaviour(Enemy boss, int age)
    {
        GameRoot g = _game;

        // Slow wobble around the anchor point.
        Cx anchor = new(240 + 90 * Math.Sin(age * 0.006), 130 + 20 * Math.Sin(age * 0.014));
        boss.Move = MoveParams.FromTowards(boss.Pos, anchor, new Cx(0.02, 0.02));

        switch (age / 300 % 3)
        {
            case 0:
                // Ring + aimed fan, 60 frames apart.
                if (age > 60 && age % 60 == 0)
                {
                    Patterns.Ring(g.Bullets, boss.Pos, 12, 1.7 * _speedScale, Palette.Violet,
                        age * 0.11, BulletProto.Ball);
                }

                if (age > 30 && age % 90 == 30)
                {
                    Patterns.Fan(g.Bullets, boss.Pos, g.Player.Pos, 5, 0.5, 2.6 * _speedScale,
                        Palette.Pink, BulletProto.Rice);
                }

                break;

            case 1:
                // Four-arm spiral with curving leaves.
                if (age % 6 == 0)
                {
                    for (int arm = 0; arm < 4; arm++)
                    {
                        double angle = age * 0.05 + arm * Math.PI * 0.5;
                        Patterns.Spiral(g.Bullets, boss.Pos, angle, 2.2 * _speedScale,
                            arm % 2 == 0 ? Palette.Blue : Palette.Teal, BulletProto.Diamond);
                    }
                }

                if (age % 150 == 0)
                {
                    Patterns.CurvedFan(g.Bullets, boss.Pos, 9, 1.6, 1.9 * _speedScale,
                        0.018, Math.PI * 0.5 + 0.4, Palette.Green, BulletProto.Crystal);
                    Patterns.CurvedFan(g.Bullets, boss.Pos, 9, 1.6, 1.9 * _speedScale,
                        -0.018, Math.PI * 0.5 - 0.4, Palette.Green, BulletProto.Crystal);
                }

                break;

            default:
                // Homing volleys and accelerating rays.
                if (age % 100 == 0)
                {
                    Patterns.Homing(g.Bullets, boss.Pos, g.PlayerTarget, 6, 1.8,
                    1.9 * _speedScale, 0.045, 140, Palette.Crimson, BulletProto.Flea);
                }

                if (age % 130 == 65)
                {
                    Patterns.AcceleratingRays(g.Bullets, boss.Pos, 10, 0.6, 0.035,
                        Palette.Orange, age * 0.07, BulletProto.Wave);
                }

                break;
        }
    }
}
