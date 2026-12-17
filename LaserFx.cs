using System.Numerics;
using Meitou.Data.World;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Combat;

namespace FweMeitou;

/// <summary>
/// The laser guns' look (session 4): the original's AER9 laser rifle and gatling laser shoot bolts with its <c>LaserPulse.mesh</c>; the original
/// drew a beam behind them with NoraLaserFX.dll. Here Meitou's own display: a red ribbon trail on each such bolt from the muzzle to where it
/// ends, a red flash of light where it leaves the gun and where it strikes, sparks at the strike, and the character it hits glowing red for a
/// moment. Display only, on the host thread (the projectile and hit feeds and the frame): the simulation and the saves never see it.
/// 1.2 (tester report: "is it possible for the laser to be a solid beam like in game"): each shot also draws a solid beam at once, from the muzzle
/// to the first character on the shot's line (or where the bolt lands, once known), for a sixth of a second, as Fallout's lasers; and the
/// original's own shot sound plays (<see cref="LaserSound"/>) instead of the crossbow's.
/// </summary>
internal static class LaserFx
{
    /// <summary>
    /// The bolt mesh that makes a shot a laser's (the end of the original's <c>live ammo</c> path).
    /// </summary>
    internal const string Mesh = "LaserPulse.mesh";

    /// <summary>
    /// At most this many beams at once (Meitou keeps 64 trails for all mods): further bolts fly without a beam until one ends.
    /// </summary>
    internal const int MaxBeams = 40;

    /// <summary>
    /// How long a beam is kept on its bolt at most (a laser bolt flies 1,400 units at 1,429 a second), and how long each point of it lasts.
    /// </summary>
    const float BeamSeconds = 1.5f;

    internal static readonly TrailStyle Beam = new()
    {
        Width = 1.1f,
        EndWidth = 0.4f,
        Seconds = 0.14f,
        Colour = new Vector4(4f, 0.3f, 0.18f, 1f),
        EndColour = new Vector4(2f, 0.05f, 0.03f, 0f),
    };

    static readonly Vector3 Red = new(1f, 0.25f, 0.15f);

    static ModContext? s_context;

    /// <summary>
    /// The laser bolts in flight (by id), and those gone in the last seconds with when (for the hit feed, which may come after the bolt's end).
    /// </summary>
    static readonly HashSet<int> s_flying = [];
    static readonly Dictionary<int, double> s_recent = [];

    /// <summary>
    /// The flashes of light: where, how bright and until when (real seconds).
    /// </summary>
    static readonly List<(Vector3 At, float Intensity, float Radius, double Start, double Until)> s_flashes = [];

    static readonly List<WorldLight> s_lamps = [];

    /// <summary>
    /// The solid beams shown now (1.2): the bolt's id, from the muzzle to its end, whether that end is the bolt's own (it landed), and the real
    /// seconds it shows from and until.
    /// </summary>
    static readonly List<(int Id, Vector3 From, Vector3 To, bool Landed, double Start, double Until)> s_beams = [];

    /// <summary>
    /// How long a solid beam shows, and the longest one drawn when nothing is on the shot's line (units).
    /// </summary>
    const double SolidSeconds = 0.16;
    const float SolidReach = 1400, SolidMiss = 320;

    /// <summary>
    /// The last frame's characters (the solid beam's line is tested against them).
    /// </summary>
    static Meitou.Simulation.WorldSnapshot? s_snapshot;
    static double s_clock;
    static int s_world = -1;

    /// <summary>
    /// How many beams were drawn and how many hits glowed (the console's status line).
    /// </summary>
    internal static int Beams, Glows, Bolts, BoltHits;

    /// <summary>
    /// The bolt meshes seen (each logged once: which weapons' bolts the feed shows).
    /// </summary>
    static readonly HashSet<string> s_meshes = new(StringComparer.OrdinalIgnoreCase);

    internal static void Register(ModContext context)
    {
        s_context = context;
        context.AddProjectileFeed(OnProjectiles);
        context.AddCombatHitFeed(OnHits);
    }

    /// <summary>
    /// Whether <paramref name="mesh"/> (a bolt's <c>live ammo</c> path) is the original's laser bolt.
    /// </summary>
    internal static bool IsLaser(string? mesh) => mesh is not null && mesh.EndsWith(Mesh, StringComparison.OrdinalIgnoreCase);

    static void OnProjectiles(IReadOnlyList<ProjectileEvent> events)
    {
        if (s_context is not { } c || !Options.Current.Enabled || !Options.Current.LaserBeams) return;

        foreach (var e in events)
        {
            if (e.Change == ProjectileChange.Fired)
            {
                Bolts++;
                if (s_meshes.Count < 32 && s_meshes.Add(e.Mesh ?? "")) c.Log($"bolt mesh seen: {e.Mesh} ({(IsLaser(e.Mesh) ? "a laser's" : "not a laser's")})");
                // Who fires lasers now (their crossbow sound is left out, LaserSound.ShotSoundPrefix).
                if (!e.Shooter.IsNone)
                {
                    if (IsLaser(e.Mesh)) LaserSound.LaserShooters[e.Shooter] = 0;
                    else LaserSound.LaserShooters.TryRemove(e.Shooter, out _);
                }
            }

            switch (e.Change)
            {
                case ProjectileChange.Fired when IsLaser(e.Mesh):
                    if (s_flying.Count < MaxBeams && c.KeepTrail(EffectAnchor.Projectile(e.Id), Beam, BeamSeconds))
                    {
                        s_flying.Add(e.Id);
                        Beams++;
                    }
                    else
                    {
                        s_recent[e.Id] = s_clock;
                    }

                    Flash(e.Position, 3f, 220, 0.09);
                    Solid(e);
                    LaserSound.Play(c, e.Position);
                    break;
                // Its end: where it stuck, struck a body or ran out (a stuck bolt cleared later, at speed 0, ended when it stuck).
                case ProjectileChange.Landed or ProjectileChange.Gone
                    when s_flying.Remove(e.Id) || IsLaser(e.Mesh) && (e.Change == ProjectileChange.Landed || e.Speed > 0):
                    c.StopTrail(EffectAnchor.Projectile(e.Id));
                    s_recent[e.Id] = s_clock;
                    Landed(e.Id, e.Position);
                    Flash(e.Position, 2.5f, 160, 0.14);
                    Fx.Play(c, Fx.Sparks, EffectAnchor.At(e.Position).Scaled(0.8f), 0.25f, new Vector3(2f, 0.35f, 0.2f));
                    break;
            }
        }
    }

    static void OnHits(IReadOnlyList<CombatHit> hits)
    {
        if (s_context is not { } c || !Options.Current.Enabled || !Options.Current.LaserBeams) return;

        foreach (var hit in hits)
        {
            if (hit.Source != CombatHitSource.Projectile || hit.Victim.IsNone) continue;
            BoltHits++;
            if (!s_recent.ContainsKey(hit.Sequence) && !s_flying.Contains(hit.Sequence)) continue;

            if (c.Glow(GlowTarget.Character(hit.Victim), Red, 0.35f, 1.6f)) Glows++;
        }
    }

    /// <summary>
    /// A laser shot's solid beam: from the muzzle along the shot to the first character it passes within a body's width of (the one it is meant
    /// for, nearly always), else a short way ahead until the bolt's end is known.
    /// </summary>
    static void Solid(in ProjectileEvent e)
    {
        if (s_beams.Count >= MaxBeams || e.Direction.LengthSquared() < 1e-6f) return;

        var way = Vector3.Normalize(e.Direction);
        float best = SolidReach;
        bool hit = false;
        if (s_snapshot is { } snapshot)
        {
            foreach (var who in snapshot.Characters)
            {
                if (who.Id == e.Shooter) continue;
                var chest = who.Position + new Vector3(0, 12, 0);
                float t = Vector3.Dot(chest - e.Position, way);
                if (t < 4 || t >= best) continue;
                var off = chest - (e.Position + way * t);
                // Within a body: 4.5 units to the side, from the feet to the head up and down.
                if (off.X * off.X + off.Z * off.Z > 4.5f * 4.5f || MathF.Abs(off.Y) > 10) continue;
                best = t;
                hit = true;
            }
        }

        var to = e.Position + way * (hit ? best : SolidMiss);
        s_beams.Add((e.Id, e.Position, to, false, s_clock, s_clock + SolidSeconds));
        SolidBeams++;
    }

    /// <summary>
    /// A bolt ended at <paramref name="at"/>: its beam ends there if that is nearer than where it was drawn to (or nothing was on its line), and shows
    /// a moment longer.
    /// </summary>
    static void Landed(int id, Vector3 at)
    {
        for (int i = s_beams.Count - 1; i >= 0; i--)
        {
            var b = s_beams[i];
            if (b.Id != id || b.Landed) continue;

            float drawn = Vector3.Distance(b.From, b.To), real = Vector3.Distance(b.From, at);
            var to = real < drawn - 1 || drawn <= SolidMiss + 1 ? at : b.To;
            s_beams[i] = (b.Id, b.From, to, true, b.Start, Math.Max(b.Until, s_clock + 0.06));
            return;
        }
    }

    /// <summary>
    /// Solid beams drawn (the status line).
    /// </summary>
    internal static int SolidBeams;

    static void Flash(Vector3 at, float intensity, float radius, double seconds) =>
        s_flashes.Add((at, intensity, radius, s_clock, s_clock + seconds));

    /// <summary>
    /// Once a frame: the flashes fade, ended ones go, and what was gone long ago is forgotten. A new world forgets all.
    /// </summary>
    internal static void Frame(ModFrame frame, ModContext c)
    {
        s_clock += frame.Seconds;
        s_snapshot = frame.Snapshot;
        if (frame.WorldNumber != s_world)
        {
            s_world = frame.WorldNumber;
            s_flying.Clear();
            s_recent.Clear();
            s_flashes.Clear();
            s_beams.Clear();
            LaserSound.LaserShooters.Clear();
        }

        // The solid beams: a bright core and a wider red glow, fading out.
        for (int i = s_beams.Count - 1; i >= 0; i--)
        {
            var b = s_beams[i];
            if (s_clock >= b.Until || !Options.Current.LaserBeams)
            {
                s_beams.RemoveAt(i);
                continue;
            }

            float left = (float)Math.Clamp((b.Until - s_clock) / SolidSeconds, 0, 1);
            c.AddTracer(b.To, b.From, 0.45f, new Vector4(6f, 1.6f, 1.2f, left));
            c.AddTracer(b.To, b.From, 1.6f, new Vector4(3f, 0.25f, 0.15f, 0.55f * left));
        }

        if (s_recent.Count > 0)
        {
            foreach (var (id, when) in s_recent.ToList())
                if (s_clock - when > 3) s_recent.Remove(id);
        }

        if (s_flashes.Count == 0) return;

        s_lamps.Clear();
        for (int i = s_flashes.Count - 1; i >= 0; i--)
        {
            var f = s_flashes[i];
            if (s_clock >= f.Until)
            {
                s_flashes.RemoveAt(i);
                continue;
            }

            float left = (float)((f.Until - s_clock) / (f.Until - f.Start));
            if (s_lamps.Count < 12)
                s_lamps.Add(new WorldLight(f.At, Red, f.Intensity * left, f.Radius, WorldLightType.Point, -Vector3.UnitY, 0, 0, 1, WorldLightEffect.None,
                    WorldLightRule.WhenBuildingOn, false, 0, "fwe-laser", "", $"fwe-laser/{i}"));
        }

        if (s_lamps.Count > 0) c.Meshes.Lamps(s_lamps);
    }

    internal static string Status() => $"laser beams {(Options.Current.LaserBeams ? "on" : "off")}: {Beams} beams ({SolidBeams} solid) of {Bolts} bolts seen, {Glows} of {BoltHits} bolt hits glowed, {s_flying.Count} in flight; laser sound {LaserSound.Note}, {LaserSound.Played} played, {LaserSound.Muted} crossbow sounds left out";
}
