using System.Globalization;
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
}
