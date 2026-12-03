using Microsoft.ML.OnnxRuntime;
using Rcss3d.Agent.Model;

namespace Rcss3d.Agent.Skill;

/// <summary>
/// 学習済み ONNX 方策による歩行（<c>--walk-onnx</c>）。毎サイクル <see cref="OnnxWalkObservation"/> の観測を入力して
/// 22 関節の行動（[-1, 1]）を推論し、<see cref="OnnxWalkContract"/> に従って論理座標の目標角へ変換する。
/// 目標角は可動範囲でクランプし、<c>JointSymmetry</c> の符号反転は通信層に任せてここでは行わない。
/// 推論結果が非有限値なら、直前の有効な行動を保持して安全側に倒す。
/// ONNX メタデータ <c>base_mode</c> が <c>ik_walk</c> のモデルは残差方策として扱い、解析的 IK 歩行（<see cref="WalkSkill"/>）の
/// 目標角に残差（±<see cref="OnnxWalkContract.ResidualActionScaleDeg"/>°）を加える。観測の位相クロックには、残差モードでは
/// <see cref="WalkSkill.CurrentCyclePhase"/>、通常モードでは <see cref="Reset"/> 後最初の実行からの経過時間 /
/// <see cref="OnnxWalkContract.NeutralPhasePeriod"/> を使う。
/// </summary>
public sealed class OnnxWalkSkill : IWalkSkill, IDisposable
{
    /// <summary>タイプ 4 のつま先関節（契約外のため 0° に固定する）。</summary>
    private static readonly string[] ToeJoints = ["llj7", "rlj7"];

    /// <summary>入力名（割り当てを避けるため使い回す）。</summary>
    private static readonly string[] InputNames = [OnnxWalkContract.InputName];

    /// <summary>出力名（割り当てを避けるため使い回す）。</summary>
    private static readonly string[] OutputNames = [OnnxWalkContract.OutputName];

    /// <summary>推論セッション。</summary>
    private readonly InferenceSession _session;

    /// <summary>観測バッファ（<see cref="_inputs"/> が同じメモリを参照する）。</summary>
    private readonly float[] _observation = new float[OnnxWalkContract.ObservationDimension];

    /// <summary>観測バッファを包む入力テンソル（形状 [1, 観測次元]）。</summary>
    private readonly OrtValue _input;

    /// <summary>入力テンソルの配列（<c>Run</c> 用に使い回す）。</summary>
    private readonly OrtValue[] _inputs;

    /// <summary>推論オプション。</summary>
    private readonly RunOptions _runOptions = new();

    /// <summary>直前の有効な行動（[-1, 1]）。<see cref="Reset"/> で 0（中立姿勢）に戻る。</summary>
    private readonly float[] _lastAction = new float[OnnxWalkContract.ActionDimension];

    /// <summary>残差モードのベースとなる IK 歩行（通常モードでは <c>null</c>。未指定ならロボットタイプの既定で初回実行時に作る）。</summary>
    private WalkSkill? _residualBase;

    /// <summary>外部から与えられた目標指令（正規化済み）。</summary>
    private WalkCommand _target;

    /// <summary>通常モードの位相の基準時刻（<see cref="Reset"/> 後最初の実行時のサーバー時刻。未実行なら <c>null</c>）。</summary>
    private double? _phaseOrigin;

    /// <summary>破棄済みか。</summary>
    private bool _disposed;

    /// <summary>読み込み済みセッションからスキルを作る（<paramref name="session"/> の所有権はこのスキルに移る）。</summary>
    /// <param name="session">推論セッション。</param>
    /// <param name="isResidual">IK 歩行への残差方策か。</param>
    /// <param name="residualBase">残差モードのベース歩行（通常モードでは使わない）。</param>
    private OnnxWalkSkill(InferenceSession session, bool isResidual, WalkSkill? residualBase)
    {
        _session = session;
        _input = OrtValue.CreateTensorValueFromMemory(_observation, [1, OnnxWalkContract.ObservationDimension]);
        _inputs = [_input];
        IsResidual = isResidual;
        _residualBase = isResidual ? residualBase : null;
    }

    /// <summary>スキル名。</summary>
    public string Name => "OnnxWalk";

    /// <summary>常に中断可能。</summary>
    public bool Interruptible => true;

    /// <summary>目標の歩行指令。設定時に非有限値の除去と [-1, 1] へのクランプを行う。</summary>
    public WalkCommand TargetCommand
    {
        get => _target;
        set => _target = value.Normalize();
    }

    /// <summary>推論結果が非有限値・不正な長さ・推論エラーで、直前の行動を保持した回数。</summary>
    public long FallbackCount { get; private set; }

    /// <summary>モデルが IK 歩行への残差方策（ONNX メタデータ <c>base_mode = ik_walk</c>）か。</summary>
    public bool IsResidual { get; }

    /// <summary>直近の観測に詰めた歩行位相（[0, 1)）。</summary>
    public double CurrentPhase { get; private set; }

    /// <summary>
    /// <c>.onnx</c> を読み込んで契約（入力 <c>obs</c> [N, 観測次元]・出力 <c>action</c> [N, 行動次元]、float32）を検証する。
    /// </summary>
    /// <param name="path">ONNX モデルのパス。</param>
    /// <param name="residualBase">
    /// 残差モード（<c>base_mode = ik_walk</c>）のベースにする IK 歩行（<c>--walk-params</c> の反映用）。
    /// <c>null</c> なら初回実行時にロボットタイプの既定パラメータで作る。通常モードのモデルでは使わない。
    /// </param>
    /// <exception cref="OnnxWalkException">ファイルが無い、モデルが壊れている、入出力・メタデータが契約と一致しない。</exception>
    public static OnnxWalkSkill Load(string path, WalkSkill? residualBase = null)
    {
        if (!File.Exists(path))
        {
            throw new OnnxWalkException($"ONNX model not found: {path}");
        }
        InferenceSession session;
        try
        {
            session = new InferenceSession(path);
        }
        catch (OnnxRuntimeException ex)
        {
            throw new OnnxWalkException($"Failed to load ONNX model '{path}': {ex.Message}", ex);
        }
        try
        {
            ValidateContract(session, path);
            var residual = ReadBaseMode(session, path) == OnnxWalkContract.IkWalkBaseMode;
            return new OnnxWalkSkill(session, residual, residualBase);
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    /// <summary>常に実行可能。</summary>
    public bool IsReady(WorldModel world, BodyModel body) => true;

    /// <summary>終了しない（常に <c>false</c>）。</summary>
    public bool IsFinished() => false;

    /// <summary>直前の行動を 0（中立姿勢・残差なし）へ戻し、位相とベース歩行を初期化する（目標指令は保持）。</summary>
    public void Reset()
    {
        Array.Clear(_lastAction);
        _phaseOrigin = null;
        CurrentPhase = 0.0;
        _residualBase?.Reset();
    }

    /// <summary>現在のセンサー値から方策を 1 回推論し、全関節の目標角（deg・論理座標）を返す。</summary>
    public JointTargets Execute(WorldModel world, BodyModel body)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        JointTargets? baseTargets = null;
        if (IsResidual)
        {
            _residualBase ??= new WalkSkill(WalkParameters.ForRobotType(body.Type.TypeId));
            _residualBase.TargetCommand = _target;
            baseTargets = _residualBase.Execute(world, body);
            CurrentPhase = _residualBase.CurrentCyclePhase;
        }
        else
        {
            CurrentPhase = NeutralPhase(world.ServerTime);
        }
        OnnxWalkObservation.Fill(_observation, body, _target, CurrentPhase);
        Infer();

        // ゲインは学習時（Python `agent_client`）と同じ契約値に固定する（残差モードでも IK 歩行パラメータの Gain は使わない）。
        var targets = new JointTargets { Gain = OnnxWalkContract.ActionGain };
        var degrees = OnnxWalkContract.ToTargets(_lastAction, baseTargets, IsResidual);
        var names = OnnxWalkContract.JointNames;
        for (var i = 0; i < names.Count; i++)
        {
            targets[names[i]] = body.Type.FindJoint(names[i])?.Clamp(degrees[i]) ?? degrees[i];
        }
        foreach (var toe in ToeJoints)
        {
            if (body.Type.FindJoint(toe) is not null)
            {
                targets[toe] = 0.0;
            }
        }
        return targets;
    }

    /// <summary>推論セッションを破棄する。</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _input.Dispose();
        _runOptions.Dispose();
        _session.Dispose();
    }

    /// <summary>
    /// 推論して <see cref="_lastAction"/> を更新する。出力が非有限・不正な長さ、または推論エラーなら更新せず
    /// <see cref="FallbackCount"/> を増やす。有効な出力は [-1, 1] にクランプする。
    /// </summary>
    private void Infer()
    {
        try
        {
            using var outputs = _session.Run(_runOptions, InputNames, _inputs, OutputNames);
            var action = outputs[0].GetTensorDataAsSpan<float>();
            if (action.Length != OnnxWalkContract.ActionDimension || !AllFinite(action))
            {
                FallbackCount++;
                return;
            }
            for (var i = 0; i < action.Length; i++)
            {
                _lastAction[i] = Math.Clamp(action[i], -1f, 1f);
            }
        }
        catch (OnnxRuntimeException)
        {
            FallbackCount++;
        }
    }

    /// <summary>
    /// 通常モードの位相: <see cref="Reset"/> 後最初の実行時刻を 0 とし、経過時間を <see cref="OnnxWalkContract.NeutralPhasePeriod"/> で割った余り
    /// （Python の <c>Rcss3dWalkEnv</c> と同じく経過時間は 1 µs に丸める）。時刻が非有限なら直前の位相を保つ。
    /// </summary>
    private double NeutralPhase(double serverTime)
    {
        if (!double.IsFinite(serverTime))
        {
            return CurrentPhase;
        }
        _phaseOrigin ??= serverTime;
        var elapsed = Math.Round(Math.Max(0.0, serverTime - _phaseOrigin.Value), 6);
        return (elapsed / OnnxWalkContract.NeutralPhasePeriod) % 1.0;
    }

    /// <summary>ONNX メタデータの <c>base_mode</c> を読む（無ければ <c>neutral</c>）。</summary>
    /// <exception cref="OnnxWalkException">未知の <c>base_mode</c>。</exception>
    private static string ReadBaseMode(InferenceSession session, string path)
    {
        if (!session.ModelMetadata.CustomMetadataMap.TryGetValue(OnnxWalkContract.BaseModeKey, out var mode))
        {
            return OnnxWalkContract.NeutralBaseMode;
        }
        return mode is OnnxWalkContract.NeutralBaseMode or OnnxWalkContract.IkWalkBaseMode
            ? mode
            : throw new OnnxWalkException($"ONNX model '{path}' has unknown metadata {OnnxWalkContract.BaseModeKey}='{mode}' (expected '{OnnxWalkContract.NeutralBaseMode}' or '{OnnxWalkContract.IkWalkBaseMode}').");
    }

    /// <summary>全要素が有限か。</summary>
    private static bool AllFinite(ReadOnlySpan<float> values)
    {
        foreach (var value in values)
        {
            if (!float.IsFinite(value))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>入出力の名前・要素型・形状が契約どおりか検証する（バッチ次元は動的または 1）。</summary>
    private static void ValidateContract(InferenceSession session, string path)
    {
        CheckTensor(session.InputMetadata, OnnxWalkContract.InputName, OnnxWalkContract.ObservationDimension, path);
        CheckTensor(session.OutputMetadata, OnnxWalkContract.OutputName, OnnxWalkContract.ActionDimension, path);
    }

    /// <summary>名前付きテンソルが float32 の [バッチ, <paramref name="width"/>] か検証する。</summary>
    private static void CheckTensor(IReadOnlyDictionary<string, NodeMetadata> metadata, string name, int width, string path)
    {
        if (!metadata.TryGetValue(name, out var node))
        {
            throw new OnnxWalkException($"ONNX model '{path}' has no tensor named '{name}' (found: {string.Join(", ", metadata.Keys)}).");
        }
        if (!node.IsTensor)
        {
            throw new OnnxWalkException($"ONNX node '{name}' in '{path}' must be a tensor.");
        }
        var dims = node.Dimensions;
        if (node.ElementType != typeof(float) || dims.Length != 2 || dims[1] != width || (dims[0] != 1 && dims[0] >= 0))
        {
            throw new OnnxWalkException(
                $"ONNX tensor '{name}' in '{path}' must be float32 [batch, {width}] (got {node.ElementType.Name} [{string.Join(", ", dims)}]).");
        }
    }
}
