using System.Numerics;
using Rcss3d.Agent.Communication;

namespace Rcss3d.Agent.Model;

/// <summary>
/// 意思決定層とスキル層が共有する世界状態。時刻・試合状態に加え、自己位置（F-07）とボール状態（F-06）を保持する。
/// 位置はすべて自チーム基準のフィールド座標（自陣ゴールが −x）。
/// </summary>
/// <param name="localizer">自己位置推定器。<c>null</c> なら <see cref="LandmarkLocalizer"/>。</param>
public sealed class WorldModel(ILocalizer? localizer = null)
{
    /// <summary>この時間（s）以内に観測したボールを「新しい」とみなす（視覚 60ms 周期の 4 回分程度）。</summary>
    public const double BallFreshSeconds = 0.25;

    /// <summary>ボール信頼度が 1/e になる時間（s）。</summary>
    public const double BallConfidenceTimeConstant = 1.0;

    /// <summary>この時間（s）を超えて未観測のボール推定は失効させる。</summary>
    public const double BallTimeoutSeconds = 3.0;

    /// <summary>自己位置推定器。</summary>
    private readonly ILocalizer _localizer = localizer ?? new LandmarkLocalizer();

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
            PlayMode = gs.PlayMode ?? PlayMode;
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

    /// <summary>ボールの観測を各座標系へ変換して記録し、未観測なら信頼度を減衰・失効させる。</summary>
    private void UpdateBall(VisionObservation? vision, BodyModel body)
    {
        if (vision?.Ball is { } polar)
        {
            var camera = polar.ToCartesian();
            var torso = Vector3.Transform(camera, body.CameraToTorso);
            var level = Vector3.Transform(torso, body.TorsoToLevel);
            Ball = new BallState
            {
                IsKnown = true,
                IsVisible = true,
                CameraPosition = camera,
                TorsoPosition = torso,
                FieldPosition = SelfPose.HasEstimate ? SelfPose.LevelToField(level) : null,
                LastSeenTime = ServerTime,
                Confidence = 1.0,
            };
            return;
        }
        if (!Ball.IsKnown || BallAge is not { } age)
        {
            return;
        }
        Ball = age > BallTimeoutSeconds
            ? Ball with { IsKnown = false, IsVisible = false, Confidence = 0.0 }
            : Ball with
            {
                IsVisible = Ball.IsVisible && vision is null,
                Confidence = Math.Exp(-Math.Max(0.0, age) / BallConfidenceTimeConstant), // 時刻の巻き戻りで 1 を超えないように
            };
    }
}
