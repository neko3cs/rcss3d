using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;

namespace Rcss3d.Agent.Tests.Skill;

/// <summary>歩行・キック・起き上がりパラメータの外部 JSON 読み込み（CMA-ES 最適化の受け渡し口）。</summary>
public static class SkillParameterFilesTests
{
    public class 既定値のJSON書き出し
    {
        [Fact]
        public void 歩行の既定値を書き出して読み戻すと元と一致する()
        {
            var defaults = WalkParameters.ForRobotType(2);

            var json = SkillParameterFiles.ToJson(defaults);

            json.ShouldContain("\"stepPeriod\"");
            SkillParameterFiles.Parse(json, WalkParameters.ForRobotType(0)).ShouldBe(defaults);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(3)]
        [InlineData(4)]
        public void キックの既定値を書き出して読み戻すと元と一致する(int type)
        {
            var defaults = KickParameters.ForRobotType(type);

            SkillParameterFiles.Parse(SkillParameterFiles.ToJson(defaults), KickParameters.ForRobotType(0)).ShouldBe(defaults);
        }

        [Fact]
        public void 起き上がりの既定値を書き出して読み戻すと元と一致する()
        {
            var defaults = new GetUpParameters();

            SkillParameterFiles.Parse(SkillParameterFiles.ToJson(defaults), new GetUpParameters { MotionTimeScale = 2.0 }).ShouldBe(defaults);
        }

        [Fact]
        public void 既定のキックパラメータはどのタイプでも検証を通る()
        {
            for (var type = 0; type <= 4; type++)
            {
                Should.NotThrow(() => SkillParameterFiles.Validate(KickParameters.ForRobotType(type)));
                Should.NotThrow(() => SkillParameterFiles.Validate(WalkParameters.ForRobotType(type)));
            }
            Should.NotThrow(() => SkillParameterFiles.Validate(new GetUpParameters()));
        }
    }

    public class 部分上書き
    {
        [Fact]
        public void 記載したキーだけを上書きし他は既定値のまま()
        {
            var defaults = WalkParameters.ForRobotType(0);

            var result = SkillParameterFiles.Parse("""{ "stepPeriod": 0.36, "stepHeight": 0.04 }""", defaults);

            result.ShouldBe(defaults with { StepPeriod = 0.36, StepHeight = 0.04 });
        }

        [Fact]
        public void 空のオブジェクトは既定値をそのまま返す()
        {
            SkillParameterFiles.Parse("{}", new GetUpParameters()).ShouldBe(new GetUpParameters());
        }

        [Fact]
        public void 整数値も数値として受け付ける()
        {
            SkillParameterFiles.Parse("""{ "gaitRampSteps": 3 }""", WalkParameters.ForRobotType(0)).GaitRampSteps.ShouldBe(3);
        }

        [Fact]
        public void ファイルから読み込める()
        {
            var path = Path.Combine(Path.GetTempPath(), $"rcss3d-kick-{Guid.NewGuid():N}.json");
            File.WriteAllText(path, """{ "swingHipPitchDeg": 90.0 }""");
            try
            {
                var result = SkillParameterFiles.Load(path, KickParameters.ForRobotType(0));

                result.SwingHipPitchDeg.ShouldBe(90.0);
                result.LeanTime.ShouldBe(KickParameters.ForRobotType(0).LeanTime);
            }
            finally
            {
                File.Delete(path);
            }
        }
    }

    public class 学習済みプリセット
    {
        private static string PresetPath(string fileName) =>
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "presets", "cmaes", fileName);

        [Fact]
        public void 歩行プリセットはtype0の既定値に上書きでき検証を通る()
        {
            var defaults = WalkParameters.ForRobotType(0);

            var result = SkillParameterFiles.Load(PresetPath("walk_type0.json"), defaults);

            result.ShouldNotBe(defaults);
            result.GaitRampSteps.ShouldBe(defaults.GaitRampSteps);
            Should.NotThrow(() => SkillParameterFiles.Validate(result));
        }

        [Fact]
        public void キックプリセットはtype0の既定値に上書きでき検証を通る()
        {
            var defaults = KickParameters.ForRobotType(0);

            var result = SkillParameterFiles.Load(PresetPath("kick_type0.json"), defaults);

            result.ShouldNotBe(defaults);
            result.PrepareTime.ShouldBe(defaults.PrepareTime);
            Should.NotThrow(() => SkillParameterFiles.Validate(result));
            var robot = RobotType.Nao(0);
            foreach (var slot in KickMotions.BasicKick(0, result))
            {
                foreach (var (joint, angle) in slot.Targets)
                {
                    angle.ShouldBeInRange(robot.FindJoint(joint)!.Min, robot.FindJoint(joint)!.Max, joint);
                }
            }
        }

        [Fact]
        public void 起き上がりプリセットは既定値に上書きでき検証を通る()
        {
            var defaults = new GetUpParameters();

            var result = SkillParameterFiles.Load(PresetPath("getup_type0.json"), defaults);

            result.ShouldNotBe(defaults);
            result.MidArmPitchDeg.ShouldBe(defaults.MidArmPitchDeg);
            Should.NotThrow(() => SkillParameterFiles.Validate(result));
            GetUpMotions.GetUpFront(0, result).ShouldNotBeEmpty();
            GetUpMotions.GetUpBack(0, result).ShouldNotBeEmpty();
        }
    }

    public class 不正な入力のエラー処理
    {
        [Fact]
        public void 存在しないファイルはパスを含む例外にする()
        {
            var ex = Should.Throw<SkillParameterException>(() => SkillParameterFiles.Load("no-such-dir/none.json", new GetUpParameters()));

            ex.Message.ShouldContain("none.json");
        }

        [Theory]
        [InlineData("{ not json")]
        [InlineData("")]
        public void 壊れたJSONは例外にする(string json)
        {
            Should.Throw<SkillParameterException>(() => SkillParameterFiles.Parse(json, new GetUpParameters()));
        }

        [Theory]
        [InlineData("[1, 2]")]
        [InlineData("3")]
        [InlineData("null")]
        public void オブジェクト以外のトップレベルは例外にする(string json)
        {
            Should.Throw<SkillParameterException>(() => SkillParameterFiles.Parse(json, new GetUpParameters()));
        }

        [Fact]
        public void 未知のキーは例外にしキー名を示す()
        {
            var ex = Should.Throw<SkillParameterException>(() => SkillParameterFiles.Parse("""{ "bogus": 1 }""", new GetUpParameters()));

            ex.Message.ShouldContain("bogus");
        }

        [Theory]
        [InlineData("""{ "gain": "high" }""")]
        [InlineData("""{ "gain": null }""")]
        [InlineData("""{ "gain": true }""")]
        [InlineData("""{ "gain": [0.5] }""")]
        public void 数値以外の値は例外にする(string json)
        {
            Should.Throw<SkillParameterException>(() => SkillParameterFiles.Parse(json, new GetUpParameters()));
        }

        [Theory]
        [InlineData("""{ "zeroMoveTime": 0 }""")]
        [InlineData("""{ "zeroMoveTime": -0.1 }""")]
        [InlineData("""{ "motionTimeScale": 0 }""")]
        [InlineData("""{ "gain": -1 }""")]
        [InlineData("""{ "crouchKneeDeg": -400 }""")]
        [InlineData("""{ "crouchKneeDeg": 1e999 }""")]
        public void 範囲外や非有限の値は例外にする(string json)
        {
            Should.Throw<SkillParameterException>(() => SkillParameterFiles.Parse(json, new GetUpParameters()));
        }

        [Fact]
        public void 歩行のステップ数が0以下なら例外にする()
        {
            Should.Throw<SkillParameterException>(() => SkillParameterFiles.Parse("""{ "gaitRampSteps": 0 }""", WalkParameters.ForRobotType(0)));
        }

        [Fact]
        public void 歩行の整数項目に小数を与えると例外にする()
        {
            Should.Throw<SkillParameterException>(() => SkillParameterFiles.Parse("""{ "gaitRampSteps": 2.5 }""", WalkParameters.ForRobotType(0)));
        }
    }

    public class モーションへの反映
    {
        [Fact]
        public void キックの既定パラメータは従来の定数と同じスロット時間を使う()
        {
            var motion = KickMotions.BasicKick(0);

            motion.Select(s => s.Duration).ShouldBe(
                [KickMotions.PrepareTime, 0.22, 0.12, KickMotions.RetractTime, KickMotions.RecoverTime, KickMotions.FinalHoldTime]);
        }

        [Fact]
        public void キックのパラメータ上書きがスロットの時間と角度に反映される()
        {
            var p = KickParameters.ForRobotType(0) with { PrepareTime = 0.5, SwingHipPitchDeg = 70.0 };

            var motion = KickMotions.BasicKick(0, p);

            motion[0].Duration.ShouldBe(0.5);
            motion[2].Targets["rlj3"].ShouldBe(70.0);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        public void キックの既定パラメータで作った動作は全関節が可動域内に収まる(int type)
        {
            var robot = RobotType.Nao(type);

            foreach (var slot in KickMotions.BasicKick(type, KickParameters.ForRobotType(type)))
            {
                foreach (var (joint, angle) in slot.Targets)
                {
                    angle.ShouldBeInRange(robot.FindJoint(joint)!.Min, robot.FindJoint(joint)!.Max, joint);
                }
            }
        }

        [Fact]
        public void 起き上がりの既定パラメータは従来の定数と同じ待ち時間を使う()
        {
            var motion = GetUpMotions.GetUpFront(0);

            motion[0].Duration.ShouldBe(GetUpMotions.ZeroMoveTime);
            motion[1].Duration.ShouldBe(GetUpMotions.ZeroSettleTime);
            motion[^1].Duration.ShouldBe(GetUpMotions.FinalHoldTime);
        }

        [Fact]
        public void 起き上がりの時間倍率は本体モーションだけを伸縮する()
        {
            var baseline = GetUpMotions.GetUpBack(0);

            var scaled = GetUpMotions.GetUpBack(0, new GetUpParameters { MotionTimeScale = 2.0 });

            scaled.Count.ShouldBe(baseline.Count);
            scaled[0].Duration.ShouldBe(baseline[0].Duration);
            scaled[2].Duration.ShouldBe(baseline[2].Duration * 2.0, 1e-9);
            scaled[^1].Duration.ShouldBe(baseline[^1].Duration);
        }

        [Fact]
        public void 起き上がりの姿勢パラメータが立ち上がり姿勢へ反映される()
        {
            var motion = GetUpMotions.GetUpFront(0, new GetUpParameters { CrouchHipPitchDeg = 50.0, MidKneeDeg = -30.0 });

            motion[^4].Targets["llj3"].ShouldBe(50.0);
            motion[^3].Targets["rlj4"].ShouldBe(-30.0);
        }

        [Fact]
        public void 歩行スキルへ読み込んだパラメータが渡る()
        {
            var p = SkillParameterFiles.Parse("""{ "stepPeriod": 0.4 }""", WalkParameters.ForRobotType(0));

            new WalkSkill(p).Parameters.StepPeriod.ShouldBe(0.4);
        }
    }
}
