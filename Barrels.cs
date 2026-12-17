using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data.Characters;
using Meitou.Modding;
using Meitou.Simulation;

namespace FweMeitou;

/// <summary>
/// 1.4: the gatling laser's and the minigun's barrels spin (tester report 2026-12-17: "its own animation for rotating barrels"). The original ships
/// each gun whole (FO4GatlingLaser.mesh, FO4Minigun.mesh) and split in two, the receiver and the barrel cluster (<c>*Receiver.mesh</c> and
/// <c>*Rotor.mesh</c>: together exactly the whole, every vertex; the rotor moved by <see cref="Guns"/>' offset and turning about its own y, the
/// barrels' axis; measured 2026-12-17). When a look is built, a heavy gun's whole mesh becomes its receiver plus its rotor (the same record,
/// point and showing); when the rotor's part is attached its place on the bone is kept, and each drawn frame the rotor is turned about its axis
/// in front of that place. It spins up as the gun fires, for any character carrying one, and runs down after the last shot.
/// </summary>
internal static class Barrels
{
    /// <summary>
    /// The guns: CROSSBOW record, whole mesh, receiver, rotor, the rotor's place in the whole gun (mesh units), and its top speed (turns a second).
    /// </summary>
    internal static readonly (string Record, string Whole, string Receiver, string Rotor, Vector3 Offset, float Speed)[] Guns =
    [
        ("110-FO4HeavyWeapons.mod", "FO4GatlingLaser.mesh", "FO4GatlingLaserReceiver.mesh", "FO4GatlingLaserRotor.mesh", new Vector3(0.8552f, 3.1317f, -0.0011f), 2.5f),
        ("100-FO4HeavyWeapons.mod", "FO4Minigun.mesh", "FO4MinigunReceiver.mesh", "FO4MinigunRotor.mesh", new Vector3(0.1462f, 5.0614f, -1.2267f), 3.5f),
    ];

    /// <summary>
    /// Seconds to full speed from a standstill while firing, and from full speed to a stop after the last shot.
    /// </summary>
    internal const float SpinUp = 0.5f, RunDown = 1.6f;

    /// <summary>
    /// A shot keeps the barrels driven this long after it.
    /// </summary>
    internal const double Driven = 0.35;

    internal static volatile bool On;
    internal static bool Ready;
    internal static string Note = "not checked";

    /// <summary>
    /// Looks split, rotor parts attached, frames a rotor was turned (the status line).
    /// </summary>
    internal static long Split, Attached, Turned;

    /// <summary>
    /// Whether the original's folder has both halves of both guns.
    /// </summary>
    internal static void Load(string? folder)
    {
        if (folder is null) { Note = "off: the original's folder was not found"; return; }
        var missing = Guns.SelectMany(g => new[] { g.Receiver, g.Rotor }).Where(f => !File.Exists(Path.Combine(folder, f))).ToList();
        Ready = missing.Count == 0;
        Note = Ready ? "the gatling laser's and the minigun's" : "off: missing " + string.Join(", ", missing);
    }

    /// <summary>
    /// After a look is built: each heavy gun's whole mesh becomes its receiver, with its rotor beside it.
    /// </summary>
    public static void BuildPostfix(CharacterAppearance __result)
    {
        if (!On || __result is null || !Options.Current.Enabled || !Options.Current.SpinningBarrels) return;
        try
        {
            var parts = __result.Parts;
            for (int i = parts.Count - 1; i >= 0; i--)
            {
                var part = parts[i];
                if (part.Field != "mesh" || GunOf(part.Record.StringId) is not { } gun) continue;
                if (!part.Mesh.EndsWith(gun.Whole, StringComparison.OrdinalIgnoreCase)) continue;
                string folder = part.Mesh[..^gun.Whole.Length];
                parts[i] = part with { Mesh = folder + gun.Receiver };
                parts.Insert(i + 1, part with { Mesh = folder + gun.Rotor, Local = Matrix4x4.CreateTranslation(gun.Offset) * (part.Local ?? Matrix4x4.Identity) });
                Interlocked.Increment(ref Split);
            }
        }
        catch (Exception e)
        {
            On = false;
            FweMeitouMod.Context?.LogError($"spinning barrels switched off: {e.GetType().Name}: {e.Message}");
        }
    }

    static (string Record, string Whole, string Receiver, string Rotor, Vector3 Offset, float Speed)? GunOf(string record)
    {
        foreach (var g in Guns)
            if (g.Record == record) return g;
        return null;
    }

    /// <summary>
    /// A rotor part: Meitou's AssetPart, its place on the bone, its gun's top speed.
    /// </summary>
    sealed class Rotor(object part, Matrix4x4 place, float speed)
    {
        public readonly object Part = part;
        public readonly Matrix4x4 Place = place;
        public readonly float Speed = speed;
        public float Written = float.NaN;
    }

    static readonly ConditionalWeakTable<CharacterAppearance, List<Rotor>> s_rotors = new();
    static System.Reflection.FieldInfo? s_offset;

    /// <summary>
    /// After a part is attached: a rotor's place is kept (Harmony matches the parameters by name; <paramref name="ap"/> is Meitou's AssetPart).
    /// </summary>
    internal static void AttachPostfix(object ap, CharacterAppearance c, CharacterPart part)
    {
        if (!On || GunOf(part.Record.StringId) is not { } gun || !part.Mesh.EndsWith(gun.Rotor, StringComparison.OrdinalIgnoreCase)) return;
        if ((s_offset ??= ap.GetType().GetField("Offset")) is not { } field || field.FieldType != typeof(Matrix4x4)) return;
        var list = s_rotors.GetValue(c, _ => []);
        lock (list)
        {
            list.RemoveAll(r => ReferenceEquals(r.Part, ap));
            list.Add(new Rotor(ap, (Matrix4x4)field.GetValue(ap)!, gun.Speed));
        }
        Interlocked.Increment(ref Attached);
    }

    /// <summary>
    /// Each character's barrels: shots loaded at the last frame, the last shot, the turn and its speed (a share of the top), and the clock.
    /// </summary>
    static readonly ConcurrentDictionary<CharacterId, (int Shots, double Fired, float Angle, float Speed, double At)> s_spin = new();

    /// <summary>
    /// Once a frame on the host's thread: who fired (their loaded shots went down) and how far each one's barrels turned since the last frame.
    /// </summary>
    internal static void Frame(ModFrame frame)
    {
        if (!On || !Options.Current.Enabled || !Options.Current.SpinningBarrels)
        {
            if (!s_spin.IsEmpty) s_spin.Clear();
            return;
        }

        double now = (frame.Snapshot.Tick + Math.Clamp(frame.Alpha, 0, 1)) * GunPose.TickSeconds;
        HashSet<CharacterId>? seen = null;
        foreach (var c in frame.Snapshot.Characters)
        {
            if (c.Appearance is not { } look || !s_rotors.TryGetValue(look, out var rotors)) continue;
            float top;
            lock (rotors) top = rotors.Count > 0 ? rotors[0].Speed : 0;
            (seen ??= []).Add(c.Id);
            if (!s_spin.TryGetValue(c.Id, out var s) || now < s.At - 1) s = (c.CrossbowShots, double.NegativeInfinity, 0, 0, now);
            if (c.CrossbowShots < s.Shots) s.Fired = now;
            s.Shots = c.CrossbowShots;
            (s.Angle, s.Speed) = Step(s.Angle, s.Speed, now - s.Fired < Driven, (float)Math.Clamp(now - s.At, 0, 0.25), top);
            s.At = now;
            s_spin[c.Id] = s;
        }

        if (s_spin.Count > (seen?.Count ?? 0))
            foreach (var id in s_spin.Keys)
                if (seen is null || !seen.Contains(id)) s_spin.TryRemove(id, out _);
    }

    /// <summary>
    /// One frame of a rotor: the speed (a share of the top) rises to 1 over <see cref="SpinUp"/> while driven and falls to 0 over
    /// <see cref="RunDown"/> after; the turn (in turns, 0 to 1) advances by that share of <paramref name="top"/> turns a second.
    /// </summary>
    internal static (float Angle, float Speed) Step(float angle, float speed, bool driven, float dt, float top)
    {
        float target = driven ? 1 : 0;
        speed = target > speed ? Math.Min(target, speed + dt / SpinUp) : Math.Max(target, speed - dt / RunDown);
        angle += speed * top * dt;
        return (angle - MathF.Floor(angle), speed);
    }

    internal static System.Reflection.MethodBase? DrawnTarget() => GunPose.DrawnTarget();

    /// <summary>
    /// When a character is drawn: its rotors turned to its barrels' angle (Meitou reads a part's place each time it poses the character).
    /// </summary>
    internal static void DrawnPostfix(CharacterSnapshot c, ref Meitou.Game.Rendering.Frame.CharacterInstance __result)
    {
        if (!On || s_offset is not { } field || __result.Appearance is not { } look || !s_rotors.TryGetValue(look, out var list)) return;
        float turns = s_spin.TryGetValue(c.Id, out var s) ? s.Angle : 0;
        lock (list)
            foreach (var r in list)
            {
                float angle = turns * MathF.Tau;
                if (r.Written == angle) continue;
                field.SetValue(r.Part, Matrix4x4.CreateRotationY(angle) * r.Place);
                r.Written = angle;
                Interlocked.Increment(ref Turned);
            }
    }

    internal static string Status() => $"spinning barrels {(On && Options.Current.SpinningBarrels ? "on" : "off")} ({Note}): {Split} guns split, {Attached} rotors attached, {Turned} turns drawn, {s_spin.Count} spinning now";
}
