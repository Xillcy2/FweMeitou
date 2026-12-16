using System.Numerics;
using Meitou.Data.World;
using Meitou.Game.Host.Input;
using Meitou.Game.Ui;
using Meitou.Modding;
using Meitou.Simulation;

namespace FweMeitou;

/// <summary>
/// The window thread's half of the Vertibird: the aircraft drawn from the original's pieces, its lights and the flare; picking it (a right click
/// opens its menu, a left click its panel); the drop-off chosen on the world map and the markers there; the camera kept with it in flight. Reads
/// only what the tick thread published (<see cref="VbDraw"/> in the snapshot, <see cref="Vertibird.View"/>); changes the world only through
/// commands.
/// </summary>
internal sealed class VertibirdUi(ModContext context) : IUiExtension
{
    /// <summary>
    /// The aircraft's id as a mod object (its menu and panel).
    /// </summary>
    internal const string ObjectId = "fwe-vertibird";

    public string Id => "FweMeitou.vertibird";

    /// <summary>
    /// Whether the next left click on the world map sets the drop-off (host thread).
    /// </summary>
    static bool s_choosing;

    /// <summary>
    /// The aircraft as last drawn (host thread): its model-to-world transform, its centre, whether it shows.
    /// </summary>
    static Matrix4x4 s_world;

    static Vector3 s_centre;
    static bool s_shown, s_flareShown, s_camera;

    static readonly List<ModMesh> s_meshes = [];

    public void Register(UiRegistration registration)
    {
        registration.AddMenuVerbs(Rows);
        registration.AddCharacterMenuVerbs(FlareRows);
        registration.AddMapInput(MapInput);
        registration.AddMapMarkers(Markers);
    }

    // -------------------------------------------------------------------------------------------------------------------------------------------
    // Menu, panel, picking
    // -------------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A character's right-click menu (in the scene or on its portrait): "Fire a green flare" on a character of the player's that carries the
    /// signal pistol and a flare (1.1). Uses a flare as the inventory's right click does; told why not while a Vertibird is on its way.
    /// </summary>
    static IEnumerable<UiMenuVerb> FlareRows(UiMenuContext ctx)
    {
        var vertibird = FweMeitouSystem.Current?.Vertibird;
        if (vertibird is null || !vertibird.FlareHolders.Contains(ctx.Target.Id)) return [];

        var user = ctx.Target.Id;
        var phase = vertibird.View.Phase;
        if (phase is not (VbPhase.None or VbPhase.Departing or VbPhase.Wrecked))
            return [new UiMenuVerb("Fire a green flare (a Vertibird is already on its way)", static () => { }) { Unavailable = true }];

        return [new UiMenuVerb("Fire a green flare (call the Vertibird)", () => ctx.Enqueue(new VbFlare(user) { Tick = ctx.Tick + 1 }))];
    }

    /// <summary>
    /// The aircraft's right-click menu: board the selected characters, let everyone out, choose or clear the drop-off, fly there, send it away.
    /// </summary>
    IEnumerable<UiMenuVerb> Rows(UiMenuTargetContext ctx)
    {
        if (ctx.Target.Kind != UiMenuTargetKind.ModObject || ctx.Target.Id != ObjectId) return [];
        if (FweMeitouSystem.Current?.Vertibird.View is not { On: true } v || v.Phase is VbPhase.None or VbPhase.Crashing or VbPhase.Wrecked) return [];

        var rows = new List<UiMenuVerb>();
        long tick = ctx.Tick + 1;
        if (v.Phase == VbPhase.Landed)
        {
            var selected = ctx.Selected.ToList();
            if (selected.Count > 0)
                rows.Add(new UiMenuVerb(selected.Count == 1 ? "Board" : $"Board ({selected.Count})", () => ctx.Enqueue(new VbBoard(selected) { Tick = tick })));
            else rows.Add(new UiMenuVerb("Board (select who boards)", static () => { }) { Unavailable = true });

            if (v.Riders.Count > 0) rows.Add(new UiMenuVerb("Everyone out", () => ctx.Enqueue(new VbOut { Tick = tick })));
        }

        rows.Add(new UiMenuVerb(v.HasDropoff ? "Choose another drop-off on the map" : "Choose a drop-off on the map", ChooseOnMap));
        if (v.HasDropoff) rows.Add(new UiMenuVerb("Clear the drop-off", () => ctx.Enqueue(new VbDropoff(true, 0, 0) { Tick = tick })));

        if (v.Phase == VbPhase.Landed && v.Riders.Count > 0)
        {
            rows.Add(v.HasDropoff
                ? new UiMenuVerb("Fly to the drop-off", () => ctx.Enqueue(new VbFly { Tick = tick }))
                : new UiMenuVerb("Fly to the drop-off (choose one first)", static () => { }) { Unavailable = true });
        }

        if (v.Riders.Count == 0 || v.Phase == VbPhase.Landed)
            rows.Add(new UiMenuVerb(v.Riders.Count > 0 ? "Everyone out and send it away" : "Send it away", () => ctx.Enqueue(new VbAway { Tick = tick })));

        return rows;
    }

    /// <summary>
    /// Opens the world map; its next left click is the drop-off (Esc: no drop-off chosen).
    /// </summary>
    void ChooseOnMap()
    {
        s_choosing = true;
        context.Interface.OpenScreen(ModScreen.Overview, new ScreenTarget(null, 0));
    }

    /// <summary>
    /// The map while choosing: a left click sets the drop-off there, Esc stops choosing.
    /// </summary>
    static bool MapInput(UiMapInput input)
    {
        if (input.Kind == UiMapInputKind.Closed)
        {
            s_choosing = false;
            return false;
        }

        if (!s_choosing) return false;

        if (input.Kind == UiMapInputKind.Key && input.Key == Key.Escape && !input.Typing)
        {
            s_choosing = false;
            return true;
        }

        if (input.Kind != UiMapInputKind.Press || input.Button != MouseButton.Left || input.View is not { } view || !view.Shows(input.Point))
            return false;

        var w = view.ScreenToWorld(input.Point);
        input.Enqueue(new VbDropoff(false, w.X, w.Y) { Tick = input.Tick + 1 });
        s_choosing = false;
        return true;
    }

    /// <summary>
    /// The aircraft and the drop-off on the world map.
    /// </summary>
    static IEnumerable<UiMapMarker> Markers(UiMapContext ctx)
    {
        if (ctx.Snapshot.Extra<VbDraw>() is not { } d) return [];

        var list = new List<UiMapMarker>(2);
        if (d.Phase is not (VbPhase.None or VbPhase.Called))
        {
            string tip = d.Phase == VbPhase.Wrecked ? "Vertibird\twreck" : d.Riders > 0 ? $"Vertibird\t{d.Riders} aboard" : "Vertibird";
            list.Add(new UiMapMarker(new Vector2(d.Position.X, d.Position.Z), "Character", new Vector4(0.35f, 1f, 0.45f, 1), "Vertibird", tip));
        }

        if (d.Dropoff is { } p) list.Add(new UiMapMarker(p, "Movement", new Vector4(1f, 0.82f, 0.2f, 1), "Drop-off", "Vertibird drop-off"));
        return list;
    }

    /// <summary>
    /// The aircraft under the pointer: the ray against the fuselage's box (in the aircraft's own space; the wings are left out).
    /// </summary>
    internal static UiWorldObject? Pick(UiPickContext ctx)
    {
        if (!s_shown || !Matrix4x4.Invert(s_world, out var inverse)) return null;

        var o = Vector3.Transform(ctx.Origin, inverse);
        var d = Vector3.TransformNormal(ctx.Direction, inverse);
        if (Ray(o, d, new Vector3(-24, 0, -52), new Vector3(24, 50, 70)) is not { } t || ctx.Obscured(t)) return null;

        return new UiWorldObject(ObjectId, "Vertibird", s_centre, t);
    }

    /// <summary>
    /// Where a ray first meets an axis-aligned box (its distance along the ray), or null.
    /// </summary>
    internal static float? Ray(Vector3 origin, Vector3 direction, Vector3 min, Vector3 max)
    {
        float near = 0, far = float.MaxValue;
        for (int i = 0; i < 3; i++)
        {
            float o = origin[i], d = direction[i], lo = min[i], hi = max[i];
            if (MathF.Abs(d) < 1e-7f)
            {
                if (o < lo || o > hi) return null;
                continue;
            }

            float t1 = (lo - o) / d, t2 = (hi - o) / d;
            if (t1 > t2) (t1, t2) = (t2, t1);
            near = MathF.Max(near, t1);
            far = MathF.Min(far, t2);
            if (near > far) return null;
        }

        return near;
    }

    /// <summary>
    /// The aircraft's panel (a left click on it).
    /// </summary>
    internal static UiObjectPanel? Panel(string id)
    {
        if (id != ObjectId || FweMeitouSystem.Current?.Vertibird.View is not { On: true } v) return null;

        return new UiObjectPanel(v.Phase == VbPhase.Wrecked ? "Vertibird (wreck)" : "Vertibird")
        {
            Lines =
            [
                ("State", v.Status),
                ("Hull", v.Phase == VbPhase.Wrecked ? "destroyed"
                    : $"{v.Hull * Vertibird.HullMax:0} of {Vertibird.HullMax:0}" + (v.ShootDown ? "" : " (cannot be shot down)")),
                ("Aboard", v.Riders.Count == 0 ? "nobody" : string.Join(", ", v.Riders)),
                ("Door gunner", v.Gunner.Length > 0 ? v.Gunner : Options.Current.VertibirdDoorGun ? "nobody (the first person aboard)" : "door gun off"),
                ("Drop-off", v.HasDropoff ? "chosen (yellow marker on the map)" : "none: right-click the Vertibird"),
            ],
            Status = v.Phase switch
            {
                VbPhase.Landed => "Landed",
                VbPhase.Landing => "Landing",
                VbPhase.TakingOff => "Taking off",
                VbPhase.Holding => "Hovering",
                VbPhase.Departing => "Leaving",
                VbPhase.Crashing => "Going down",
                VbPhase.Wrecked => "Wrecked",
                _ => "Flying",
            },
        };
    }

    // -------------------------------------------------------------------------------------------------------------------------------------------
    // Drawing
    // -------------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Each frame: the aircraft (its pieces posed by the clips, the door gun, the jump seats) interpolated between the last two ticks as the
    /// characters are, the flare, the lamps and the camera.
    /// </summary>
    internal static void Frame(ModFrame frame, ModContext context)
    {
        var cur = frame.Snapshot.Extra<VbDraw>();
        var model = VertibirdModel.Shared;
        if (cur is null || model is null || cur.Phase == VbPhase.None)
        {
            Hide(frame, context);
            VertibirdSound.Frame(context, null, null, frame.Seconds);
            return;
        }

        var lamps = new List<WorldLight>(2);
        DrawFlare(context, cur, lamps);
        if (cur.Phase == VbPhase.Called)
        {
            HideAircraft(frame, context);
            if (lamps.Count > 0) context.Meshes.Lamps(lamps);
            VertibirdSound.Frame(context, cur, null, frame.Seconds);
            return;
        }

        var prev = frame.PreviousSnapshot.Extra<VbDraw>();
        float a = Math.Clamp(frame.Alpha, 0, 1);
        bool lerp = prev is { Phase: not (VbPhase.None or VbPhase.Called) } && Vector3.DistanceSquared(prev.Position, cur.Position) < 2000f * 2000f;
        var pos = lerp ? Vector3.Lerp(prev!.Position, cur.Position, a) : cur.Position;
        float yaw = lerp ? prev!.Yaw + Turn(prev.Yaw, cur.Yaw) * a : cur.Yaw;
        float clip = lerp && prev!.Clip == cur.Clip && prev.ClipSeconds <= cur.ClipSeconds ? Lerp(prev.ClipSeconds, cur.ClipSeconds, a) : cur.ClipSeconds;
        float from = lerp && prev!.From == cur.From && prev.FromSeconds <= cur.FromSeconds ? Lerp(prev.FromSeconds, cur.FromSeconds, a) : cur.FromSeconds;
        float blend = lerp && prev!.Clip == cur.Clip ? Lerp(prev.Blend, cur.Blend, a) : cur.Blend;
        float rotor = lerp && prev!.RotorSeconds <= cur.RotorSeconds ? Lerp(prev.RotorSeconds, cur.RotorSeconds, a) : cur.RotorSeconds;
        float pitch = lerp ? Lerp(prev!.Pitch, cur.Pitch, a) : cur.Pitch;
        float roll = lerp ? Lerp(prev!.Roll, cur.Roll, a) : cur.Roll;

        // A wreck's rotors stand still.
        if (cur.Phase == VbPhase.Wrecked) rotor = 0;

        Span<Matrix4x4> bones = stackalloc Matrix4x4[model.BoneCount];
        model.Pose(cur.Clip, clip, cur.From, from, blend, rotor, bones);
        var world = Vertibird.AircraftWorld(pos, yaw, pitch, roll);
        if (cur.Phase == VbPhase.Wrecked) world *= Matrix4x4.CreateTranslation(0, -6, 0);
        var body = model.BodyOffset(bones) * world;

        s_meshes.Clear();
        foreach (var (file, bone) in model.Parts) s_meshes.Add(new ModMesh(file, bones[bone] * world));
        if (cur.Gun) s_meshes.Add(new ModMesh("VBDoorGun.mesh", body));
        for (int i = 0; i < Vertibird.Spots.Length; i++)
        {
            var spot = Vertibird.Spots[i];
            if (!spot.Seated) continue;

            // The jump seat faces -Z in its own file: turned to face the way its passenger looks.
            float turn = MathF.Atan2(-spot.Facing.X, -spot.Facing.Z);
            s_meshes.Add(new ModMesh("VBJumpSeat.mesh", Matrix4x4.CreateRotationY(turn) * Matrix4x4.CreateTranslation(spot.At) * body));
        }

        context.Meshes.Draw("vertibird", s_meshes, cur.Phase == VbPhase.Wrecked ? WreckTint : cur.Hull < 0.25f ? BurntTint : null);
        s_world = world;
        s_centre = Vector3.Transform(new Vector3(0, 25, 0), world);
        s_shown = true;

        // A searchlight under the nose, by night (not on a wreck).
        if (cur.Phase != VbPhase.Wrecked)
        {
            var nose = Vector3.Transform(new Vector3(0, 18, -50), body);
            var down = Vector3.Normalize(Vector3.TransformNormal(new Vector3(0, -0.45f, -1), body));
            lamps.Add(new WorldLight(nose, new Vector3(1f, 0.96f, 0.86f), 2.2f, 900, WorldLightType.Spot, down, 0.28f, 0.45f, 1, WorldLightEffect.None,
                WorldLightRule.Night, false, 0, "fwe-vertibird", "", "fwe-vertibird/nose"));
        }

        // Shots striking it, smoke when it is hurt, the fall and the wreck (once per tick, on the frame that first shows it).
        var engines = (Vector3.Transform(Vector3.Zero, bones[model.LeftEngine] * world), Vector3.Transform(Vector3.Zero, bones[model.RightEngine] * world));
        if (cur.Tick != s_effectsTick)
        {
            Damage(context, cur, prev, pos, engines);
            s_effectsTick = cur.Tick;
        }

        if (cur.Phase is VbPhase.Wrecked or VbPhase.Crashing || cur.Hull < 0.25f)
        {
            // Firelight on the burning engines (by night) and on a wreck.
            var fire = cur.Phase == VbPhase.Wrecked ? Vector3.Transform(new Vector3(0, 30, 0), world) : engines.Item1;
            lamps.Add(new WorldLight(fire, new Vector3(1f, 0.45f, 0.12f), 2.5f, 600, WorldLightType.Point, -Vector3.UnitY, 0, 0, 1, WorldLightEffect.Flicker,
                WorldLightRule.Night, false, 0, "fwe-vertibird-fire", "", "fwe-vertibird/fire"));
        }

        context.Meshes.Lamps(lamps);
        VertibirdSound.Frame(context, cur, prev, frame.Seconds);

        // The camera stays with the aircraft while the player's people fly in it.
        if (cur.Follow)
        {
            frame.CameraBounds = new ModCameraBounds(new Vector2(pos.X, pos.Z), 120, 0, 2000);
            s_camera = true;
        }
        else if (s_camera)
        {
            frame.CameraBounds = null;
            s_camera = false;
        }
    }

    /// <summary>
    /// A wreck's colour, and a burning aircraft's (drawn darker).
    /// </summary>
    static readonly Vector3 WreckTint = new(0.16f, 0.14f, 0.13f), BurntTint = new(0.55f, 0.52f, 0.5f);

    /// <summary>
    /// The tick whose effects were thrown (several frames show one tick), and where the wreck's fire was kept up.
    /// </summary>
    static long s_effectsTick = -1;

    /// <summary>
    /// The effects of one tick: sparks where shots struck the hull; smoke (and, at a quarter, fire) from the engines when it is badly hurt;
    /// smoke and fire trailing the fall; the blast as it hits the ground; the wreck burning (renewed every few seconds while it lasts).
    /// </summary>
    static void Damage(ModContext context, VbDraw cur, VbDraw? prev, Vector3 pos, (Vector3 Left, Vector3 Right) engines)
    {
        foreach (var hit in cur.Hits) Fx.Play(context, Fx.Sparks, EffectAnchor.At(hit).Scaled(1.5f), 0.3f, new Vector3(1.6f, 0.9f, 0.4f));

        long tick = cur.Tick;
        switch (cur.Phase)
        {
            case VbPhase.Crashing:
                if (tick % 3 == 0)
                {
                    Fx.Play(context, Fx.Smoke, EffectAnchor.At(engines.Left).Scaled(4).Lit(), 2.5f);
                    Fx.Play(context, Fx.Fire, EffectAnchor.At(engines.Right).Scaled(3), 0.6f);
                }

                break;
            case VbPhase.Wrecked:
                if (prev is not { Phase: VbPhase.Wrecked })
                {
                    Fx.Play(context, Fx.Blast, EffectAnchor.At(pos).Scaled(0.35f), 1.5f);
                    Fx.Play(context, Fx.Dust, EffectAnchor.At(pos).Scaled(6).Lit(), 1.5f);
                }

                // A wreck burns: fire in the cabin and at an engine, smoke above, kept up every five seconds while it lies there.
                if (tick % 150 == 0 || prev is not { Phase: VbPhase.Wrecked })
                {
                    Fx.Play(context, Fx.Fire, EffectAnchor.At(pos + new Vector3(0, 42, 0)).Scaled(6), 5.2f);
                    Fx.Play(context, Fx.Fire, EffectAnchor.At(engines.Left + new Vector3(0, 8, 0)).Scaled(5), 5.2f);
                    Fx.Play(context, Fx.Smoke, EffectAnchor.At(engines.Right + new Vector3(0, 8, 0)).Scaled(5).Lit(), 5.2f);
                    Fx.Play(context, Fx.BigSmoke, EffectAnchor.At(pos + new Vector3(0, 55, 0)).Scaled(3).Lit(), 5.2f);
                }

                break;
            default:
                if (cur.Hull < 0.5f && tick % 8 == 0)
                {
                    Fx.Play(context, Fx.Smoke, EffectAnchor.At(engines.Left).Scaled(2.5f).Lit(), 1.5f);
                    if (cur.Hull < 0.25f)
                    {
                        Fx.Play(context, Fx.Smoke, EffectAnchor.At(engines.Right).Scaled(2.5f).Lit(), 1.5f);
                        Fx.Play(context, Fx.Fire, EffectAnchor.At(engines.Left).Scaled(2), 0.4f);
                    }
                }

                // The rotors' downwash raises dust while it lands and takes off near the ground.
                bool low = cur.Phase == VbPhase.Landing && (cur.Clip == VbClip.Touchdown || cur.ClipSeconds > 2.5f)
                           || cur.Phase == VbPhase.TakingOff && cur.ClipSeconds < 2f;
                if (low && tick % 6 == 0) Fx.Play(context, Fx.Dust, EffectAnchor.At(pos).Scaled(5).Lit(), 1f);
                break;
        }
    }

    /// <summary>
    /// The green flare: the round rises from where it was fired, hangs and drifts down, lighting the ground green by night, for half a minute.
    /// </summary>
    static void DrawFlare(ModContext context, VbDraw d, List<WorldLight> lamps)
    {
        if (d.Flare is not { } at || d.FlareSeconds > 30)
        {
            if (s_flareShown) context.Meshes.Draw("vertibird-flare", []);
            s_flareShown = false;
            return;
        }

        float t = d.FlareSeconds;
        float h = t < 2.5f ? 350 * (1 - (1 - t / 2.5f) * (1 - t / 2.5f)) : 350 - (t - 2.5f) * 8;
        var p = at + new Vector3(0, MathF.Max(30, h), 0);
        context.Meshes.Draw("vertibird-flare", [new ModMesh("VBSignalRound.mesh", Matrix4x4.CreateScale(6) * Matrix4x4.CreateTranslation(p))]);
        s_flareShown = true;
        lamps.Add(new WorldLight(p, new Vector3(0.3f, 1f, 0.35f), 3f, 1100, WorldLightType.Point, -Vector3.UnitY, 0, 0, 1, WorldLightEffect.Flicker,
            WorldLightRule.Night, false, 0, "fwe-flare", "", "fwe-vertibird/flare"));
    }

    static void HideAircraft(ModFrame frame, ModContext context)
    {
        if (s_shown) context.Meshes.Draw("vertibird", []);
        s_shown = false;
        if (s_camera) frame.CameraBounds = null;
        s_camera = false;
    }

    static void Hide(ModFrame frame, ModContext context)
    {
        HideAircraft(frame, context);
        if (s_flareShown) context.Meshes.Draw("vertibird-flare", []);
        s_flareShown = false;
    }

    static float Lerp(float a, float b, float t) => a + (b - a) * t;

    static float Turn(float from, float to)
    {
        float d = (to - from) % MathF.Tau;
        if (d > MathF.PI) d -= MathF.Tau;
        if (d < -MathF.PI) d += MathF.Tau;
        return d;
    }
}
