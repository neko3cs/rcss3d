using System.Numerics;
using Rcss3d.Agent.Communication;

namespace Rcss3d.Agent.Model;

/// <summary>
/// 意思決定層とスキル層が共有する世界状態。時刻・試合状態に加え、自己位置（F-07）・ボール状態と軌道予測（F-06・F-08）・
/// 他選手の位置（F-16 の障害物）・味方の発話で共有された位置／転倒状態／ボール位置（F-14）を保持する。
/// 位置はすべて自チーム基準のフィールド座標（自陣ゴールが −x）。
/// </summary>
/// <param name="localizer">自己位置推定器。<c>null</c> なら <see cref="LandmarkLocalizer"/>。</param>
/// <param name="teamName">自チーム名（他選手の敵味方判定に使う）。<c>null</c> なら全員を相手とみなす。</param>
public sealed class WorldModel(ILocalizer? localizer = null, string? teamName = null)
{
    /// <summary>この時間（s）以内に観測したボールを「新しい」とみなす（視覚 60ms 周期の 4 回分程度）。</summary>
    public const double BallFreshSeconds = 0.25;

    /// <summary>ボール信頼度が 1/e になる時間（s）。</summary>
    public const double BallConfidenceTimeConstant = 1.0;

    /// <summary>この時間（s）を超えて未観測のボール推定は失効させる。</summary>
    public const double BallTimeoutSeconds = 3.0;

    /// <summary>この時間（s）を超えて未観測の他選手は失効させる。</summary>
    public const double PlayerTimeoutSeconds = 3.0;

    /// <summary>
    /// 味方から聞いたボール位置をこの時間（s）以内なら有効とみなす。発話の時分割（22 サイクル = 0.44 s）で
    /// 同じ味方から 2 回程度届く長さ。
    /// </summary>
    public const double TeamBallFreshSeconds = 1.0;

    /// <summary>自己位置推定器。</summary>
    private readonly ILocalizer _localizer = localizer ?? new LandmarkLocalizer();

    /// <summary>観測済みで失効していない他選手。</summary>
    private readonly List<PlayerState> _otherPlayers = [];

    /// <summary>ボール軌道予測器（F-08）。</summary>
    private readonly BallPredictor _ballPredictor = new();

    /// <summary>このサイクルの視覚で観測した味方の背番号（聴覚より視覚の位置を優先するため）。</summary>
    private readonly HashSet<int> _teammatesSeenThisCycle = [];

    /// <summary>自己位置を最後に更新（予測・推定・リセット）したサーバー時刻（s）。</summary>
    private double? _lastPoseTime;

    /// <summary>サーバー時刻（s、<c>time now</c>）。</summary>
    public double ServerTime { get; private set; }

    /// <summary>試合時間（s、<c>GS t</c>）。</summary>
    public double GameTime { get; private set; }

    /// <summary>現在のプレイモード（例: <c>BeforeKickOff</c>）。</summary>
    public string PlayMode { get; private set; } = "Unknown";

    /// <summary>自チームのサイド。</summary>
    public TeamSide Side { get; private set; } = TeamSide.Unknown;

    /// <summary>サーバーが割り当てた背番号（未受信なら <c>null</c>）。</summary>
    public int? Unum { get; private set; }

    /// <summary>左チームの得点。</summary>
    public int ScoreLeft { get; private set; }

    /// <summary>右チームの得点。</summary>
    public int ScoreRight { get; private set; }

    /// <summary>最後に視覚情報を受信したサーバー時刻（s）。未受信なら <c>null</c>。</summary>
    public double? LastVisionTime { get; private set; }

    /// <summary>推定した自己位置（胴体、自チーム基準）。</summary>
    public Pose3D SelfPose { get; private set; } = Pose3D.Unknown;

    /// <summary>推定したボール状態。</summary>
    public BallState Ball { get; private set; } = BallState.Unknown;

    /// <summary>自チーム名（<c>null</c> なら未設定）。</summary>
    public string? TeamName { get; } = teamName;

    /// <summary>味方の発話で最後に共有されたボール位置（m）。未受信なら <c>null</c>。</summary>
    public Vector2? TeamBallPosition { get; private set; }

    /// <summary><see cref="TeamBallPosition"/> を受信したサーバー時刻（s）。未受信なら <c>null</c>。</summary>
    public double? TeamBallTime { get; private set; }

    /// <summary><see cref="TeamBallPosition"/> を共有した味方の背番号。未受信なら <c>null</c>。</summary>
    public int? TeamBallSender { get; private set; }

    /// <summary>味方から聞いたボール位置が <see cref="TeamBallFreshSeconds"/> 以内に受信したものか。</summary>
    public bool IsTeamBallFresh => TeamBallPosition is not null && TeamBallTime is { } t && ServerTime - t <= TeamBallFreshSeconds;

    /// <summary>
    /// 意思決定に使うボールの水平位置（m）。自分の視覚が新しければ現在時刻へ補間した位置、
    /// 古い・未観測なら味方から聞いた新しいボール位置、どちらも無ければ <c>null</c>。
    /// </summary>
    public Vector2? BallPositionEstimate =>
        IsOwnBallUsable ? Ball.EstimatedPosition : IsTeamBallFresh ? TeamBallPosition : null;

    /// <summary><see cref="BallPositionEstimate"/> が味方から聞いた位置か（自分の視覚が古い・未観測で、味方の情報が新しい）。</summary>
    public bool IsBallFromTeam => !IsOwnBallUsable && IsTeamBallFresh;

    /// <summary>自分の視覚によるボール推定が新しく、フィールド座標を持つか。</summary>
    private bool IsOwnBallUsable => IsBallFresh && Ball.EstimatedPosition is not null;

    /// <summary>観測済みで失効していない他選手（味方・相手の両方。自機自身の観測は含まない）。</summary>
    public IReadOnlyList<PlayerState> OtherPlayers => _otherPlayers;

    /// <summary><see cref="OtherPlayers"/> のうち自チームの選手。</summary>
    public IReadOnlyList<PlayerState> Teammates => [.. _otherPlayers.Where(p => p.IsTeammate)];

    /// <summary><see cref="OtherPlayers"/> のうち相手チーム（またはチーム不明）の選手。</summary>
    public IReadOnlyList<PlayerState> Opponents => [.. _otherPlayers.Where(p => !p.IsTeammate)];

    /// <summary>最終観測からの経過時間（s）。未観測なら <c>null</c>。</summary>
    public double? BallAge => Ball.LastSeenTime is { } seen ? ServerTime - seen : null;

    /// <summary>ボールを最近（<see cref="BallFreshSeconds"/> 以内に）観測したか。</summary>
    public bool IsBallFresh => Ball.IsKnown && BallAge <= BallFreshSeconds;

    /// <summary><c>beam</c> が受理されるプレイモードか（仕様 §1.5）。</summary>
    public bool IsBeamable => PlayMode is "BeforeKickOff" or "Goal_Left" or "Goal_Right";

    /// <summary>知覚情報で世界状態を更新する。フレームに含まれない項目は前回値を維持する。</summary>
    public void Update(Perception perception, BodyModel body)
    {
        if (perception.ServerTime is { } now)
        {
            ServerTime = now;
        }
        if (perception.GameState is { } gs)
        {
            GameTime = gs.GameTime ?? GameTime;
            var previousMode = PlayMode;
            PlayMode = gs.PlayMode ?? PlayMode;
            if (PlayMode != previousMode)
            {
                // キックオフ・セットプレーではボールが再配置されるため、軌道と味方から聞いた位置を捨てる。
                _ballPredictor.Reset();
                TeamBallPosition = null;
                TeamBallTime = null;
                TeamBallSender = null;
            }
            Side = gs.Side ?? Side;
            Unum = gs.Unum ?? Unum;
            ScoreLeft = gs.ScoreLeft ?? ScoreLeft;
            ScoreRight = gs.ScoreRight ?? ScoreRight;
        }
        if (perception.HasVision)
        {
            LastVisionTime = ServerTime;
        }

        UpdateSelfPose(perception.VisionObjects, body);
        UpdateBall(perception.VisionObjects, body);
        UpdatePlayers(perception.VisionObjects, body);
        UpdateFromTeam(perception.HeardMessages);
    }

    /// <summary>
    /// 自己位置を既知の姿勢（<c>beam</c> 先など、自チーム基準）にリセットする。
    /// </summary>
    /// <param name="x">x（m）。</param>
    /// <param name="y">y（m）。</param>
    /// <param name="yawDeg">向き（deg）。</param>
    /// <param name="z">胴体の高さ（m）。</param>
    /// <param name="confidence">リセット後の信頼度（beam ノイズ 0.05 m / 10° を考慮し既定 0.5）。</param>
    public void ResetPose(double x, double y, double yawDeg, double z, double confidence = 0.5)
    {
        SelfPose = new Pose3D(new Vector3((float)x, (float)y, (float)z), Pose3D.NormalizeDeg(yawDeg), true, confidence);
        _lastPoseTime = ServerTime;
        _ballPredictor.Reset(); // 以前のボール観測は古い自己位置で変換したものなので軌道を引き継がない
    }

    /// <summary>ジャイロで予測し、視覚があればランドマークで補正する。</summary>
    private void UpdateSelfPose(VisionObservation? vision, BodyModel body)
    {
        var elapsed = _lastPoseTime is { } last ? ServerTime - last : 0.0;
        var pose = _localizer.Predict(SelfPose, body, elapsed);
        if (vision is not null)
        {
            pose = _localizer.EstimatePose(vision.Landmarks, body, Side, pose);
        }
        SelfPose = pose;
        _lastPoseTime = ServerTime;
    }

    /// <summary>
    /// ボールの観測を各座標系へ変換して記録し、フィールド座標が得られれば軌道予測器（F-08）へ渡す。
    /// 未観測なら信頼度を減衰・失効させ、視覚の無いサイクルは予測器で現在時刻の位置と速度を補間する。
    /// </summary>
    private void UpdateBall(VisionObservation? vision, BodyModel body)
    {
        if (vision?.Ball is { } polar)
        {
            var camera = polar.ToCartesian();
            var torso = Vector3.Transform(camera, body.CameraToTorso);
            var level = Vector3.Transform(torso, body.TorsoToLevel);
            Vector3? field = SelfPose.HasEstimate ? SelfPose.LevelToField(level) : null;
            if (field is { } f)
            {
                _ballPredictor.AddObservation(ServerTime, new Vector2(f.X, f.Y));
            }
            else
            {
                _ballPredictor.Reset();
            }
            Ball = new BallState
            {
                IsKnown = true,
                IsVisible = true,
                CameraPosition = camera,
                TorsoPosition = torso,
                FieldPosition = field,
                LastSeenTime = ServerTime,
                Confidence = 1.0,
                Velocity = _ballPredictor.VelocityAt(ServerTime),
                EstimatedPosition = _ballPredictor.PredictAt(ServerTime),
            };
            return;
        }
        if (!Ball.IsKnown || BallAge is not { } age)
        {
            return;
        }
        if (age > BallTimeoutSeconds)
        {
            _ballPredictor.Reset();
            Ball = Ball with { IsKnown = false, IsVisible = false, Confidence = 0.0, Velocity = Vector2.Zero, EstimatedPosition = null };
            return;
        }
        Ball = Ball with
        {
            IsVisible = Ball.IsVisible && vision is null,
            Confidence = Math.Exp(-Math.Max(0.0, age) / BallConfidenceTimeConstant), // 時刻の巻き戻りで 1 を超えないように
            Velocity = _ballPredictor.VelocityAt(ServerTime),
            EstimatedPosition = _ballPredictor.PredictAt(ServerTime),
        };
    }

    /// <summary>
    /// 失効した他選手を除き、視覚に写った選手の代表点をフィールド座標へ変換して記録する。
    /// 自己位置が未推定のサイクルはフィールド座標を算出できないため観測を捨てる。
    /// 下を向くとサーバーは自機の足・腕も自チーム・自背番号の選手として送るため、自機自身の観測（<see cref="IsSelf"/>）は除外する。
    /// チーム名・背番号の揃った選手は同一人物を上書きし、背番号不明の選手は同定できないため視覚ごとに入れ替える。
    /// </summary>
    private void UpdatePlayers(VisionObservation? vision, BodyModel body)
    {
        _otherPlayers.RemoveAll(p => ServerTime - p.LastSeenTime > PlayerTimeoutSeconds);
        _teammatesSeenThisCycle.Clear();
        if (vision is null || !SelfPose.HasEstimate)
        {
            return;
        }
        _otherPlayers.RemoveAll(p => p.Id is null);
        foreach (var seen in vision.Players)
        {
            if (IsSelf(seen) || RepresentativePoint(seen) is not { } camera)
            {
                continue;
            }
            var level = Vector3.Transform(Vector3.Transform(camera, body.CameraToTorso), body.TorsoToLevel);
            var state = new PlayerState(
                seen.Team,
                seen.Id,
                SelfPose.LevelToField(level),
                ServerTime,
                TeamName is not null && seen.Team == TeamName);
            var index = seen.Id is null ? -1 : _otherPlayers.FindIndex(p => p.Team == seen.Team && p.Id == seen.Id);
            if (state.IsTeammate && seen.Id is { } id)
            {
                _teammatesSeenThisCycle.Add(id);
            }
            if (index >= 0)
            {
                // 視覚では分からない転倒状態と発話の受信時刻は、聴覚で得た値を引き継ぐ。
                var previous = _otherPlayers[index];
                _otherPlayers[index] = state with { IsFallen = previous.IsFallen, LastHeardTime = previous.LastHeardTime };
            }
            else
            {
                _otherPlayers.Add(state);
            }
        }
    }

    /// <summary>
    /// 味方の発話（F-14）を反映する。自チーム名と一致し、自分の発話（<c>self</c>）でなく、デコードでき、自分の背番号でない
    /// メッセージだけを使い、相手チームの発話は捨てる。味方の位置・転倒状態・受信時刻を更新し（このサイクルに視覚で見えた味方は
    /// 視覚の位置を優先）、ボール位置があれば <see cref="TeamBallPosition"/> に記録する。自チーム名が未設定なら何もしない。
    /// </summary>
    private void UpdateFromTeam(IReadOnlyList<HeardMessage> messages)
    {
        if (TeamName is null)
        {
            return;
        }
        foreach (var heard in messages)
        {
            if (heard.Direction is null || heard.Team != TeamName || TeamComm.Decode(heard.Message) is not { } message || message.Unum == Unum)
            {
                continue;
            }
            var index = _otherPlayers.FindIndex(p => p.IsTeammate && p.Id == message.Unum);
            if (index >= 0 && _teammatesSeenThisCycle.Contains(message.Unum))
            {
                _otherPlayers[index] = _otherPlayers[index] with { IsFallen = message.IsFallen, LastHeardTime = ServerTime };
            }
            else
            {
                var state = new PlayerState(TeamName, message.Unum, new Vector3(message.Position, 0f), ServerTime, true, message.IsFallen, ServerTime);
                if (index >= 0)
                {
                    _otherPlayers[index] = state;
                }
                else
                {
                    _otherPlayers.Add(state);
                }
            }
            if (message.Ball is { } ball)
            {
                TeamBallPosition = ball;
                TeamBallTime = ServerTime;
                TeamBallSender = message.Unum;
            }
        }
    }

    /// <summary>観測した選手が自機自身（自チーム名・自背番号が既知で両方一致）か。</summary>
    private bool IsSelf(VisionPlayer seen) =>
        TeamName is not null && Unum is not null && seen.Team == TeamName && seen.Id == Unum;

    /// <summary>選手の代表点（カメラ座標系）。<c>head</c> があればそれを、無ければ見えた部位の平均を返す。部位が無ければ <c>null</c>。</summary>
    internal static Vector3? RepresentativePoint(VisionPlayer player)
    {
        if (player.BodyParts.TryGetValue("head", out var head))
        {
            return head.ToCartesian();
        }
        if (player.BodyParts.Count == 0)
        {
            return null;
        }
        var sum = Vector3.Zero;
        foreach (var part in player.BodyParts.Values)
        {
            sum += part.ToCartesian();
        }
        return sum / player.BodyParts.Count;
    }
}
