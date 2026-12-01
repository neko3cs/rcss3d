using System.Globalization;
using System.Numerics;
using Rcss3d.Agent.Communication;
using Rcss3d.Agent.Model;

namespace Rcss3d.Agent.Tests;

/// <summary>テストで使うサーバーフレーム・身体モデル・世界モデルの組み立てヘルパー。</summary>
internal static class TestFrames
{
    /// <summary>テストフレーム解釈用の共有 S 式パーサ。</summary>
    private static readonly SExpParser Parser = new();

    /// <summary>生の S 式文字列を <see cref="Perception"/> にパースする。</summary>
    public static Perception Parse(string frame) => Parser.Parse(frame);

    /// <summary>胴体の加速度計 <c>ACC</c> だけを含むフレーム。</summary>
    public static Perception Acc(double x, double y, double z) =>
        Parse(string.Create(CultureInfo.InvariantCulture, $"(ACC (n torso) (a {x} {y} {z}))"));

    /// <summary>同じ加速度を <paramref name="cycles"/> サイクル受け取った後の身体モデル。</summary>
    public static BodyModel BodyAfter(int cycles, double x, double y, double z)
    {
        var body = new BodyModel(RobotType.Nao());
        for (var i = 0; i < cycles; i++)
        {
            body.Update(Acc(x, y, z));
        }
        return body;
    }

    /// <summary>直立が確定した身体モデル。</summary>
    public static BodyModel UprightBody() => BodyAfter(20, 0, 0, 9.81);

    /// <summary>仰向けの転倒が確定した身体モデル。</summary>
    public static BodyModel FallenBackBody() => BodyAfter(20, 0, 9.8, 0.3);

    /// <summary>指定したサーバー時刻・プレイモードで初期化した世界モデルを返す。</summary>
    public static WorldModel World(double serverTime, string playMode = "PlayOn") =>
        Update(new WorldModel(), serverTime, playMode);

    /// <summary>サーバー時刻とプレイモードを含むフレームで世界モデルを更新する。</summary>
    public static WorldModel Update(WorldModel world, double serverTime, string playMode = "PlayOn")
    {
        world.Update(
            Parse(string.Create(CultureInfo.InvariantCulture, $"(time (now {serverTime}))(GS (t 0) (pm {playMode}))")),
            new BodyModel(RobotType.Nao()));
        return world;
    }

    /// <summary>首の関節角と胴体の加速度（サーバー表現 x = 右, y = 前, z = 上）を受信済みの身体モデル。</summary>
    public static BodyModel BodyWithHead(double hj1, double hj2, double accX = 0, double accY = 0, double accZ = 9.81, int typeId = 0)
    {
        var body = new BodyModel(RobotType.Nao(typeId));
        body.Update(Parse(string.Create(
            CultureInfo.InvariantCulture,
            $"(HJ (n hj1) (ax {hj1}))(HJ (n hj2) (ax {hj2}))(ACC (n torso) (a {accX} {accY} {accZ}))")));
        return body;
    }

    /// <summary>真の胴体姿勢から、指定ランドマークのカメラ基準極座標観測を合成する（自己位置推定の逆問題）。</summary>
    public static List<VisionLandmark> SynthesizeLandmarks(Pose3D truth, BodyModel body, TeamSide side, params string[] names)
    {
        Matrix4x4.Invert(body.CameraToTorso * body.TorsoToLevel, out var levelToCamera);
        return
        [
            .. names.Select(name =>
            {
                var level = truth.FieldToLevel(FieldLandmarks.Position(name, side)!.Value);
                return new VisionLandmark(name, PolarCoord.FromCartesian(Vector3.Transform(level, levelToCamera)));
            }),
        ];
    }

    /// <summary>ランドマーク観測（と任意のボール極座標）を <c>See</c> ノードの S 式に整形する。</summary>
    public static string SeeFrame(IEnumerable<VisionLandmark> landmarks, PolarCoord? ball = null)
    {
        var parts = landmarks.Select(l => Pol(l.Name, l.Position)).ToList();
        if (ball is { } b)
        {
            parts.Add(Pol("B", b));
        }
        return $"(See {string.Join(' ', parts)})";
    }

    /// <summary><c>(tag (pol d h v))</c> を往復可能な精度で整形する。</summary>
    private static string Pol(string tag, PolarCoord p) =>
        string.Create(CultureInfo.InvariantCulture, $"({tag} (pol {p.Distance:R} {p.HorizontalDeg:R} {p.VerticalDeg:R}))");
}
