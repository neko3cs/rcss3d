using Rcss3d.Agent.Model;

namespace Rcss3d.Agent.Skill;

/// <summary>
/// キーフレーム 1 枚。<see cref="Duration"/> 秒かけて <see cref="Targets"/>（deg・内部表現）へ線形に到達する。
/// 記載のない関節は前スロットの目標を維持する。
/// </summary>
public sealed record KeyframeSlot
{
    /// <summary>スロットを作成する。</summary>
    /// <param name="duration">所要時間（s、正の有限値）。</param>
    /// <param name="targets">関節名 → 目標角（deg・内部表現、有限値）。</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="duration"/> が正の有限値でない。</exception>
    /// <exception cref="ArgumentException"><paramref name="targets"/> に非有限値が含まれる。</exception>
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

    /// <summary>スロットの所要時間（s）。</summary>
    public double Duration { get; }

    /// <summary>関節名 → 目標角（deg・内部表現）。</summary>
    public IReadOnlyDictionary<string, double> Targets { get; }
}

/// <summary>
/// キーフレーム（スロット）モーション再生器（FCP <c>Slot_Engine.py</c> 準拠）。各スロットは開始時の角度
/// （初回は実測角、以降は前スロットの目標）から目標へ <see cref="WorldModel.ServerTime"/> 基準で線形補間する。
/// FCP 同様、指令は次サイクルで効くため目標は 1 制御ステップ先で評価し、1 サイクルで越えるスロット境界は高々 1 つ
/// （20 ms のスロットも最低 1 回は指令される）。角度は内部表現で、ここでは対称反転しない。
/// </summary>
public sealed class KeyframeSkill : ISkill
{
    /// <summary>サーバーの制御周期（s）。目標はこの時間だけ先で評価する。</summary>
    public const double StepTime = 0.02;

    /// <summary>サーバー時刻の減算で生じる IEEE-754 誤差の許容値（例: 12.34 - 12.32 = 0.019999…）。</summary>
    private const double TimeEpsilon = 1e-6;

    /// <summary>
    /// 既定の追従ゲイン（(rad/s)/deg）。FCP の直接制御は約 0.87（1 ステップ）相当。0.70 で FCP 起き上がり
    /// キーフレームが想定する勢いを出しつつ減衰を保つ。
    /// </summary>
    public const double DefaultGain = 0.70;

    /// <summary>再生するスロット列。</summary>
    private readonly IReadOnlyList<KeyframeSlot> _slots;

    /// <summary>出力に付与する P ゲイン（<c>null</c> ならコントローラ既定）。</summary>
    private readonly double? _gain;

    /// <summary>現在スロット開始時点の各関節角（deg・内部表現）。補間の起点。</summary>
    private readonly Dictionary<string, double> _slotStart = [];

    /// <summary>再生を開始済みか。</summary>
    private bool _started;

    /// <summary>最終スロットの目標に到達したか。</summary>
    private bool _finished;

    /// <summary>再生中のスロット番号。</summary>
    private int _slotIndex;

    /// <summary>現在スロットの開始サーバー時刻（s）。</summary>
    private double _slotStartTime;

    /// <summary>キーフレームスキルを作成する。</summary>
    /// <param name="name">スキル名（空不可）。</param>
    /// <param name="slots">再生するスロット列（1 件以上）。</param>
    /// <param name="gain">P ゲイン（(rad/s)/deg）。<c>null</c> ならコントローラ既定。</param>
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

    /// <summary>スキル名。</summary>
    public string Name { get; }

    /// <summary>常に <c>false</c>（完了まで中断不可）。</summary>
    public bool Interruptible => false;

    /// <summary>再生するスロット列。</summary>
    public IReadOnlyList<KeyframeSlot> Slots => _slots;

    /// <summary>再生中のスロット番号（デバッグ・描画用）。</summary>
    public int SlotIndex => _slotIndex;

    /// <summary>常に実行可能。</summary>
    public bool IsReady(WorldModel world, BodyModel body) => true;

    /// <summary>現在時刻に対応する補間済み目標角を返す。</summary>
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

    /// <summary>最終スロットまで再生し終えたか。</summary>
    public bool IsFinished() => _finished;

    /// <summary>先頭スロットから再生し直せる状態に戻す。</summary>
    public void Reset()
    {
        _started = false;
        _finished = false;
        _slotIndex = 0;
        _slotStart.Clear();
    }

    /// <summary>再生を開始し、各関節の補間起点を実測角で初期化する。</summary>
    private void Start(double now, BodyModel body)
    {
        _started = true;
        _slotStartTime = now;
        foreach (var joint in _slots.SelectMany(s => s.Targets.Keys).Distinct())
        {
            // 未知覚の関節は補間できないため、最初の目標角を起点にする。
            _slotStart[joint] = body.CurrentAngles.TryGetValue(joint, out var angle)
                ? angle
                : _slots.First(s => s.Targets.ContainsKey(joint)).Targets[joint];
        }
    }

    /// <summary>完了したスロットの目標を次スロットの補間起点として確定する。</summary>
    private void CommitSlot(KeyframeSlot slot)
    {
        foreach (var (joint, goal) in slot.Targets)
        {
            _slotStart[joint] = goal;
        }
    }
}
