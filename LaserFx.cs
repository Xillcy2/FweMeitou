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
/// moment. Display only, on the host thread (the projectile and hit feeds and the frame): the simulation and the saves never see it. The
/// original's laser shot sound is inside its DLL, not a loose file, so there is none (the guns keep the crossbow's sound the data gives them).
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
        Width = 1.4f,
        EndWidth = 0.5f,
        Seconds = 0.22f,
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
                    break;
                // Its end: where it stuck, struck a body or ran out (a stuck bolt cleared later, at speed 0, ended when it stuck).
                case ProjectileChange.Landed or ProjectileChange.Gone
                    when s_flying.Remove(e.Id) || IsLaser(e.Mesh) && (e.Change == ProjectileChange.Landed || e.Speed > 0):
                    c.StopTrail(EffectAnchor.Projectile(e.Id));
                    s_recent[e.Id] = s_clock;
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

    static void Flash(Vector3 at, float intensity, float radius, double seconds) =>
        s_flashes.Add((at, intensity, radius, s_clock, s_clock + seconds));

    /// <summary>
    /// Once a frame: the flashes fade, ended ones go, and what was gone long ago is forgotten. A new world forgets all.
    /// </summary>
    internal static void Frame(ModFrame frame, ModContext c)
    {
        s_clock += frame.Seconds;
        if (frame.WorldNumber != s_world)
        {
            s_world = frame.WorldNumber;
            s_flying.Clear();
            s_recent.Clear();
            s_flashes.Clear();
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

    internal static string Status() => $"laser beams {(Options.Current.LaserBeams ? "on" : "off")}: {Beams} beams of {Bolts} bolts seen, {Glows} of {BoltHits} bolt hits glowed, {s_flying.Count} in flight";
}
