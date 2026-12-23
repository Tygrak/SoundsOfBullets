using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using SoundOfBullets.Charts;
using SoundOfBullets.Core;

namespace SoundOfBullets.Game;

/// <summary>
/// Owns every projectile in the playfield and reproduces Taisei's projectile
/// pipeline: movement, automatic rotation, swept collision against the player,
/// grazing, and off-screen culling (see <c>src/projectile.c</c>).
///
/// <para><b>Rendering.</b> Bullets are <i>not</i> scene nodes. All projectiles that
/// share a (sprite, colour) pair are drawn by one <see cref="MultiMeshInstance2D"/>,
/// whose instance buffer is rewritten every frame. A MultiMesh uploads a single
/// buffer per batch, so the draw cost is one call per batch and thousands of
/// bullets stay cheap — where one <see cref="Sprite2D"/> per bullet would mean
/// thousands of nodes, thousands of transform updates and thousands of draw
/// items.</para>
///
/// <para>The instance colour carries the spawn fade-in (Taisei's
/// <c>proj_spawn_effect_factor</c>), which the bullet shader multiplies into alpha
/// through <c>COLOR</c>.</para>
/// </summary>
public partial class BulletField : Node2D
{
    /// <summary>
    /// Instance layout: 8 floats of 2D transform + 4 floats of color + 4 floats of
    /// custom data (animation frame in .x). Custom data is enabled on every batch so
    /// animated bullets can stay in their batch while their shader swaps atlas frames.
    /// </summary>
    private const int Stride = 16;

    /// <summary>Player shots are drawn at 30% opacity (70% transparent) so enemy fire stays readable.</summary>
    private const float PlayerShotAlpha = 0.30f;

    /// <summary>How far outside the playfield a bullet can still be drawn.</summary>
    private const float BoundingMargin = 512f;

    private static readonly int MaxBullets = ReadMaxBullets();

    private readonly List<Bullet> _bullets = new(4096);
    private readonly Stack<Bullet> _bulletPool = new();

    private readonly Dictionary<long, int> _batchLookup = new(64);
    private readonly List<Batch> _batches = new(32);
    private readonly List<(Cx Center, double Radius)> _pendingClears = new(2);
    private readonly List<(int Batch, int Slot)> _warmupSlots = new(32);
    private readonly Stack<BulletMotionState> _motionStatePool = new();
    private static readonly BulletMotion EmptyMotion = new();
    private bool _warmupActive;

    /// <summary>
    /// True while <see cref="Update"/> walks the bullet list. Clearing the field
    /// from inside that walk (a hit, an enemy death) would mutate the list under
    /// the loop, so requests are queued and applied once the walk is finished.
    /// </summary>
    private bool _iterating;

    /// <summary>Frame counter, the same virtual clock Taisei's stage uses.</summary>
    public int Frame { get; set; }

    public int ActiveCount => _bullets.Count;

    /// <summary>Live bullet list for debug overlays (read-only; do not mutate).</summary>
    public IReadOnlyList<Bullet> DebugBullets => _bullets;

    /// <summary>Wall time spent in the last <see cref="Update"/> call, in milliseconds.</summary>
    public double LastUpdateMs { get; private set; }

    /// <summary>
    /// Raised when a player bullet damages an enemy, with the damage actually
    /// applied (clamped to the enemy's remaining HP). This is what the score is
    /// based on.
    /// </summary>
    public Action<Enemy, double>? OnEnemyDamaged;

    /// <summary>Number of MultiMesh draw batches in use (one per sprite/colour pair).</summary>
    public int BatchCount => _batches.Count;

    /// <summary>Instances written in the last frame (should equal <see cref="ActiveCount"/>).</summary>
    public int WrittenInstances
    {
        get
        {
            int total = 0;
            for (int i = 0; i < _batches.Count; i++)
            {
                total += _batches[i].Cursor;
            }

            return total;
        }
    }

    /// <summary>Diagnostic: where the live bullets are and how many are on screen.</summary>
    public string Diagnose()
    {
        int inside = 0;
        double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;

        for (int i = 0; i < _bullets.Count; i++)
        {
            Bullet b = _bullets[i];
            minX = Math.Min(minX, b.Pos.X);
            maxX = Math.Max(maxX, b.Pos.X);
            minY = Math.Min(minY, b.Pos.Y);
            maxY = Math.Max(maxY, b.Pos.Y);

            if (InViewport(b))
            {
                inside++;
            }
        }

        // Sample the first few instance transforms so they can be compared against
        // the bullet positions the game simulates.
        var sample = new List<string>(6);

        for (int bi = 0; bi < _batches.Count && sample.Count == 0; bi++)
        {
            Batch batch = _batches[bi];

            if (batch.Cursor == 0)
            {
                continue;
            }

            for (int i = 0; i < Math.Min(5, batch.Cursor); i++)
            {
                Transform2D t = batch.Mesh.GetInstanceTransform2D(i);
                sample.Add($"({t.Origin.X:0},{t.Origin.Y:0})s{t.X.Length():0.0}");
            }
        }

        return $"inside={inside} x=[{minX:0}..{maxX:0}] y=[{minY:0}..{maxY:0}] sample=[{string.Join(" ", sample)}] batches={BatchDump()}";
    }

    /// <summary>Diagnostic: "<c>cursor/capacity</c>" for every batch.</summary>
    public string BatchDump()    {
        var parts = new List<string>(_batches.Count);
        for (int i = 0; i < _batches.Count; i++)
        {
            Batch b = _batches[i];
            parts.Add($"{b.Cursor}/{b.Capacity}/vis{b.Mesh.VisibleInstanceCount}");
        }

        return string.Join(" ", parts);
    }

    private sealed class Batch
    {
        public MultiMeshInstance2D Node = null!;
        public MultiMesh Mesh = null!;
        public float[] Buffer = Array.Empty<float>();
        public bool[] SlotLive = Array.Empty<bool>();
        public readonly Stack<int> FreeSlots = new();
        public int Capacity;
        public int Cursor;
        public int HighWater;
        public int LastVisible = -1;
    }

    private static int ReadMaxBullets()
    {
        string env = OS.GetEnvironment("SOB_MAXBULLETS");
        return int.TryParse(env, out int value) && value > 0 ? value : 20000;
    }

    public override void _Ready()
    {
        ZIndex = 5;
    }

    /// <summary>
    /// Creates and draws one warmup instance for every bullet batch the chart can
    /// actually spawn (plus player shots) while the opaque loading overlay is still
    /// up. This compiles each batch's shader pipeline, builds animated atlases and
    /// uploads textures during loading instead of hitching the first time a sprite or
    /// colour fires mid-song. The real batches are kept; only the warmup slots are
    /// released once the loading screen closes.
    /// </summary>
    public void PrewarmVisuals(Chart? chart)
    {
        if (_warmupActive)
        {
            return;
        }

        _warmupActive = true;

        var pairs = new List<(BulletProto Proto, Color Color)>();
        var seen = new HashSet<long>();

        void AddPair(BulletProto proto, Color color)
        {
            long key = BatchKey(proto, color);

            if (seen.Add(key))
            {
                pairs.Add((proto, color));
            }
        }

        if (chart != null)
        {
            foreach (ChartNote note in chart.Notes)
            {
                BulletProto proto = BulletProto.ByName(note.Proto);
                AddPair(proto, note.ColorValue);

                if (note.Kind == NoteKind.Splitter)
                {
                    BulletProto pieceProto = note.SplitSprite.Length > 0
                        ? BulletProto.ByName(note.SplitSprite)
                        : proto;
                    Color pieceColor = note.HasSplitColor ? note.SplitColorValue : note.ColorValue;
                    AddPair(pieceProto, pieceColor);
                }
            }
        }

        // Player shots are spawned from code rather than chart notes.
        AddPair(BulletProto.Ofuda, Palette.White);
        AddPair(BulletProto.Ofuda, Palette.Amber);
        AddPair(BulletProto.Needle, Palette.White);

        if (pairs.Count == 0)
        {
            // No notes yet (e.g. classic mode): warm every prototype with white.
            foreach (BulletProto proto in BulletProto.EnemyBullets)
            {
                AddPair(proto, Colors.White);
            }
        }

        float x = 28f;
        float y = 28f;

        foreach ((BulletProto proto, Color color) in pairs)
        {
            int batchIndex = BatchFor(proto, color);
            Batch batch = _batches[batchIndex];
            int slot = AllocateSlot(batch);
            int o = slot * Stride;
            float[] buf = batch.Buffer;
            float scale = (float)(proto.PixelSize.X * proto.DrawScale);

            buf[o + 0] = scale;
            buf[o + 1] = 0f;
            buf[o + 3] = x;
            buf[o + 4] = 0f;
            buf[o + 5] = -scale;
            buf[o + 7] = y;
            buf[o + 8] = 1f;
            buf[o + 9] = 1f;
            buf[o + 10] = 1f;
            buf[o + 11] = 1f;

            batch.Mesh.Buffer = buf;
            batch.Mesh.VisibleInstanceCount = batch.HighWater;
            batch.LastVisible = batch.HighWater;
            _warmupSlots.Add((batchIndex, slot));

            x += 36f;

            if (x > Constants.ViewportW - 28f)
            {
                x = 28f;
                y += 36f;
            }
        }
    }

    /// <summary>Releases the warmup slots and hides the batches until gameplay fills them.</summary>
    public void ClearPrewarmVisuals()
    {
        if (_warmupSlots.Count == 0)
        {
            _warmupActive = false;
            return;
        }

        foreach ((int batchIndex, int slot) in _warmupSlots)
        {
            if (batchIndex < 0 || batchIndex >= _batches.Count)
            {
                continue;
            }

            Batch batch = _batches[batchIndex];
            FreeSlot(batch, slot);
            batch.Cursor = 0;
            batch.Mesh.VisibleInstanceCount = 0;
            batch.LastVisible = 0;
        }

        _warmupSlots.Clear();
        _warmupActive = false;
    }

    // ---------------------------------------------------------------------
    // Spawning
    // ---------------------------------------------------------------------

    /// <summary>
    /// Removes the one-frame quantisation of note spawning. Bullets are created once
    /// per physics tick for every note that came due since the previous tick; a
    /// pattern sleeping 0.03 s (1.8 frames) would therefore alternate 2- and 1-frame
    /// gaps, making spirals look kinked even though the note times are exact.
    ///
    /// <paramref name="ageFrames"/> is how far into the current frame (in 60 fps
    /// gameplay frames) the note was actually due. This rewinds the fresh bullet by
    /// the leftover fraction so that after this tick's regular Update it sits where
    /// the continuous-time trajectory would have put it. Linear and asymptotic
    /// (ring/fan burst) movement are handled exactly; other movement falls back to a
    /// first-order velocity shift.
    /// </summary>
    public static void AdjustSpawnTime(Bullet? bullet, double ageFrames)
    {
        if (bullet == null)
        {
            return;
        }

        // The tick's BulletField.Update advances by Sim.TickScale legacy frames, so
        // put the bullet at fractional age (ageFrames - TickScale) first. The closed
        // forms below use legacy 60 Hz frame units, matching MoveParams.Update.
        double t = ageFrames - Sim.TickScale;
        MoveParams move = bullet.Move;
        Cx pos = bullet.Pos;

        if (move.Attraction.IsZero && Math.Abs(move.Retention.Y) < 1e-12)
        {
            double r = move.Retention.X;

            if (r > 1e-6 && r < 1.0 - 1e-9)
            {
                // v* = Acceleration / (1 - r); v(t) = v* + r^t (v0 - v*)
                // pos(t) = P0 + t v* + (1 - r^t)/(1 - r) (v0 - v*)
                Cx vStar = move.Acceleration / (1.0 - r);
                Cx dv = move.Velocity - vStar;
                double rt = Math.Pow(r, t);
                bullet.Move.Velocity = vStar + dv * rt;
                pos = bullet.Pos + vStar * t + dv * ((1.0 - rt) / (1.0 - r));
            }
            else if (Math.Abs(r - 1.0) < 1e-9 && move.Acceleration.IsZero)
            {
                // Constant velocity.
                pos = bullet.Pos + move.Velocity * t;
            }
            else
            {
                pos = bullet.Pos + move.Velocity * t;
            }
        }
        else
        {
            pos = bullet.Pos + move.Velocity * t;
        }

        bullet.Pos = pos;
        bullet.PrevPos = pos;
    }

    /// <summary>Taisei's <c>PROJECTILE(...)</c> constructor.</summary>
    public Bullet? Spawn(
        BulletProto proto,
        Cx pos,
        MoveParams move,
        Color color,
        double angleDelta = 0.0,
        BulletFlags flags = BulletFlags.None,
        double timeout = 0.0,
        double damage = 0.0,
        double scale = 1.0,
        BulletKind kind = BulletKind.Enemy)
    {
        if (_bullets.Count >= MaxBullets)
        {
            return null;
        }

        Bullet b = _bulletPool.Count > 0 ? _bulletPool.Pop() : new Bullet();

        b.Proto = proto;
        b.Kind = kind;
        b.Flags = flags;
        b.Pos = pos;
        b.PrevPos = pos;
        b.Size = proto.Size;
        b.CollisionSize = proto.CollisionSize;
        b.Move = move;
        b.Angle = 0.0;
        b.AngleDelta = angleDelta;
        b.Scale = scale;
        b.Damage = damage;
        b.Timeout = timeout;
        b.Color = color;
        b.BirthTime = Frame;
        b.GrazeCounter = 0;
        b.GrazeCooldown = 0;
        b.GrazeResetTimer = 0;
        b.Alive = true;
        b.Rule = null;
        b.MotionRule = null;
        b.MotionState = null;
        b.HomingSpeed = 0.0;
        b.HomingTarget = null;
        b.HomingTurnRate = 0.0;
        b.HomingFrames = 0;
        b.AnimationFrame = 0;
        b.Batch = BatchFor(proto, color);
        b.BatchSlot = AllocateSlot(_batches[b.Batch]);
        b.CacheSpawnValues(proto);

        // Taisei: p->angle = carg(p->move.velocity) + p->angle_delta;
        if ((flags & (BulletFlags.ManualAngle | BulletFlags.NoMove)) == 0)
        {
            b.Angle = move.Velocity.Arg + angleDelta;

            // A projectile whose velocity can only scale along its current direction
            // (linear or radial asymptotic bursts) keeps a constant heading, so its
            // sprite rotation is baked once instead of running atan2/sin/cos for it
            // every frame. This covers the common Ring/Fan bullets as well as streams.
            bool fixedHeading = move.Attraction.IsZero
                                && move.Retention.Y == 0.0
                                && (move.Acceleration.IsZero
                                    || move.Velocity.IsZero
                                    || Math.Abs(Cx.Cross(move.Velocity, move.Acceleration))
                                        <= 1e-12 * Math.Max(1.0, move.Velocity.Abs2 * move.Acceleration.Abs));

            if (fixedHeading)
            {
                b.CacheStaticAngle();
            }
        }

        _bullets.Add(b);
        return b;
    }

    /// <summary>Convenience wrapper for an aimed straight shot.</summary>
    public Bullet? SpawnAimed(BulletProto proto, Cx pos, Cx target, double speed, Color color,
        double angleDelta = 0.0, BulletFlags flags = BulletFlags.None, double scale = 1.0, double damage = 0.0)
    {
        double angle = (target - pos).Arg + angleDelta;
        return Spawn(proto, pos, MoveParams.Linear(Cx.FromPolar(speed, angle)), color,
            flags: flags, scale: scale, damage: damage);
    }

    private static long BatchKey(BulletProto proto, Color color)
    {
        // Colour is packed into 32 bits of RGBA8; the proto id makes up the rest.
        // Animated frames stay in this one batch (the frame is per-instance data).
        uint rgba = ((uint)(byte)(color.R * 255f) << 24)
                    | ((uint)(byte)(color.G * 255f) << 16)
                    | ((uint)(byte)(color.B * 255f) << 8)
                    | (byte)(color.A * 255f);

        return ((long)proto.Id << 32) | rgba;
    }

    private int BatchFor(BulletProto proto, Color color)
    {
        long key = BatchKey(proto, color);

        if (_batchLookup.TryGetValue(key, out int index))
        {
            return index;
        }

        var mesh = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform2D,
            UseColors = true,
            UseCustomData = true,
            Mesh = new QuadMesh(),
            InstanceCount = 0,
            VisibleInstanceCount = 0,
        };

        var node = new MultiMeshInstance2D
        {
            Multimesh = mesh,
            Texture = proto.BatchTexture,
            Material = proto.UsesBulletShader ? proto.MaterialFor(color) : null,
        };

        AddChild(node);

        // Bullets move far outside the batch's default bounds every frame, and a
        // MultiMesh's automatic bounds are computed from instance data Godot only
        // sees at upload time. Without a generous custom AABB *and* canvas rect the
        // whole batch gets culled for a frame now and then, which reads as bullets
        // flickering out. Both are set once here and never shrink.
        var bounds = new Aabb(new Vector3(-BoundingMargin, -BoundingMargin, -16f),
            new Vector3((float)Constants.ViewportW + BoundingMargin * 2.0f,
                (float)Constants.ViewportH + BoundingMargin * 2.0f, 32f));

        mesh.CustomAabb = bounds;
        RenderingServer.CanvasItemSetCustomRect(node.GetCanvasItem(), true,
            new Rect2(-BoundingMargin, -BoundingMargin,
                (float)Constants.ViewportW + BoundingMargin * 2.0f,
                (float)Constants.ViewportH + BoundingMargin * 2.0f));

        var batch = new Batch { Node = node, Mesh = mesh };
        _batches.Add(batch);
        index = _batches.Count - 1;
        _batchLookup[key] = index;
        return index;
    }

    /// <summary>Grows a batch buffer so it can hold at least <paramref name="needed"/> instances.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void EnsureCapacity(Batch batch, int needed)
    {
        if (batch.Capacity >= needed)
        {
            return;
        }

        int capacity = Math.Max(needed, Math.Max(64, batch.Capacity * 2));

        // Array.Resize keeps the instances already written this frame; a fresh array
        // would drop them and they would pop in a frame later.
        Array.Resize(ref batch.Buffer, capacity * Stride);
        Array.Resize(ref batch.SlotLive, capacity);

        batch.Capacity = capacity;
        batch.Mesh.InstanceCount = capacity;
    }

    /// <summary>
    /// Reserves a persistent instance index for a bullet. Existing bullets keep their
    /// slots, so removing or adding others never changes their relative draw order.
    /// </summary>
    private static int AllocateSlot(Batch batch)
    {
        int slot = batch.FreeSlots.Count > 0 ? batch.FreeSlots.Pop() : batch.HighWater;
        EnsureCapacity(batch, slot + 1);
        batch.SlotLive[slot] = true;

        if (slot >= batch.HighWater)
        {
            batch.HighWater = slot + 1;
        }

        return slot;
    }

    /// <summary>
    /// Releases a slot and zeroes its transform/colour so it contributes no pixels
    /// while it sits between active instances.
    /// </summary>
    private static void FreeSlot(Batch batch, int slot)
    {
        if (slot < 0 || slot >= batch.Capacity)
        {
            return;
        }

        Array.Clear(batch.Buffer, slot * Stride, Stride);
        batch.SlotLive[slot] = false;
        batch.FreeSlots.Push(slot);

        while (batch.HighWater > 0 && !batch.SlotLive[batch.HighWater - 1])
        {
            batch.HighWater--;
        }
    }

    // ---------------------------------------------------------------------
    // Simulation
    // ---------------------------------------------------------------------

    private int _lastLogicFrame = int.MinValue;

    /// <summary>Forgets the last legacy frame so the next Update runs rule/timeout logic.</summary>
    public void ResetLogicClock() => _lastLogicFrame = int.MinValue;

    /// <summary>
    /// Advances every projectile by one physics tick, then resolves collisions, culls and
    /// writes the render batches. Call once per physics tick, after the player has
    /// moved. Pass <paramref name="collidePlayer"/> false to fly the patterns
    /// without touching the player (the chart editor's preview).
    /// </summary>
    public void Update(PlayerController player, IReadOnlyList<Enemy> enemies,
        Action<double, Cx, Color> onGraze, bool collidePlayer = true)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();

        // Physics runs at 120 Hz, but bullet rules, timeouts, graze cooldowns and the
        // BirthTime clock are authored in legacy 60 Hz frames. Run those once per
        // legacy frame (the first of each tick pair), while movement and collision
        // run on every physics tick.
        bool logicTick = Frame != _lastLogicFrame;

        if (logicTick)
        {
            _lastLogicFrame = Frame;
        }

        Cx playerPos = player.Pos;
        Cx playerPrev = player.Pos - player.Velocity;
        bool playerVulnerable = collidePlayer && player.IsAlive && player.IsVulnerable;

        for (int i = 0; i < _batches.Count; i++)
        {
            _batches[i].Cursor = 0;
        }

        int i2 = 0;

        // The list can only shrink here through our own swap-remove, because any
        // clear requested during the walk is deferred (see ClearEnemyBullets).
        _iterating = true;

        while (i2 < _bullets.Count)
        {
            Bullet b = _bullets[i2];
            int t = Frame - b.BirthTime;
            bool remove = false;

            if (logicTick && b.Timeout > 0 && t >= b.Timeout)
            {
                remove = true;
            }
            else
            {
                if (logicTick)
                {
                    b.Rule?.Invoke(b, t);
                }

                // Controlled motion runs on every 120 Hz physics tick so timed speed
                // changes and curves are smooth.
                b.MotionRule?.Invoke(b, Sim.TickScale / 60.0);

                if ((b.Flags & BulletFlags.NoMove) == 0)
                {
                    b.Move.Update(ref b.Pos);
                }

                if ((b.Flags & BulletFlags.ManualAngle) != 0)
                {
                    b.Angle += b.AngleDelta;
                }
                else if (!b.StaticAngle)
                {
                    Cx delta = b.Pos - b.PrevPos;
                    if (!delta.IsZero)
                    {
                        b.Angle = delta.Arg + b.AngleDelta;
                    }
                }

                if ((b.Flags & BulletFlags.NoCollision) == 0)
                {
                    if (b.Kind == BulletKind.Player)
                    {
                        // Player shots are tested against every enemy; the distance
                        // reject below is about the *player* and does not apply.
                        remove = ResolveEnemyCollision(b, enemies);
                    }
                    else if (b.Kind == BulletKind.Enemy && playerVulnerable && b.CollisionReach > 0)
                    {
                        // Cheap reject: nothing but the swept segment can reach the
                        // player, so bullets far away skip the ellipse math entirely.
                        // Scaled bullets (grower) reach further and stay alive until
                        // their full grown sprite is off-screen.
                        double dx = playerPos.X - b.Pos.X;
                        double dy = playerPos.Y - b.Pos.Y;
                        double reach = b.CollisionReach * Math.Max(1.0, b.Scale);

                        if (dx * dx + dy * dy <= reach * reach)
                        {
                            remove = ResolvePlayerCollision(b, player, playerPos, playerPrev, onGraze);
                        }
                    }
                }
            }

            if (!remove && (b.Flags & BulletFlags.NoAutoRemove) == 0 && !InViewport(b))
            {
                remove = true;
            }

            if (logicTick && b.GrazeCounter > 0 && b.GrazeResetTimer - Frame <= -90)
            {
                b.GrazeCounter--;
                b.GrazeResetTimer = Frame;
            }

            b.PrevPos = b.Pos;

            if (remove)
            {
                Release(b);

                // Swap-remove: order does not matter, and this avoids the O(n)
                // shift that List.RemoveAt would cost for every dead bullet.
                int last = _bullets.Count - 1;
                _bullets[i2] = _bullets[last];
                _bullets.RemoveAt(last);
                continue;
            }

            if (b.Proto.FrameCount > 1)
            {
                int frame = (int)Math.Floor(t * b.Proto.FrameRate / 60.0) % b.Proto.FrameCount;

                if (frame < 0)
                {
                    frame += b.Proto.FrameCount;
                }

                if (frame != b.AnimationFrame)
                {
                    // Frame changes only alter per-instance shader data; the bullet
                    // stays in the same batch + slot so overlapping bullets keep their
                    // draw order and animated sprites never flicker.
                    b.AnimationFrame = frame;
                }
            }

            WriteInstance(b, t);
            i2++;
        }

        _iterating = false;

        if (_pendingClears.Count > 0)
        {
            foreach ((Cx centre, double radius) in _pendingClears)
            {
                ClearEnemyBulletsNow(centre, radius);
            }

            _pendingClears.Clear();
        }

        for (int bi = 0; bi < _batches.Count; bi++)
        {
            Batch batch = _batches[bi];

            if (batch.Cursor == 0)
            {
                // Nothing in this batch this frame: hide it once and skip the upload.
                if (batch.LastVisible != 0)
                {
                    batch.Mesh.VisibleInstanceCount = 0;
                    batch.LastVisible = 0;
                }

                continue;
            }

            if (batch.Capacity > 0)
            {
                if (batch.LastVisible != batch.HighWater)
                {
                    batch.Mesh.VisibleInstanceCount = batch.HighWater;
                }

                batch.LastVisible = batch.HighWater;
                batch.Mesh.Buffer = batch.Buffer;
            }
        }

        LastUpdateMs = (System.Diagnostics.Stopwatch.GetTimestamp() - started)
                       * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
    }

    /// <summary>Writes one instance (2D transform + colour) into its batch buffer.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void WriteInstance(Bullet b, int t)
    {
        Batch batch = _batches[b.Batch];
        int slot = b.BatchSlot;

        if (slot < 0 || slot >= batch.Capacity)
        {
            return;
        }

        int o = slot * Stride;
        float[] buf = batch.Buffer;

        float scale = b.BaseScale * (float)b.Scale;
        float cos;
        float sin;

        if (b.StaticAngle)
        {
            cos = b.CosRot * scale;
            sin = b.SinRot * scale;
        }
        else
        {
            float rotation = (float)(b.Angle + Math.PI / 2.0);
            cos = MathF.Cos(rotation) * scale;
            sin = MathF.Sin(rotation) * scale;
        }

        // Godot stores a 2D instance transform as a row-major 2x4 matrix:
        //   [0] x.x  [1] y.x  [2] 0  [3] origin.x
        //   [4] x.y  [5] y.y  [6] 0  [7] origin.y
        // A QuadMesh's V axis points up in image space, so mirror the local Y axis
        // (y axis = (sin, -cos)) to make the texture render upright for rotation 0.
        buf[o + 0] = cos;
        buf[o + 1] = sin;
        buf[o + 2] = 0f;
        buf[o + 3] = (float)b.Pos.X;
        buf[o + 4] = sin;
        buf[o + 5] = -cos;
        buf[o + 6] = 0f;
        buf[o + 7] = (float)b.Pos.Y;

        // Instance colour; alpha carries the spawn fade-in and the player-shot translucency.
        buf[o + 8] = 1f;
        buf[o + 9] = 1f;
        buf[o + 10] = 1f;

        // Custom data: animation frame for the atlas shader (unused by static bullets).
        buf[o + 12] = b.AnimationFrame;
        buf[o + 13] = 0f;
        buf[o + 14] = 0f;
        buf[o + 15] = 0f;

        float baseAlpha = b.Kind == BulletKind.Player ? PlayerShotAlpha : 1f;

        if (b.FullyVisible)
        {
            buf[o + 11] = baseAlpha;
        }
        else
        {
            // Render fade uses the legacy 60 Hz frame age, so the same bullet fades over
            // the same real duration at either tick rate.
            float fade = Math.Clamp(t / (float)Constants.SpawnFadeFrames, 0.0f, 1.0f);
            buf[o + 11] = fade * baseAlpha;

            if (fade >= 1f)
            {
                b.FullyVisible = true;
            }
        }

        batch.Cursor++;
    }

    /// <summary>
    /// Taisei's swept collision. The ellipse is the projectile's collision size
    /// rotated to the sprite angle; the segment combines the player's motion and
    /// the projectile's motion, so fast bullets cannot tunnel through.
    /// </summary>
    private bool ResolvePlayerCollision(Bullet b, PlayerController player, Cx playerPos, Cx playerPrev, Action<double, Cx, Color> onGraze)
    {
        Cx segA = playerPrev - b.PrevPos;
        Cx segB = playerPos - b.Pos;
        double angle = b.Angle + Math.PI / 2.0;
        double scale = Math.Max(0.0, b.Scale);

        if (Geometry.LineSegEllipseIntersect(segA, segB, b.CollisionSize * scale, angle))
        {
            player.Hit();
            return (b.Flags & BulletFlags.Indestructible) == 0;
        }

        if ((b.Flags & BulletFlags.NoGraze) == 0 && b.GrazeCounter < 3 && Frame >= b.GrazeCooldown)
        {
            // Graze size grows as the same bullet is grazed repeatedly, so walking
            // into the same bullet is not a free score fountain. A circular bullet
            // keeps a circular graze circle, which skips the rotation math.
            double s = 420.0 / (2 * b.GrazeCounter + 1);
            Cx grazeAxes = new(Math.Sqrt(s * b.Size.X * scale), Math.Sqrt(s * b.Size.Y * scale));

            if (grazeAxes.X > 1.0 && Geometry.LineSegEllipseIntersect(segA, segB, grazeAxes, angle))
            {
                onGraze(10 + 10 * b.GrazeCounter, b.Pos, b.Color);
                b.GrazeCounter++;
                b.GrazeCooldown = Frame + 12;
                b.GrazeResetTimer = Frame;
            }
        }

        return false;
    }

    private bool ResolveEnemyCollision(Bullet b, IReadOnlyList<Enemy> enemies)
    {
        for (int i = 0; i < enemies.Count; i++)
        {
            Enemy e = enemies[i];

            if (!e.Alive || e.Invulnerable)
            {
                continue;
            }

            if ((e.Pos - b.Pos).Abs2 < e.HitRadius * e.HitRadius)
            {
                double applied = Math.Min(b.Damage, Math.Max(0.0, e.Hp));
                e.Damage(b.Damage);

                if (applied > 0.0)
                {
                    OnEnemyDamaged?.Invoke(e, applied);
                }

                return (b.Flags & BulletFlags.Indestructible) == 0;
            }
        }

        return false;
    }

    /// <summary>Taisei's <c>projectile_in_viewport()</c> with its culling margin.</summary>
    private static bool InViewport(Bullet b)
    {
        // Grown/scaled bullets need a proportionally larger margin, otherwise a
        // giant grower is culled while half of it is still visible on screen.
        double cd = b.CullMargin * Math.Max(1.0, b.Scale);
        double x = b.Pos.X;
        double y = b.Pos.Y;

        if (x + cd < 0 || y + cd < 0)
        {
            return false;
        }

        if (x - cd > Constants.ViewportW || y - cd > Constants.ViewportH)
        {
            return false;
        }

        return true;
    }

    /// <summary>Borrows a reusable motion timeline state for a controlled bullet.</summary>
    public BulletMotionState RentMotionState()
    {
        BulletMotionState state = _motionStatePool.Count > 0
            ? _motionStatePool.Pop()
            : new BulletMotionState { Program = EmptyMotion };

        state.Program = EmptyMotion;
        state.Index = 0;
        state.Elapsed = 0.0;
        state.Direction = 0.0;
        state.BaseSpeed = 0.0;
        state.SpeedFactor = 1.0;
        state.Holding = false;
        state.HoldStartClock = 0.0;
        state.GroupKey = string.Empty;
        return state;
    }

    private void Release(Bullet b)
    {
        if (b.MotionState != null)
        {
            b.MotionState.Program = EmptyMotion;
            _motionStatePool.Push(b.MotionState);
            b.MotionState = null;
        }

        if (b.Batch >= 0 && b.Batch < _batches.Count && b.BatchSlot >= 0)
        {
            FreeSlot(_batches[b.Batch], b.BatchSlot);
        }

        b.Batch = -1;
        b.BatchSlot = -1;
        b.Alive = false;
        _bulletPool.Push(b);
    }

    // ---------------------------------------------------------------------
    // Clearing
    // ---------------------------------------------------------------------

    /// <summary>
    /// Clears enemy bullets inside a circle (bomb / stage clear). A radius of 0
    /// clears the whole field.
    /// </summary>
    public int ClearEnemyBullets(Cx center, double radius)    {
        if (_iterating)
        {
            // Called from a hit or an enemy death while bullets are being stepped:
            // queue it so the projectile loop keeps a stable list.
            _pendingClears.Add((center, radius));
            return 0;
        }

        return ClearEnemyBulletsNow(center, radius);
    }

    private int ClearEnemyBulletsNow(Cx center, double radius)
    {
        int cleared = 0;

        for (int i = _bullets.Count - 1; i >= 0; i--)
        {
            Bullet b = _bullets[i];

            if (b.Kind != BulletKind.Enemy || (b.Flags & BulletFlags.NoClear) != 0)
            {
                continue;
            }

            if (radius > 0 && (b.Pos - center).Abs2 > radius * radius)
            {
                continue;
            }

            Release(b);
            int last = _bullets.Count - 1;
            _bullets[i] = _bullets[last];
            _bullets.RemoveAt(last);
            cleared++;
        }

        return cleared;
    }

    public void ClearAll()
    {
        for (int i = 0; i < _bullets.Count; i++)
        {
            Release(_bullets[i]);
        }

        _bullets.Clear();
        _pendingClears.Clear();
    }

    // ---------------------------------------------------------------------
    // Queries used by the automated dodging test (Scripts/Game/PlayerController)
    // ---------------------------------------------------------------------

    /// <summary>
    /// Minimum distance between a straight path from <paramref name="from"/> and every
    /// enemy bullet's extrapolated motion, over <paramref name="frames"/>. The bot
    /// picks the direction that keeps this largest.
    /// </summary>
    public double PathClearance(Cx from, Cx step, int frames)
    {
        double best = double.MaxValue;

        for (int f = 1; f <= frames; f++)
        {
            Cx p = from + step * f;

            foreach (Bullet b in _bullets)
            {
                if (b.Kind != BulletKind.Enemy)
                {
                    continue;
                }

                Cx q = b.Pos + b.Move.Velocity * f;
                double d = (q - p).Abs;

                if (d < best)
                {
                    best = d;
                }
            }
        }

        return best == double.MaxValue ? 999.0 : best;
    }

    // Reusable scratch buffers for the bot's batched field query. Allocated once
    // and reused at every decision so planning does not create per-frame garbage.
    private double[] _botBaseX = Array.Empty<double>();
    private double[] _botBaseY = Array.Empty<double>();
    private double[] _botVelX = Array.Empty<double>();
    private double[] _botVelY = Array.Empty<double>();
    private double[] _botExtraX = Array.Empty<double>();
    private double[] _botExtraY = Array.Empty<double>();
    private double[] _botQuadX = Array.Empty<double>();
    private double[] _botQuadY = Array.Empty<double>();
    private double[] _botRetention = Array.Empty<double>();
    private double[] _botRadius = Array.Empty<double>();
    private double[] _botExpire = Array.Empty<double>();
    private double[] _botSampleX = Array.Empty<double>();
    private double[] _botSampleY = Array.Empty<double>();
    private double[] _botSampleT = Array.Empty<double>();
    private int _botEnemyCount;
    private int _botSampleCount;

    private void EnsureBotBulletCapacity(int needed)
    {
        if (_botBaseX.Length >= needed)
        {
            return;
        }

        int capacity = Math.Max(64, needed);
        Array.Resize(ref _botBaseX, capacity);
        Array.Resize(ref _botBaseY, capacity);
        Array.Resize(ref _botVelX, capacity);
        Array.Resize(ref _botVelY, capacity);
        Array.Resize(ref _botExtraX, capacity);
        Array.Resize(ref _botExtraY, capacity);
        Array.Resize(ref _botQuadX, capacity);
        Array.Resize(ref _botQuadY, capacity);
        Array.Resize(ref _botRetention, capacity);
        Array.Resize(ref _botRadius, capacity);
        Array.Resize(ref _botExpire, capacity);
    }

    /// <summary>
    /// Snapshots enemy bullet positions at the bot's sample times once per
    /// decision. Simple moves are extrapolated with their real asymptotic /
    /// accelerated formula (burst rings slow down, accelerated rays speed up)
    /// rather than constant velocity; changing/curved bullets keep a larger
    /// margin because their future heading is uncertain. BotPathClearance can
    /// then score all candidate paths as tight numeric loops.
    /// </summary>
    public void PrepareBotField(Cx from, Cx min, Cx max, int legacyFrames, int samples,
        double margin, double playerSpeed)
    {
        _botEnemyCount = 0;
        _botSampleCount = samples;

        if (_botSampleT.Length < samples)
        {
            Array.Resize(ref _botSampleT, samples);
        }

        // Start very close to now so an imminent collision still steers the
        // choice, then space the rest evenly to the end of the lookahead.
        for (int s = 0; s < samples; s++)
        {
            double u = samples <= 1 ? 1.0 : s / (double)(samples - 1);
            _botSampleT[s] = 0.5 + (legacyFrames - 0.5) * u;
        }

        int bulletCount = _bullets.Count;
        EnsureBotBulletCapacity(bulletCount);

        double horizon = legacyFrames;
        double reachMinX = Math.Max(min.X, from.X - playerSpeed * horizon);
        double reachMaxX = Math.Min(max.X, from.X + playerSpeed * horizon);
        double reachMinY = Math.Max(min.Y, from.Y - playerSpeed * horizon);
        double reachMaxY = Math.Min(max.Y, from.Y + playerSpeed * horizon);
        double tFirst = _botSampleT[0];
        double tLast = _botSampleT[samples - 1];
        int count = 0;

        for (int i = 0; i < bulletCount; i++)
        {
            Bullet b = _bullets[i];

            if (b.Kind != BulletKind.Enemy)
            {
                continue;
            }

            double age = Frame - b.BirthTime;

            if (b.Timeout > 0.0 && age >= b.Timeout)
            {
                continue;
            }

            MoveParams move = b.Move;
            bool simple = b.Rule == null && b.MotionState == null
                          && move.Attraction.IsZero
                          && Math.Abs(move.Retention.Y) < 1e-12
                          && move.Retention.X >= 0.0;

            double velX = move.Velocity.X;
            double velY = move.Velocity.Y;
            double extraX = 0.0;
            double extraY = 0.0;
            double quadX = 0.0;
            double quadY = 0.0;
            double retention = 1.0;

            if (simple)
            {
                double rx = move.Retention.X;

                if (Math.Abs(rx - 1.0) < 1e-9)
                {
                    quadX = 0.5 * move.Acceleration.X;
                    quadY = 0.5 * move.Acceleration.Y;
                }
                else
                {
                    double inv = 1.0 - rx;
                    double vStarX = move.Acceleration.X / inv;
                    double vStarY = move.Acceleration.Y / inv;
                    velX = vStarX;
                    velY = vStarY;
                    extraX = (move.Velocity.X - vStarX) / inv;
                    extraY = (move.Velocity.Y - vStarY) / inv;
                    retention = rx;
                }
            }

            double radius = 0.5 * Math.Max(b.CollisionSize.X, b.CollisionSize.Y)
                            * Math.Max(1.0, b.Scale) + margin
                            + (simple ? 0.0 : 8.0);

            // Skip bullets whose predicted path cannot come near any position
            // the player can reach during the lookahead. Curved/scripted bullets
            // are never filtered because their linear approximation may stray.
            if (simple)
            {
                double startX = b.Pos.X + velX * tFirst + quadX * tFirst * tFirst;
                double startY = b.Pos.Y + velY * tFirst + quadY * tFirst * tFirst;
                double endX = b.Pos.X + velX * tLast + quadX * tLast * tLast;
                double endY = b.Pos.Y + velY * tLast + quadY * tLast * tLast;

                if (extraX != 0.0 || extraY != 0.0)
                {
                    double k = 1.0 - Math.Pow(retention, tFirst);
                    startX += extraX * k;
                    startY += extraY * k;
                    k = 1.0 - Math.Pow(retention, tLast);
                    endX += extraX * k;
                    endY += extraY * k;
                }

                double minX = Math.Min(startX, endX) - radius;
                double maxX = Math.Max(startX, endX) + radius;
                double minY = Math.Min(startY, endY) - radius;
                double maxY = Math.Max(startY, endY) + radius;

                if (maxX < reachMinX || minX > reachMaxX
                    || maxY < reachMinY || minY > reachMaxY)
                {
                    continue;
                }
            }

            _botBaseX[count] = b.Pos.X;
            _botBaseY[count] = b.Pos.Y;
            _botVelX[count] = velX;
            _botVelY[count] = velY;
            _botExtraX[count] = extraX;
            _botExtraY[count] = extraY;
            _botQuadX[count] = quadX;
            _botQuadY[count] = quadY;
            _botRetention[count] = retention;
            _botRadius[count] = radius;
            _botExpire[count] = b.Timeout > 0.0 ? Math.Max(0.0, b.Timeout - age) : double.MaxValue;
            count++;
        }

        _botEnemyCount = count;
        int needed = samples * count;

        if (_botSampleX.Length < needed)
        {
            int capacity = Math.Max(needed, Math.Max(256, _botSampleX.Length * 2));
            Array.Resize(ref _botSampleX, capacity);
            Array.Resize(ref _botSampleY, capacity);
        }

        for (int s = 0; s < samples; s++)
        {
            double t = _botSampleT[s];
            double t2 = t * t;
            int offset = s * count;

            for (int i = 0; i < count; i++)
            {
                if (t >= _botExpire[i])
                {
                    _botSampleX[offset + i] = 1e9;
                    _botSampleY[offset + i] = 1e9;
                    continue;
                }

                double x = _botBaseX[i] + _botVelX[i] * t + _botQuadX[i] * t2;
                double y = _botBaseY[i] + _botVelY[i] * t + _botQuadY[i] * t2;
                double extraX = _botExtraX[i];
                double extraY = _botExtraY[i];

                if (extraX != 0.0 || extraY != 0.0)
                {
                    double k = 1.0 - Math.Pow(_botRetention[i], t);
                    x += extraX * k;
                    y += extraY * k;
                }

                _botSampleX[offset + i] = x;
                _botSampleY[offset + i] = y;
            }
        }
    }

    /// <summary>
    /// Exact next-physics-tick collision preview for the bot's emergency bomb.
    /// Simulates the player's segment and each nearby bullet's swept segment
    /// against the real rotated collision ellipse, so a bomb is only spent when
    /// the next tick would genuinely connect.
    /// </summary>
    public bool BotWouldHitNextTick(Cx playerPos, Cx playerStepPerLegacyFrame,
        Cx min, Cx max)
    {
        _ = min;
        _ = max;
        const double dt = Sim.TickScale;
        Cx nextPlayer = BotArena.Clamp(playerPos + playerStepPerLegacyFrame * dt);

        for (int i = 0; i < _bullets.Count; i++)
        {
            Bullet b = _bullets[i];

            if (b.Kind != BulletKind.Enemy)
            {
                continue;
            }

            double scale = Math.Max(0.0, b.Scale);
            double maxAxis = 0.5 * Math.Max(b.CollisionSize.X, b.CollisionSize.Y) * scale;
            double dx = playerPos.X - b.Pos.X;
            double dy = playerPos.Y - b.Pos.Y;
            double reach = maxAxis + 20.0;

            if (dx * dx + dy * dy > reach * reach)
            {
                continue;
            }

            // Advance a copy of the bullet move by one physics tick.
            MoveParams nextMove = b.Move;
            Cx nextBullet = b.Pos;
            nextMove.Update(ref nextBullet);

            Cx segA = playerPos - b.Pos;
            Cx segB = nextPlayer - nextBullet;
            Cx axes = b.CollisionSize * scale;
            double angle = b.Angle + Math.PI / 2.0;

            if (Geometry.LineSegEllipseIntersect(segA, segB, axes, angle))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Minimum clearance in pixels along a candidate path sampled at the points
    /// prepared by <see cref="PrepareBotField"/>, accounting for each bullet's
    /// collision radius plus the safety margin. Clearance above
    /// <paramref name="maxClearance"/> is clamped to keep open-field scoring
    /// cheap. The path is clamped to the playfield like the player's movement.
    /// </summary>
    public double BotPathClearance(Cx from, Cx stepPerLegacyFrame, Cx min, Cx max,
        double maxClearance)
    {
        int count = _botEnemyCount;

        if (count == 0)
        {
            return maxClearance;
        }

        double worst = maxClearance;
        double stepX = stepPerLegacyFrame.X;
        double stepY = stepPerLegacyFrame.Y;

        _ = min;
        _ = max;

        for (int s = 0; s < _botSampleCount; s++)
        {
            double t = _botSampleT[s];
            BotArena.ClampPoint(from.X + stepX * t, from.Y + stepY * t, out double px, out double py);
            int offset = s * count;

            for (int i = 0; i < count; i++)
            {
                double dx = _botSampleX[offset + i] - px;
                double dy = _botSampleY[offset + i] - py;
                double radius = _botRadius[i];
                double threshold = worst + radius;

                if (threshold <= 0.0)
                {
                    continue;
                }

                double d2 = dx * dx + dy * dy;

                if (d2 < threshold * threshold)
                {
                    double clearance = Math.Sqrt(d2) - radius;

                    if (clearance < worst)
                    {
                        worst = clearance;
                    }
                }
            }
        }

        return worst;
    }

    /// <summary>Distance to the closest enemy bullet right now (999 when there is none).</summary>
    public double NearestEnemyDistance(Cx pos)
    {
        double best = 999.0;

        foreach (Bullet b in _bullets)
        {
            if (b.Kind != BulletKind.Enemy)
            {
                continue;
            }

            double d = (b.Pos - pos).Abs;

            if (d < best)
            {
                best = d;
            }
        }

        return best;
    }

    /// <summary>How packed the area around <paramref name="pos"/> is, 0..n (test metric).</summary>
    public double Pressure(Cx pos, double radius)
    {
        double r2 = radius * radius;
        double sum = 0.0;

        foreach (Bullet b in _bullets)
        {
            if (b.Kind != BulletKind.Enemy)
            {
                continue;
            }

            double d2 = (b.Pos - pos).Abs2;

            if (d2 < r2)
            {
                sum += 1.0 - d2 / r2;
            }
        }

        return sum;
    }

}
