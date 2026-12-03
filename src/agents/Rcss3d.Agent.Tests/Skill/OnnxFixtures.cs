using System.Globalization;
using System.Text;
using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;
using static Rcss3d.Agent.Tests.TestFrames;

namespace Rcss3d.Agent.Tests.Skill;

/// <summary>
/// ONNX 歩行スキルのテスト用フィクスチャ。<c>Fixtures/*.onnx</c> は <c>make rl-fixtures</c> が <c>src/tools/rl/export_onnx.py</c> で生成した極小モデル:
/// <c>walk_policy_tiny</c>（乱数重み、入力に依存）、<c>walk_policy_const</c>（常に全成分 0.5）、<c>walk_policy_nan</c>（常に NaN）、
/// <c>walk_policy_bad_shape</c>（出力が 3 次元で契約違反）、<c>walk_policy_residual_zero</c>（常に 0 の残差方策。メタデータ <c>base_mode = ik_walk</c>）。
/// </summary>
internal static class OnnxFixtures
{
    /// <summary>フィクスチャファイルの絶対パス。</summary>
    public static string Path(string fileName) => System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", fileName);

    /// <summary>Python 側と共有する契約 JSON（<c>src/tools/rl/contract.json</c>）。</summary>
    public static string ContractJson => Path("contract.json");

    /// <summary>全関節の角度（サーバー表現）・ジャイロ・加速度・足圧を受信済みの身体モデル。関節 i は <c>i - 5</c> deg（サーバー表現）。</summary>
    public static BodyModel BodyWithAllSensors(int typeId = 0)
    {
        var frame = new StringBuilder();
        var names = OnnxWalkContract.JointNames;
        for (var i = 0; i < names.Count; i++)
        {
            frame.Append(CultureInfo.InvariantCulture, $"(HJ (n {names[i]}) (ax {i - 5}))");
        }
        frame.Append("(GYR (n torso) (rt 10 -20 30))(ACC (n torso) (a 0.5 1.5 9.5))");
        frame.Append("(FRP (n lf) (c 0.01 0.02 0.03) (f 1 2 30))(FRP (n rf) (c -0.01 -0.02 0.0) (f 0 0 25))");
        var body = new BodyModel(RobotType.Nao(typeId));
        body.Update(Parse(frame.ToString()));
        return body;
    }

    /// <summary>全関節が 0° の身体モデル（P 制御の現在角が揃うため速度指令の検証に使う）。</summary>
    public static BodyModel BodyAtZero()
    {
        var frame = new StringBuilder();
        foreach (var name in OnnxWalkContract.JointNames)
        {
            frame.Append(CultureInfo.InvariantCulture, $"(HJ (n {name}) (ax 0))");
        }
        var body = new BodyModel(RobotType.Nao());
        body.Update(Parse(frame.ToString()));
        return body;
    }
}
