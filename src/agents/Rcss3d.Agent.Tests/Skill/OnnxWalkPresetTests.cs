using System.Diagnostics;
using Microsoft.ML.OnnxRuntime;
using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;
using static Rcss3d.Agent.Tests.TestFrames;

namespace Rcss3d.Agent.Tests.Skill;

/// <summary>PPO で学習した歩行方策プリセット（<c>presets/rl/walk_policy.onnx</c>）: 契約どおりの入出力、有限で範囲内の行動、20ms サイクル内の推論。</summary>
public class OnnxWalkPresetTests
{
    private static string PresetPath => Path.Combine(AppContext.BaseDirectory, "Fixtures", "presets", "rl", "walk_policy.onnx");

    private static float[] Infer(InferenceSession session, float[] obs)
    {
        using var input = OrtValue.CreateTensorValueFromMemory(obs, [1, obs.Length]);
        using var outputs = session.Run(new RunOptions(), ["obs"], [input], ["action"]);
        return outputs[0].GetTensorDataAsSpan<float>().ToArray();
    }

    [Fact]
    public void 入出力が観測45次元から行動22次元の契約どおり()
    {
        using var session = new InferenceSession(PresetPath);

        session.InputMetadata["obs"].Dimensions[^1].ShouldBe(OnnxWalkContract.ObservationDimension);
        session.OutputMetadata["action"].Dimensions[^1].ShouldBe(OnnxWalkContract.ActionDimension);
    }

    [Fact]
    public void ゼロ観測と乱数観測に対して有限で範囲内の22次元の行動を返す()
    {
        using var session = new InferenceSession(PresetPath);
        var random = new Random(0);
        var inputs = new List<float[]> { new float[OnnxWalkContract.ObservationDimension] };
        for (var n = 0; n < 8; n++)
        {
            inputs.Add([.. Enumerable.Range(0, OnnxWalkContract.ObservationDimension).Select(_ => (float)((random.NextDouble() * 2.0) - 1.0))]);
        }

        foreach (var obs in inputs)
        {
            var action = Infer(session, obs);

            action.Length.ShouldBe(OnnxWalkContract.ActionDimension);
            action.ShouldAllBe(a => float.IsFinite(a) && a >= -1f && a <= 1f);
        }
    }

    [Fact]
    public void スキルとして読み込め全関節に有限で可動範囲内の目標角を返す()
    {
        using var skill = OnnxWalkSkill.Load(PresetPath);
        var body = OnnxFixtures.BodyWithAllSensors();
        skill.TargetCommand = new WalkCommand(1.0, 0.0, 0.0);

        for (var tick = 0; tick < 10; tick++)
        {
            var targets = skill.Execute(World(tick * 0.02), body);

            targets.Count.ShouldBe(OnnxWalkContract.ActionDimension);
            foreach (var joint in body.Type.Joints)
            {
                double.IsFinite(targets[joint.Perceptor]).ShouldBeTrue();
                targets[joint.Perceptor].ShouldBeInRange(joint.Min, joint.Max);
            }
        }
        skill.FallbackCount.ShouldBe(0);
    }

    [Fact]
    public void 推論は1サイクル20ms以内に収まる()
    {
        using var skill = OnnxWalkSkill.Load(PresetPath);
        var body = OnnxFixtures.BodyWithAllSensors();
        var world = World(1.0);
        skill.Execute(world, body); // ウォームアップ

        const int ticks = 200;
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < ticks; i++)
        {
            skill.Execute(world, body);
        }
        watch.Stop();

        (watch.Elapsed.TotalMilliseconds / ticks).ShouldBeLessThan(20.0);
    }
}
