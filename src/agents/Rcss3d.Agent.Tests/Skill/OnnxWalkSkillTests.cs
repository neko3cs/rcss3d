using System.Diagnostics;
using Microsoft.ML.OnnxRuntime;
using Rcss3d.Agent.Communication;
using Rcss3d.Agent.Control;
using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;
using static Rcss3d.Agent.Tests.TestFrames;

namespace Rcss3d.Agent.Tests.Skill;

/// <summary>ONNX 歩行スキル（<c>--walk-onnx</c>）: モデル読み込み・検証、推論、目標角の変換、JointSymmetry の二重反転防止、安全側のフォールバック。</summary>
public static class OnnxWalkSkillTests
{
    /// <summary>関節の目標角（deg）の期待値: 中立 + 倍率 × 行動 を、関節の可動範囲でクランプしたもの。</summary>
    private static double Expected(RobotType type, int index, double action)
    {
        var name = OnnxWalkContract.JointNames[index];
        return type.FindJoint(name)!.Clamp(OnnxWalkContract.NeutralDeg[index] + (OnnxWalkContract.ActionScaleDeg[index] * action));
    }

    public class モデルを読み込んで契約を検証する
    {
        [Fact]
        public void 契約どおりのモデルを読み込めスキルの基本属性を返す()
        {
            using var skill = OnnxWalkSkill.Load(OnnxFixtures.Path("walk_policy_tiny.onnx"));

            skill.Name.ShouldBe("OnnxWalk");
            skill.Interruptible.ShouldBeTrue();
            skill.IsFinished().ShouldBeFalse();
            skill.IsReady(World(1.0), new BodyModel(RobotType.Nao())).ShouldBeTrue();
            skill.TargetCommand.ShouldBe(WalkCommand.Stop);
        }

        [Fact]
        public void ファイルが無ければOnnxWalkExceptionで拒否する()
        {
            var ex = Should.Throw<OnnxWalkException>(() => OnnxWalkSkill.Load(OnnxFixtures.Path("missing.onnx")));

            ex.Message.ShouldContain("not found");
            ex.Message.ShouldContain("missing.onnx");
        }

        [Fact]
        public void ONNXではないファイルはOnnxWalkExceptionで拒否する()
        {
            var path = Path.Combine(Path.GetTempPath(), $"garbage-{Guid.NewGuid():N}.onnx");
            File.WriteAllText(path, "not an onnx model");
            try
            {
                Should.Throw<OnnxWalkException>(() => OnnxWalkSkill.Load(path)).Message.ShouldContain("Failed to load");
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public void 出力の次元が契約と違うモデルはOnnxWalkExceptionで拒否する() =>
            Should.Throw<OnnxWalkException>(() => OnnxWalkSkill.Load(OnnxFixtures.Path("walk_policy_bad_shape.onnx")))
                .Message.ShouldContain("'action'");
    }

    public class 推論して目標角へ変換する
    {
        [Fact]
        public void 全22関節に有限で可動範囲内の目標角とゲインを返す()
        {
            using var skill = OnnxWalkSkill.Load(OnnxFixtures.Path("walk_policy_tiny.onnx"));
            var body = OnnxFixtures.BodyWithAllSensors();
            skill.TargetCommand = new WalkCommand(1.0, 0.0, 0.0);

            for (var tick = 0; tick < 10; tick++)
            {
                var targets = skill.Execute(World(tick * 0.02), body);

                targets.Count.ShouldBe(OnnxWalkContract.ActionDimension);
                targets.Gain.ShouldBe(OnnxWalkContract.ActionGain);
                foreach (var joint in body.Type.Joints)
                {
                    targets.ShouldContainKey(joint.Perceptor);
                    double.IsFinite(targets[joint.Perceptor]).ShouldBeTrue();
                    targets[joint.Perceptor].ShouldBeInRange(joint.Min, joint.Max);
                }
            }
            skill.FallbackCount.ShouldBe(0);
        }

        [Fact]
        public void 観測から計算した行動を独立に推論した結果と一致し5関節も符号を反転しない()
        {
            using var skill = OnnxWalkSkill.Load(OnnxFixtures.Path("walk_policy_tiny.onnx"));
            using var reference = new InferenceSession(OnnxFixtures.Path("walk_policy_tiny.onnx"));
            var body = OnnxFixtures.BodyWithAllSensors();
            var command = new WalkCommand(0.8, -0.3, 0.5);
            skill.TargetCommand = command;

            var targets = skill.Execute(World(1.0), body);

            var obs = OnnxWalkObservation.Build(body, command);
            using var input = OrtValue.CreateTensorValueFromMemory(obs, [1, obs.Length]);
            using var outputs = reference.Run(new RunOptions(), ["obs"], [input], ["action"]);
            var action = outputs[0].GetTensorDataAsSpan<float>().ToArray();
            for (var i = 0; i < OnnxWalkContract.ActionDimension; i++)
            {
                var name = OnnxWalkContract.JointNames[i];
                targets[name].ShouldBe(Expected(body.Type, i, Math.Clamp(action[i], -1f, 1f)), 1e-4, name);
            }
            // 非自明な出力であること（符号反転の取り違えを検出できる）。
            string[] flipped = ["rlj2", "rlj6", "raj2", "laj3", "laj4"];
            flipped.Count(j => Math.Abs(targets[j] - OnnxWalkContract.NeutralDeg[OnnxWalkContract.JointNames.ToList().IndexOf(j)]) > 0.05)
                .ShouldBeGreaterThanOrEqualTo(3);
        }

        [Fact]
        public void 一定の行動0_5なら論理座標の目標角をそのまま返し左右で同じ値になる()
        {
            using var skill = OnnxWalkSkill.Load(OnnxFixtures.Path("walk_policy_const.onnx"));
            var body = OnnxFixtures.BodyWithAllSensors();

            var targets = skill.Execute(World(1.0), body);

            for (var i = 0; i < OnnxWalkContract.ActionDimension; i++)
            {
                targets[OnnxWalkContract.JointNames[i]].ShouldBe(Expected(body.Type, i, 0.5), 1e-6, OnnxWalkContract.JointNames[i]);
            }
            targets["rlj2"].ShouldBe(15.0, 1e-6); // 0 + 30 × 0.5。JointSymmetry の反転（-15）は通信層だけが行う
            targets["rlj2"].ShouldBe(targets["llj2"]);
            targets["raj2"].ShouldBe(targets["laj2"]);
            targets["laj3"].ShouldBe(targets["raj3"]);
            targets["laj4"].ShouldBe(targets["raj4"]);
        }

        [Fact]
        public void 関節制御とエフェクタを通すと反転は通信境界で1回だけ適用される()
        {
            using var skill = OnnxWalkSkill.Load(OnnxFixtures.Path("walk_policy_const.onnx"));
            var body = OnnxFixtures.BodyAtZero();
            var targets = skill.Execute(World(1.0), body);

            var velocities = new JointController().ComputeVelocities(body.Type, body.CurrentAngles, targets);
            var effectors = new EffectorBuilder();
            foreach (var (joint, velocity) in velocities)
            {
                effectors.AddJointVelocity(joint, velocity);
            }
            var message = effectors.Build();

            // 論理座標の目標は左右とも +15°（速度 0.4 × 15 = 6.0 rad/s）。サーバーへは rlj2 だけが反転して送られる。
            message.ShouldContain("(lle2 6)");
            message.ShouldContain("(rle2 -6)");
            // laj3 目標 105° は現在角 0° から離れすぎ → 速度上限 6.0。laj3 は反転関節なのでサーバー表現は -6。
            message.ShouldContain("(lae3 -6)");
            message.ShouldContain("(rae3 6)");
        }

        [Fact]
        public void タイプ4ではつま先関節を0度に固定して24関節を返す()
        {
            using var skill = OnnxWalkSkill.Load(OnnxFixtures.Path("walk_policy_const.onnx"));

            var targets = skill.Execute(World(1.0), OnnxFixtures.BodyWithAllSensors(typeId: 4));

            targets.Count.ShouldBe(OnnxWalkContract.ActionDimension + 2);
            targets["llj7"].ShouldBe(0.0);
            targets["rlj7"].ShouldBe(0.0);
        }

        [Fact]
        public void 推論は1サイクル20ms以内に収まる()
        {
            using var skill = OnnxWalkSkill.Load(OnnxFixtures.Path("walk_policy_tiny.onnx"));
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

    public class 指令とリセットとフォールバック
    {
        [Fact]
        public void 目標指令は正規化され速度指令の変化が出力に反映される()
        {
            using var skill = OnnxWalkSkill.Load(OnnxFixtures.Path("walk_policy_tiny.onnx"));
            var body = OnnxFixtures.BodyWithAllSensors();

            skill.TargetCommand = new WalkCommand(2.0, double.NaN, -3.0);
            skill.TargetCommand.ShouldBe(new WalkCommand(1.0, 0.0, -1.0));

            skill.TargetCommand = WalkCommand.Stop;
            var stopped = skill.Execute(World(1.0), body);
            skill.TargetCommand = new WalkCommand(1.0, 0.0, 0.0);
            var walking = skill.Execute(World(1.02), body);

            walking.Any(pair => Math.Abs(pair.Value - stopped[pair.Key]) > 1e-3).ShouldBeTrue();
        }

        [Fact]
        public void Resetしても目標指令を保ち同じ観測には同じ出力を返す()
        {
            using var skill = OnnxWalkSkill.Load(OnnxFixtures.Path("walk_policy_tiny.onnx"));
            var body = OnnxFixtures.BodyWithAllSensors();
            skill.TargetCommand = new WalkCommand(0.5, 0.0, 0.25);
            var before = skill.Execute(World(1.0), body);

            skill.Reset();
            var after = skill.Execute(World(1.0), body);

            skill.TargetCommand.ShouldBe(new WalkCommand(0.5, 0.0, 0.25));
            foreach (var (joint, angle) in before)
            {
                after[joint].ShouldBe(angle, 1e-9);
            }
        }

        [Fact]
        public void SkillExecutorの切り替えでもリセットされ実行できる()
        {
            using var skill = OnnxWalkSkill.Load(OnnxFixtures.Path("walk_policy_const.onnx"));
            var executor = new SkillExecutor();
            var body = OnnxFixtures.BodyWithAllSensors();

            executor.Execute(skill, World(1.0), body).Count.ShouldBe(OnnxWalkContract.ActionDimension);
            executor.Current.ShouldBeSameAs(skill);
        }

        [Fact]
        public void 推論結果がNaNなら中立姿勢の有限な目標角を返し回数を数える()
        {
            using var skill = OnnxWalkSkill.Load(OnnxFixtures.Path("walk_policy_nan.onnx"));
            var body = OnnxFixtures.BodyWithAllSensors();

            for (var tick = 1; tick <= 3; tick++)
            {
                var targets = skill.Execute(World(tick * 0.02), body);

                for (var i = 0; i < OnnxWalkContract.ActionDimension; i++)
                {
                    targets[OnnxWalkContract.JointNames[i]].ShouldBe(Expected(body.Type, i, 0.0), 1e-9);
                }
                skill.FallbackCount.ShouldBe(tick);
            }
        }

        [Fact]
        public void Dispose後の実行は拒否し二重Disposeは無害()
        {
            var skill = OnnxWalkSkill.Load(OnnxFixtures.Path("walk_policy_const.onnx"));

            skill.Dispose();
            skill.Dispose();

            Should.Throw<ObjectDisposedException>(() => skill.Execute(World(1.0), new BodyModel(RobotType.Nao())));
        }
    }

    public class 歩行位相と残差モード
    {
        /// <summary>残差 0 の残差方策フィクスチャ。</summary>
        private static string ResidualZero => OnnxFixtures.Path("walk_policy_residual_zero.onnx");

        [Fact]
        public void メタデータのない通常のモデルは残差モードにならない()
        {
            using var skill = OnnxWalkSkill.Load(OnnxFixtures.Path("walk_policy_const.onnx"));

            skill.IsResidual.ShouldBeFalse();
        }

        [Fact]
        public void base_modeがik_walkのモデルは残差モードになる()
        {
            using var skill = OnnxWalkSkill.Load(ResidualZero);

            skill.IsResidual.ShouldBeTrue();
        }

        [Fact]
        public void 通常モードの位相はReset後最初の実行時刻から周期NeutralPhasePeriodで進む()
        {
            using var skill = OnnxWalkSkill.Load(OnnxFixtures.Path("walk_policy_tiny.onnx"));
            var body = OnnxFixtures.BodyWithAllSensors();
            var period = OnnxWalkContract.NeutralPhasePeriod;

            skill.Execute(World(5.0), body);
            skill.CurrentPhase.ShouldBe(0.0);
            skill.Execute(World(5.0 + (period / 4)), body);
            skill.CurrentPhase.ShouldBe(0.25, 1e-6);
            skill.Execute(World(5.0 + (period * 1.5)), body);
            skill.CurrentPhase.ShouldBe(0.5, 1e-6);

            skill.Reset();
            skill.Execute(World(7.0), body);
            skill.CurrentPhase.ShouldBe(0.0);
        }

        [Fact]
        public void 通常モードは位相を詰めた観測で推論する()
        {
            using var skill = OnnxWalkSkill.Load(OnnxFixtures.Path("walk_policy_tiny.onnx"));
            using var reference = new InferenceSession(OnnxFixtures.Path("walk_policy_tiny.onnx"));
            var body = OnnxFixtures.BodyWithAllSensors();
            var command = new WalkCommand(0.6, 0.0, 0.0);
            skill.TargetCommand = command;
            skill.Execute(World(1.0), body);

            var targets = skill.Execute(World(1.0 + (OnnxWalkContract.NeutralPhasePeriod / 4)), body);

            var obs = OnnxWalkObservation.Build(body, command, 0.25);
            obs[OnnxWalkContract.PhaseOffset].ShouldBe(1f, 1e-6f);
            using var input = OrtValue.CreateTensorValueFromMemory(obs, [1, obs.Length]);
            using var outputs = reference.Run(new RunOptions(), ["obs"], [input], ["action"]);
            var action = outputs[0].GetTensorDataAsSpan<float>().ToArray();
            for (var i = 0; i < OnnxWalkContract.ActionDimension; i++)
            {
                targets[OnnxWalkContract.JointNames[i]].ShouldBe(Expected(body.Type, i, Math.Clamp(action[i], -1f, 1f)), 1e-4);
            }
        }

        [Fact]
        public void 残差0ならIK歩行と完全に一致し位相もIK歩行の周期位相になる()
        {
            using var skill = OnnxWalkSkill.Load(ResidualZero);
            var reference = new WalkSkill(RobotType.Nao());
            var body = UprightBody();
            var command = new WalkCommand(0.8, 0.2, -0.3);
            skill.TargetCommand = command;
            reference.TargetCommand = command;

            var phases = new List<double>();
            for (var tick = 0; tick < 150; tick++)
            {
                var world = World(tick * 0.02);
                var targets = skill.Execute(world, body);
                var expected = reference.Execute(world, body);

                targets.Count.ShouldBe(OnnxWalkContract.ActionDimension);
                targets.Gain.ShouldBe(OnnxWalkContract.ActionGain);
                foreach (var name in OnnxWalkContract.JointNames)
                {
                    targets[name].ShouldBe(expected[name], 1e-12, $"tick {tick} {name}");
                }
                skill.CurrentPhase.ShouldBe(reference.CurrentCyclePhase);
                phases.Add(skill.CurrentPhase);
            }
            phases.Max().ShouldBeGreaterThan(0.5); // 起動後に位相が進む
            skill.FallbackCount.ShouldBe(0);
        }

        [Fact]
        public void 残差モードは渡されたWalkSkillのパラメータをベースに使いResetでやり直す()
        {
            var parameters = WalkParameters.ForRobotType(0) with { StepPeriod = 0.22, MaxStepX = 0.07 };
            var custom = new WalkSkill(parameters);
            using var skill = OnnxWalkSkill.Load(ResidualZero, custom);
            var reference = new WalkSkill(parameters);
            var body = UprightBody();
            skill.TargetCommand = reference.TargetCommand = new WalkCommand(1.0, 0.0, 0.0);

            for (var tick = 0; tick < 100; tick++)
            {
                var targets = skill.Execute(World(tick * 0.02), body);
                var expected = reference.Execute(World(tick * 0.02), body);
                targets["llj3"].ShouldBe(expected["llj3"], 1e-12);
            }
            custom.StepIndex.ShouldBeGreaterThan(0L);

            skill.Reset();

            custom.StepIndex.ShouldBe(-1L);
            skill.CurrentPhase.ShouldBe(0.0);
        }

        [Fact]
        public void 通常のモデルに渡したWalkSkillは使わない()
        {
            var custom = new WalkSkill(RobotType.Nao());
            using var skill = OnnxWalkSkill.Load(OnnxFixtures.Path("walk_policy_const.onnx"), custom);
            var body = OnnxFixtures.BodyWithAllSensors();

            var targets = skill.Execute(World(1.0), body);

            custom.StepIndex.ShouldBe(-1L);
            targets["llj3"].ShouldBe(Expected(body.Type, OnnxWalkContract.JointNames.ToList().IndexOf("llj3"), 0.5), 1e-6);
        }
    }
}
