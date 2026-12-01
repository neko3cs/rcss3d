using Rcss3d.Agent.Model;

namespace Rcss3d.Agent.Skill;

/// <summary>
/// One keyframe: reach <see cref="Targets"/> (deg, internal convention) linearly over <see cref="Duration"/> seconds.
/// Joints not listed keep the target of the previous slot.
/// </summary>
public sealed record KeyframeSlot
{
    public KeyframeSlot(double duration, IReadOnlyDictionary<string, double> targets)
    {
        if (!double.IsFinite(duration) || duration <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(duration), duration, "Slot duration must be a positive finite number of seconds.");
        }
        if (targets.Values.Any(v => !double.IsFinite(v)))
        {
            throw new ArgumentException("Slot targets must be finite.", nameof(targets));
        }
        Duration = duration;
        Targets = targets;
    }

    public double Duration { get; }

    public IReadOnlyDictionary<string, double> Targets { get; }
}

/// <summary>
/// Keyframe (slot) motion player (FCP <c>Slot_Engine.py</c>). Each slot interpolates linearly from the angles at
/// the start of the slot (the measured angles for the first slot, the previous slot's targets afterwards) to the
/// slot targets, timed by <see cref="WorldModel.ServerTime"/>. Like FCP, the target is evaluated one control step
/// ahead (the command takes effect in the next cycle) and at most one slot boundary is crossed per cycle, so even
/// 20 ms slots are issued at least once. Angles are in the internal convention; no symmetry flip happens here.
/// </summary>
public sealed class KeyframeSkill : ISkill
{
    /// <summary>Server control step (s); targets are evaluated this far ahead.</summary>
    public const double StepTime = 0.02;

    /// <summary>Tolerance for floating-point server-time subtraction (e.g. 12.34 - 12.32 = 0.019999…).</summary>
    private const double TimeEpsilon = 1e-6;

    /// <summary>
    /// Default tracking gain ((rad/s)/deg). FCP direct control uses ~0.87 (1 step); 0.70 delivers the
    /// momentum FCP get-up keyframes expect while staying damped.
    /// </summary>
    public const double DefaultGain = 0.70;

    private readonly IReadOnlyList<KeyframeSlot> _slots;
    private readonly double? _gain;
    private readonly Dictionary<string, double> _slotStart = [];
    private bool _started;
    private bool _finished;
    private int _slotIndex;
    private double _slotStartTime;

    public KeyframeSkill(string name, IReadOnlyList<KeyframeSlot> slots, double? gain = DefaultGain)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (slots.Count == 0)
        {
            throw new ArgumentException("At least one slot is required.", nameof(slots));
        }
        Name = name;
        _slots = slots;
        _gain = gain;
    }

    public string Name { get; }

    public bool Interruptible => false;

    public IReadOnlyList<KeyframeSlot> Slots => _slots;

    /// <summary>Index of the slot being played (for debugging/drawing).</summary>
    public int SlotIndex => _slotIndex;

    public bool IsReady(WorldModel world, BodyModel body) => true;

    public JointTargets Execute(WorldModel world, BodyModel body)
    {
        var now = world.ServerTime;
        if (!_started)
        {
            Start(now, body);
        }

        var slot = _slots[_slotIndex];
        var elapsed = now - _slotStartTime;
        if (!_finished && elapsed + TimeEpsilon >= slot.Duration && _slotIndex + 1 < _slots.Count)
        {
            CommitSlot(slot);
            _slotIndex++;
            _slotStartTime = now;
            elapsed = 0.0;
            slot = _slots[_slotIndex];
        }

        var progress = _finished ? 1.0 : Math.Clamp((elapsed + StepTime) / slot.Duration, 0.0, 1.0);
        if (elapsed + StepTime + TimeEpsilon >= slot.Duration && _slotIndex + 1 == _slots.Count)
        {
            progress = 1.0;
            _finished = true;
        }

        var targets = new JointTargets { Gain = _gain };
        foreach (var (joint, start) in _slotStart)
        {
            targets[joint] = slot.Targets.TryGetValue(joint, out var goal) ? start + (goal - start) * progress : start;
        }
        return targets;
    }

    public bool IsFinished() => _finished;

    public void Reset()
    {
        _started = false;
        _finished = false;
        _slotIndex = 0;
        _slotStart.Clear();
    }

    private void Start(double now, BodyModel body)
    {
        _started = true;
        _slotStartTime = now;
        foreach (var joint in _slots.SelectMany(s => s.Targets.Keys).Distinct())
        {
            // Unperceived joints start at their first target (no interpolation possible).
            _slotStart[joint] = body.CurrentAngles.TryGetValue(joint, out var angle)
                ? angle
                : _slots.First(s => s.Targets.ContainsKey(joint)).Targets[joint];
        }
    }

    private void CommitSlot(KeyframeSlot slot)
    {
        foreach (var (joint, goal) in slot.Targets)
        {
            _slotStart[joint] = goal;
        }
    }
}
