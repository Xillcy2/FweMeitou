using System.Collections.Concurrent;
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
/// 1.3.3 (tester 2026-12-17: "AI targeting dead enemies", "shooting despite no direct line of sight"): the solid beam ends where the bolt will
/// end, worked out on the tick thread as the game flies it (<see cref="SimTick"/>): at the ground or a wall it meets, or the first body in its way
/// the game's bolt would strike. Before, the beam ran through hills and walls to the nearest character near its line, dead bodies included.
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
    static readonly List<(int Id, Vector3 From, Vector3 To, bool Landed, double Start, double Until, bool Pending)> s_beams = [];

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
    /// A laser shot's solid beam: from the muzzle to where the tick thread found the bolt will end (<see cref="SimEnds"/>: the ground, a wall,
    /// or the body it strikes), else a short way ahead. Until that end is known (it nearly always is when the shot is seen), the beam runs to the
    /// first standing character it passes within a body's width of, and takes the known end the moment it comes (<see cref="Frame"/>).
    /// </summary>
    static void Solid(in ProjectileEvent e)
    {
        if (s_beams.Count >= MaxBeams || e.Direction.LengthSquared() < 1e-6f) return;

        var way = Vector3.Normalize(e.Direction);
        if (SimEnds.TryRemove(e.Id, out var known))
        {
            s_beams.Add((e.Id, e.Position, known.Hit ? known.End : e.Position + way * SolidMiss, false, s_clock, s_clock + SolidSeconds, false));
            SolidBeams++;
            EndsUsed++;
            return;
        }

        float best = SolidReach;
        bool hit = false;
        if (s_snapshot is { } snapshot)
        {
            foreach (var who in snapshot.Characters)
            {
                // Not the shooter, and not a body on the ground (1.2 drew beams into the dead).
                if (who.Id == e.Shooter || who.Down) continue;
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
        s_beams.Add((e.Id, e.Position, to, false, s_clock, s_clock + SolidSeconds, true));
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
            s_beams[i] = (b.Id, b.From, to, true, b.Start, Math.Max(b.Until, s_clock + 0.06), false);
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
            SimEnds.Clear();
            LaserSound.LaserShooters.Clear();
        }

        // The solid beams: a bright core and a wider red glow, fading out. A beam drawn before its end was known takes it now.
        for (int i = s_beams.Count - 1; i >= 0; i--)
        {
            var b = s_beams[i];
            if (b.Pending && SimEnds.TryRemove(b.Id, out var known))
            {
                var way = b.To - b.From;
                b = (b.Id, b.From, known.Hit ? known.End : b.From + (way.LengthSquared() > 1e-6f ? Vector3.Normalize(way) : Vector3.UnitZ) * SolidMiss, b.Landed, b.Start, b.Until, false);
                s_beams[i] = b;
                EndsUsed++;
            }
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

    internal static string Status() => $"laser beams {(Options.Current.LaserBeams ? "on" : "off")}: {Beams} beams ({SolidBeams} solid) of {Bolts} bolts seen, {Glows} of {BoltHits} bolt hits glowed, {s_flying.Count} in flight, {EndsFound} ends worked out ({EndsUsed} used); laser sound {LaserSound.Note}, {LaserSound.Played} played, {LaserSound.Muted} crossbow sounds left out";

    // -------------------------------------------------------------------------------------------------------------------------------------------
    // Where each laser bolt will end (tick thread)
    // -------------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The end found for each new laser bolt (by bolt id), and whether it strikes something there (false: nothing within <see cref="SolidReach"/>).
    /// Written on the tick thread, taken on the host's.
    /// </summary>
    internal static readonly ConcurrentDictionary<int, (Vector3 End, bool Hit)> SimEnds = new();

    /// <summary>
    /// Ends worked out, and ends a beam took (the status line).
    /// </summary>
    internal static long EndsFound, EndsUsed;

    static int s_newestBolt = -1;

    /// <summary>
    /// A new world (the system is made anew): bolt ids start again.
    /// </summary>
    internal static void ResetSim()
    {
        s_newestBolt = -1;
        SimEnds.Clear();
    }

    delegate float SolidHit(IWalkability walk, Meitou.Simulation.Ragdolls.IRagdollEnvironment? buildings, Vector3 from, Vector3 seg, float terrainStep,
        out bool building, out bool ready, bool roofs);

    static SolidHit? s_solid;
    static Func<CharacterCold, Vector3>? s_hull;
    static bool s_bound;

    /// <summary>
    /// The game's own tests a bolt's flight makes (internal): the ground and buildings (SolidHits.Hit) and a body's box (CombatSystem.HullHalf).
    /// </summary>
    static void Bind()
    {
        if (s_bound) return;
        s_bound = true;
        try
        {
            if (HarmonyLib.AccessTools.TypeByName("Meitou.Simulation.Combat.SolidHits") is { } hits
                && HarmonyLib.AccessTools.Method(hits, "Hit", [typeof(IWalkability), typeof(Meitou.Simulation.Ragdolls.IRagdollEnvironment), typeof(Vector3), typeof(Vector3),
                    typeof(float), typeof(bool).MakeByRefType(), typeof(bool).MakeByRefType(), typeof(bool)]) is { } hit)
                s_solid = HarmonyLib.AccessTools.MethodDelegate<SolidHit>(hit);
            if (HarmonyLib.AccessTools.Method(typeof(CombatSystem), "HullHalf", [typeof(CharacterCold)]) is { } half)
                s_hull = HarmonyLib.AccessTools.MethodDelegate<Func<CharacterCold, Vector3>>(half);
        }
        catch (Exception e)
        {
            FweMeitouMod.Context?.Log($"laser beams: the game's flight tests are not reachable ({e.GetBaseException().Message}); beams end at the nearest standing character");
        }
    }

    /// <summary>
    /// Each tick after the fights (FweMeitouSystem.SlowWorld): the end of every laser bolt fired since the last tick.
    /// </summary>
    internal static void SimTick(World world)
    {
        if (!Options.Current.Enabled || !Options.Current.LaserBeams || world.SystemOf<CombatSystem>() is not { } combat) return;
        var bolts = combat.PublishProjectiles();
        if (bolts.Count == 0) return;
        Bind();
        int newest = s_newestBolt;
        foreach (var p in bolts)
        {
            if (p.Id <= s_newestBolt) continue;
            newest = Math.Max(newest, p.Id);
            if (p.Stuck || !IsLaser(p.Mesh) || EndOf(world, combat, p) is not { } end) continue;
            SimEnds[p.Id] = end;
            EndsFound++;
        }
        s_newestBolt = newest;
        if (SimEnds.Count > 256)
            foreach (var id in SimEnds.Keys)
                if (id < newest - 256) SimEnds.TryRemove(id, out _);
    }

    /// <summary>
    /// Where a bolt flying straight on from <paramref name="p"/> ends within <see cref="SolidReach"/>, as the game flies it (ProjectileFlight.Step):
    /// the ground or a wall (SolidHits), or the first body whose box it enters that the game's bolt strikes: one it could be shooting at (an enemy
    /// of the shooter), alive or dead. A friend or a bystander is taken to be missed, as the game's bolt mostly avoids them. Null: no direction.
    /// </summary>
    internal static (Vector3 End, bool Hit)? EndOf(World world, CombatSystem combat, in ProjectileSnapshot p)
    {
        if (p.Direction.LengthSquared() < 1e-6f) return null;
        var dir = Vector3.Normalize(p.Direction);
        var from = p.Position;
        var seg = dir * SolidReach;
        float best = 1;
        bool hit = false;
        if (s_solid is { } solid)
        {
            float g = solid(world.Walkability, combat.Buildings, from, seg, 5f, out _, out bool ready, false);
            if (ready && g >= 0) (best, hit) = (g, true);
        }

        var table = world.Characters;
        var prev = table.Previous;
        int shooter = !p.Shooter.IsNone && table.TryResolveNext(p.Shooter, out int s) ? s : -1;
        var shooterCold = shooter >= 0 ? table.Cold(shooter) : null;
        if (s_hull is { } hullOf)
            for (int o = 0; o < table.HighWater; o++)
            {
                if (o == shooter || !prev[o].Alive) continue;
                var rel = prev[o].Position - from;
                float along = Vector3.Dot(rel, dir);
                if (along < -60 || along > SolidReach * best + 60) continue;
                var side = rel - dir * along;
                if (side.X * side.X + side.Z * side.Z > 60 * 60) continue;
                if (table.Cold(o) is not { } oc || !oc.CarriedBy.IsNone || oc.Race is null || oc.Medical is null) continue;
                if (shooterCold is not null && !Meitou.Simulation.Bodies.CharacterFacts.RegardsEnemy(world, combat.Memory, combat.Relations, shooter, shooterCold, o, oc, disguise: true)) continue;
                if (HitHull(from, seg, prev[o].Position, hullOf(oc), out float t) && t < best) (best, hit) = (t, true);
            }

        return (from + seg * best, hit);
    }

    /// <summary>
    /// Where a segment enters a body's box (feet at the bottom middle, <paramref name="half"/> its half size; height twice half.Y), as a share of the
    /// segment: Meitou's CombatSystem.HitHull.
    /// </summary>
    internal static bool HitHull(Vector3 from, Vector3 seg, Vector3 feet, Vector3 half, out float t)
    {
        float t0 = 0, t1 = 1;
        t = 0;
        if (!Slab(from.X, seg.X, feet.X - half.X, feet.X + half.X, ref t0, ref t1)) return false;
        if (!Slab(from.Y, seg.Y, feet.Y, feet.Y + 2 * half.Y, ref t0, ref t1)) return false;
        if (!Slab(from.Z, seg.Z, feet.Z - half.Z, feet.Z + half.Z, ref t0, ref t1)) return false;
        t = t0;
        return true;
    }

    static bool Slab(float o, float d, float lo, float hi, ref float t0, ref float t1)
    {
        if (MathF.Abs(d) < 1e-8f) return o >= lo && o <= hi;
        float a = (lo - o) / d, b = (hi - o) / d;
        if (a > b) (a, b) = (b, a);
        t0 = MathF.Max(t0, a);
        t1 = MathF.Min(t1, b);
        return t0 <= t1;
    }
}
