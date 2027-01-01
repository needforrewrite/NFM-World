using NFMWorld.Sfx;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Util;

namespace NFMWorld;

/// <summary>
/// Client-side visual representation of an <see cref="IInGameCar"/>.
/// Reads position/rotation from the backend car each tick — does NOT store its own game state.
/// Owns rendering effects (flames, dust, chips, sparks), wheel meshes, and SFX.
/// </summary>
public class CarVisual : MeshedGameObject, IDisposable, IClientCarCallbacks
{
    /// <summary>
    /// The backend car this visual is bound to.
    /// </summary>
    public BackendCar Car { get; }
    internal TransformState? PresentationOverride { get; set; }
    internal bool SnapPresentation { get; set; }


    // Stores "brokenness" phase for damageable meshes. Reallocated when a window gains crack
    // polygons, because that changes the polygon count this is indexed by.
    public float[] Bfase { get; internal set; }

    internal GlassDamage GlassDamage { get; }

    internal readonly Flames Flames;
    internal readonly Bubbles Bubbles;
    internal readonly Dust Dust;
    internal readonly Chips Chips;
    internal readonly Sparks Sparks;
    internal readonly FixFlare FixFlare;
    private readonly MeshedGameObject[] _wheels;
    private readonly Vector3 _skinOffset;
    private CarEffect? _trail;
    private CarEffect? _wreck;

    public MadSfx? Sfx;

    private bool _fixing;
    private byte _fixTimer;
    private int _fixTick;

    private bool _underwater;
    private int _previewDustWheel;
    protected override Vector3 ModelOffset => _skinOffset;

    /// <summary>Set by a wreck effect that draws its own version of the car.</summary>
    internal bool HideBody { get; set; }

    internal IReadOnlyList<MeshedGameObject> WheelObjects => _wheels;

    public string FileName => Mesh.FileName;

    /// <summary>Re-reads <see cref="BackendCar.Cosmetics"/> after it was edited.</summary>
    public void RefreshCosmetics()
    {
        _trail?.Dispose();
        _wreck?.Dispose();
        HideBody = false;
        Mesh.Cosmetics = Car.Cosmetics;
        foreach (var wheel in _wheels)
            wheel.Mesh.Cosmetics = Mesh.WheelCosmetics(Car.Cosmetics);
        Dust.CustomColor = Car.Cosmetics.DustColor;
        _trail = CarTrail.Create(this, GameSparker.GraphicsDevice);
        _wreck = WreckEffect.Create(this, GameSparker.GraphicsDevice);
    }

    public void RebuildWheels()
    {
        for (var i = 0; i < _wheels.Length; i++)
        {
            var mesh = new Mesh(new WheelMeshBuilder(Car.Rad.RenderWheels[i], Car.Rad.Rims).BuildModel())
            {
                PolyFixState = Mesh.PolyFixState,
                Cosmetics = Mesh.WheelCosmetics(Car.Cosmetics)
            };
            _wheels[i].Mesh.Dispose();
            _wheels[i].Mesh = mesh;
        }
    }

    public bool VisuallyWasted { get; set; }

    /// <summary>Garage preview: play the wasted effect on a healthy car.</summary>
    internal bool PreviewWasted { get; set; }

    /// <summary>Garage preview: emit the trail and skid marks while standing still.</summary>
    public bool PreviewTrail { get; set; }

    /// <summary>Tests whether stage geometry covers a world position from the stage's rain.</summary>
    internal Func<Vector3, bool>? IsWeatherSheltered { get; set; }

    public CarVisual(BackendCar car, CrashSoundQueue<MadSfx> crashSounds)
        : base(new CarMesh(car.Rad))
    {
        Bfase = new float[Mesh.Polys.Length];
        GlassDamage = new GlassDamage(this);

        Car = car;
        _skinOffset = new Vector3(0, CarSkins.GroundOffset(car), 0);
        _wheels = [.. car.Rad.RenderWheels
            .Select(wheel => new WheelMeshBuilder(wheel, car.Rad.Rims).BuildGameObject(this))];

        // Cars (body + wheels) render after stage pieces so FixFlare sits between them
        RenderBucket = RenderBucket.Cars;
        foreach (var w in _wheels)
            w.RenderBucket = RenderBucket.Cars;

        Flames = new Flames(this, GameSparker.GraphicsDevice, GlassDamage.MaxPolyCount);
        Bubbles = new Bubbles(GameSparker.GraphicsDevice, Mesh, car.Rad.Wheels);
        Dust = new Dust(GameSparker.GraphicsDevice);
        Chips = new Chips(this, GameSparker.GraphicsDevice, GlassDamage.MaxPolyCount);
        Sparks = new Sparks(car, this, GameSparker.GraphicsDevice);
        FixFlare = new FixFlare(this, _wheels, GameSparker.GraphicsDevice);

        PositionWithoutInterpolation = car.Position;
        RotationWithoutInterpolation = car.Rotation;

        RefreshCosmetics();

        // Subscribe to backend car events
        car.DamagedX += OnDamagedX;
        car.DamagedY += OnDamagedY;
        car.DamagedZ += OnDamagedZ;
        car.Sparked += OnSparked;
        car.Dusted += OnDusted;
        car.Fixed += OnFixed;

        Sfx = new MadSfx(car, crashSounds);
    }

    #region Event handlers

    private void OnDamagedX(CarStats stat, int wheelnum, fix64 amount)
    {
        MeshDamage.DamageX(stat, Car, this, wheelnum, (float)amount);
    }

    private void OnDamagedY(CarStats stat, int wheelnum, fix64 amount, bool mtouch, int nbsq, int squash)
    {
        MeshDamage.DamageY(stat, Car, this, wheelnum, (float)amount, mtouch, ref nbsq, ref squash);
    }

    private void OnDamagedZ(CarStats stat, int wheelnum, fix64 amount)
    {
        MeshDamage.DamageZ(stat, Car, this, wheelnum, (float)amount);
    }

    private void OnSparked(float wheelx, float wheely, float wheelz, float scx, float scy, float scz, int type, int wheelGround)
    {
        Sparks.AddSpark(wheelx, wheely, wheelz, scx, scy, scz, type, wheelGround);
    }

    private void OnDusted(
        int wheelidx,
        float wheelx,
        float wheely,
        float wheelz,
        int scx,
        int scz,
        float simag,
        int tilt,
        bool _,
        int wheelGround,
        SurfaceType? surface
    )
    {
        Dust.AddDust(wheelidx, wheelx, wheely, wheelz, scx, scz, simag, tilt, wheelGround, surface);
    }

    // A parked car raises no dust, so puff behind alternate rear wheels as if it were driving.
    private void EmitPreviewDust()
    {
        // Flat out off the road, which is when the game raises the most.
        const float speed = 200;
        var wheels = Car.CollisionWheels;
        _previewDustWheel = (_previewDustWheel + 1) % wheels.Count;
        var wheel = wheels[_previewDustWheel];

        if ((float)wheel.Position.Z > 0)
            return;

        var world = Matrix.CreateFromEuler((Euler)Rotation) * Matrix.CreateTranslation((Vector3)Position);
        var contact = Vector3.Transform(
            new Vector3((float)wheel.Position.X, wheel.Ground, (float)wheel.Position.Z),
            world
        );
        var back = Vector3.TransformNormal(Vector3.UnitZ, world) * -speed;
        Dust.AddDust(
            _previewDustWheel,
            contact.X,
            contact.Y + wheel.Ground,
            contact.Z,
            (int)back.X,
            (int)back.Z,
            (float)Car.Stats.Simag * 1.2f,
            0,
            wheel.Ground,
            null
        );
    }

    /// <summary>
    /// Follows the car's own wasted flag rather than latching on the local damage event. Every
    /// client simulates every car, so a remote car could reach max damage here while its owner
    /// still had it alive; only the owner clears it again on a revive, and the relayed frame
    /// carries that. Reading the flag keeps the flames in step with whoever drives the car.
    /// </summary>
    private void SyncWasted()
    {
        if (Car.HasLeftRace && _fixing)
        {
            _fixing = false;
            _fixTick = _fixTimer = 0;
            SetPolyFixState(0);
            FixFlare.DeleteFixFx();
        }

        // Damage keeps re-emitting Distruct until the fix finishes (FinishedFix zeroes
        // DamagePoints), so a car fixed mid-animation would restart the animation it cancelled.

        if (Car.CarPhysics.Wasted || Car.Undead || PreviewWasted)
        {
            if (!_fixing)
                VisuallyWasted = true;
        }
        else
        {
            VisuallyWasted = false;
        }
    }

    private void OnFixed()
    {
        _fixing = true;
        VisuallyWasted = false;
        Flames.Reset();
        _trail?.Reset();
        _wreck?.Reset();
        Bubbles.Reset();
    }

    #endregion

    /// <summary>
    /// Replay seeking: an undamaged car with no effects running, bent again by <paramref name="hits"/>.
    /// </summary>
    internal void Rebuild(Action hits)
    {
        _fixing = false;
        _fixTick = _fixTimer = 0;
        SetPolyFixState(0);
        FixFlare.DeleteFixFx();
        VisuallyWasted = false;
        Flames.Reset();
        _trail?.Reset();
        _wreck?.Reset();
        Bubbles.Reset();
        Mesh.HoldRebuilds = true;

        try
        {
            MeshDamage.NewCar(Car, this);
            hits();
        }
        finally
        {
            Mesh.HoldRebuilds = false;
        }

        Mesh.RebuildMesh();
        Chips.Reset();
    }

    public void Chip(int polyIdx, float breakFactor)
    {
        Chips.AddChip(polyIdx, breakFactor);
    }

    public void ChipWasted()
    {
        Chips.ChipWasted();
    }

    public override void GameTick(BackendStage? stage = null)
    {
        // IMPORTANT: call base first to snapshot the OLD position into PreviousState
        // for interpolation. Then sync the NEW position from the backend car.
        base.GameTick(stage);

        var pose = PresentationOverride ?? new TransformState(Car.Position, Car.Rotation);

        if (SnapPresentation)
        {
            PositionWithoutInterpolation = pose.Position;
            RotationWithoutInterpolation = pose.Rotation;
            SnapPresentation = false;
        }
        else
        {
            Position = pose.Position;
            Rotation = pose.Rotation;
        }

        for (var i = 0; i < _wheels.Length; i++)
        {
            var wheel = _wheels[i];
            wheel.Parent = this;
            wheel.GameTick(stage);
            wheel.Rotation = Car.Rad.RenderWheels[i].Rotates == 11 ? Car.TurningWheelAngle : Car.WheelAngle;
        }

        SyncWasted();

        var damageFraction = Car.Stats.Maxmag > 0
            ? Math.Clamp((float)Car.CarPhysics.DamagePoints / Car.Stats.Maxmag, 0f, 1f)
            : 0f;

        if (!Car.CarPhysics.Drowned && GlassDamage.Tick(damageFraction))
            Mesh.RebuildMesh();

        // A wreck under a roof burns as if it were dry, even while the stage is raining.
        var raining = World.WeatherEffects && stage?.StageLoader.RainEnabled == true
                      && IsWeatherSheltered?.Invoke((Vector3)Position)
                      != true;
        _underwater = !_fixing && stage?.StageLoader is { } waterStage && Car.IsSubmerged(waterStage);
        Flames.FireSuppressed = _underwater;
        Flames.GameTick(raining);
        Bubbles.GameTick((Vector3)Position, Rotation, Car.Rad.MaxRadius, stage?.StageLoader.WaterY, _underwater);
        if (!_underwater)
            Bubbles.Reset();
        if (PreviewTrail && Car.Cosmetics.DustColor is not null)
            EmitPreviewDust();
        Dust.GameTick(stage);
        Chips.GameTick();
        Sparks.GameTick();
        _trail?.GameTick(stage);
        _wreck?.GameTick(stage);
        var soundStage = Car.CarPhysics.Drowned && Car.CarPhysics.Wasted
            ? CarDestructionStage.Fire
            : Flames.DestructionStage;
        Sfx?.Tick(Car.Control, Car.CarPhysics, Car.Stats, soundStage);

        IterateFix();
    }

    private void IterateFix()
    {
        if (_fixing)
        {
            if (_fixTimer == 0 && _fixTick == 0)
                Sfx?.PlayFixSound();

            if (++_fixTick == Physics.OriginalTicksPerNewTick) // delay all operations by 3 ticks because of the adjusted tickrate
            {
                _fixTick = 0;

                SetPolyFixState(_fixTimer switch
                {
                    1 or 2 => 1,
                    4 => 3,
                    > 7 => 0,
                    _ when Mesh.PolyFixState is 1 or 3 => 2,
                    _ => Mesh.PolyFixState
                });

                if ((_fixTimer == 1 || _fixTimer > 2) && _fixTimer != 9)
                {
                    FixFlare.SetFixFx();
                }
                else
                {
                    FixFlare.DeleteFixFx();
                }

                if (_fixTimer > 7)
                {
                    _fixTimer = 0;
                    _fixing = false;
                    FixFlare.DeleteFixFx();
                    MeshDamage.NewCar(Car, this);
                }
                else
                {
                    _fixTimer++;
                }
            }
        }
    }

    private void SetPolyFixState(byte state)
    {
        Mesh.PolyFixState = state;
        foreach (var wheel in _wheels)
            wheel.Mesh.PolyFixState = state;
    }

    public override void SubmitDraws(RenderQueue queue, Camera camera, Lighting? lighting, RenderPass pass)
    {
        // Wheels — parent/rotation already set in GameTick

        if (!HideBody)
        {
            foreach (var wheel in _wheels)
            {
                wheel.SubmitDraws(queue, camera, lighting, pass);
            }

            // Body mesh (Visuals overrides already applied in GameTick)
            base.SubmitDraws(queue, camera, lighting, pass);
        }

        // Effects — only during main pass

        if (!pass.IsShadow)
        {
            if (_wreck?.ReplacesFlames != true)
            {
                queue.AddImmediate(SortKey.Create(RenderBucket.Flames), Flames);
                if (!_underwater && Flames.Smoke is { HasPuffs: true } smoke)
                    queue.AddImmediate(SortKey.Create(RenderBucket.WreckSmoke), smoke);
            }

            if (_underwater && Bubbles.HasBubbles)
                queue.AddImmediate(SortKey.Create(RenderBucket.WreckSmoke), Bubbles);
            _trail?.Submit(queue);
            _wreck?.Submit(queue);
            queue.AddImmediate(SortKey.Create(RenderBucket.Dust), Dust);
            queue.AddImmediate(SortKey.Create(RenderBucket.Chips), Chips);
            queue.AddImmediate(SortKey.Create(RenderBucket.Sparks), Sparks);
            queue.AddImmediate(SortKey.Create(RenderBucket.FixFlare), FixFlare);
        }
    }

    public override void OnBeforeRender(float alpha)
    {
        base.OnBeforeRender(alpha);

        foreach (var wheel in _wheels)
        {
            wheel.OnBeforeRender(alpha);
        }
    }

    #region IDisposable

    private void ReleaseUnmanagedResources()
    {
        // Unsubscribe from the backend car's events FIRST. The constructor
        // subscribed `car.<event> += On...`, which makes `Car` reference this
        // visual while `this.Car` references the car — a cycle that keeps the
        // old car + its cloned polygon array + CarPhysics + MadSfx alive until
        // the next GC. The garage phase swaps CarsInRace[0] on every click, so
        // without breaking the cycle the dead cars accumulate and GC pressure
        // steadily degrades the frame rate.
        var car = Car;
        car.DamagedX -= OnDamagedX;
        car.DamagedY -= OnDamagedY;
        car.DamagedZ -= OnDamagedZ;
        car.Sparked -= OnSparked;
        car.Dusted -= OnDusted;
        car.Fixed -= OnFixed;

        _trail?.Dispose();
        _wreck?.Dispose();
        Chips.Dispose();
        Dust.Dispose();
        Flames.Dispose();
        Bubbles.Dispose();
        Sparks.Dispose();
        FixFlare.Dispose();

        foreach (var wheel in _wheels)
        {
            wheel.Mesh.Dispose();
        }

        Mesh.Dispose();
    }

    private void Dispose(bool disposing)
    {
        ReleaseUnmanagedResources();

        if (disposing)
        {
            Sfx?.Dispose();
            Sfx = null;
        }
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    ~CarVisual()
    {
        Dispose(false);
    }

    #endregion
}
