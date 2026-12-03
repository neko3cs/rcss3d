using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;

namespace Rcss3d.Agent.Tests.Skill;

/// <summary>キック動作の定義（F-12）: FCP のキックスロットに準備・復帰スロットを足したキーフレーム表。</summary>
public static class KickMotionsTests
{
    public class タイプ別のキック動作表を提供する
    {
        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        public void どのタイプでも実在する関節名だけを有限かつ可動域内の角度で指定する(int type)
        {
            var robot = RobotType.Nao(type);

            foreach (var slot in KickMotions.BasicKick(type))
            {
                foreach (var (joint, angle) in slot.Targets)
                {
                    var info = robot.FindJoint(joint).ShouldNotBeNull(joint);
                    double.IsFinite(angle).ShouldBeTrue(joint);
                    angle.ShouldBeInRange(info.Min, info.Max, joint);
                }
            }
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        public void 中腰の準備姿勢で首以外の全関節を指定して始まり同じ姿勢へ戻って終わる(int type)
        {
            var motion = KickMotions.BasicKick(type);
            var bodyJoints = RobotType.Nao(type).Joints.Select(j => j.Perceptor).Where(j => j is not ("hj1" or "hj2"));

            motion[0].Targets.Keys.ShouldBe(bodyJoints, ignoreOrder: true);
            motion[^1].Targets.ShouldBe(motion[0].Targets);
            motion[^2].Targets.ShouldBe(motion[0].Targets);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        public void 踏み込みで右膝を深く曲げて引き上げ蹴り出しで右股関節を前へ振り上げて膝を伸ばす(int type)
        {
            var motion = KickMotions.BasicKick(type);
            var lean = motion[1].Targets;
            var kick = motion[2].Targets;

            lean["rlj4"].ShouldBeLessThanOrEqualTo(-115.0);
            lean["rlj3"].ShouldBe(65.0);
            kick["rlj3"].ShouldBeGreaterThanOrEqualTo(80.0);
            kick["rlj4"].ShouldBe(0.0);
            kick["llj4"].ShouldBe(0.0);
            motion[2].Duration.ShouldBeLessThan(motion[1].Duration); // 蹴り出しは素早く
        }

        [Fact]
        public void FCPの角度は補正済みの内部表現なので反転せずにそのまま使う()
        {
            // FCP r0 Kick_Motion.xml の踏み込み: id 5 (rlj2) = -10、蹴り出し: id 3 (rlj1) = -45。rlj2 は反転関節だが
            // 内部表現のまま保持し、符号反転は JointSymmetry でだけ行う。
            var motion = KickMotions.BasicKick(0);

            motion[1].Targets["rlj2"].ShouldBe(-10.0);
            motion[1].Duration.ShouldBe(0.22);
            motion[2].Targets["rlj1"].ShouldBe(-45.0);
            motion[2].Duration.ShouldBe(0.12);
        }

        [Fact]
        public void キーフレームスキルとして再生すると完了まで中断できない()
        {
            new KeyframeSkill("Kick", KickMotions.BasicKick(0)).Interruptible.ShouldBeFalse();
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(5)]
        public void 範囲外のタイプは拒否する(int type) =>
            Should.Throw<ArgumentOutOfRangeException>(() => KickMotions.BasicKick(type));
    }

    public class キックの種類を使い分けられる
    {
        /// <summary>全タイプ × 全種類の組み合わせ。</summary>
        public static TheoryData<int, KickKind> AllTypesAndKinds()
        {
            var data = new TheoryData<int, KickKind>();
            for (var type = 0; type <= 4; type++)
            {
                foreach (var kind in Enum.GetValues<KickKind>())
                {
                    data.Add(type, kind);
                }
            }
            return data;
        }

        /// <summary>スロット列の合計時間（s）。</summary>
        private static double TotalTime(IReadOnlyList<KeyframeSlot> motion) => motion.Sum(s => s.Duration);

        [Theory]
        [MemberData(nameof(AllTypesAndKinds))]
        public void どの種類も実在する関節名だけを可動域内の角度で指定し中腰の準備姿勢で始まり同じ姿勢で終わる(int type, KickKind kind)
        {
            var robot = RobotType.Nao(type);
            var motion = KickMotions.Create(kind, type);

            foreach (var slot in motion)
            {
                slot.Duration.ShouldBeGreaterThan(0.0);
                foreach (var (joint, angle) in slot.Targets)
                {
                    var info = robot.FindJoint(joint).ShouldNotBeNull(joint);
                    angle.ShouldBeInRange(info.Min, info.Max, joint);
                }
            }
            motion[0].Targets.ShouldBe(KickMotions.StancePose(type), ignoreOrder: true);
            motion[^1].Targets.ShouldBe(motion[0].Targets, ignoreOrder: true);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(4)]
        public void 基本キックはCreateでも従来のBasicKickと同一(int type)
        {
            var created = KickMotions.Create(KickKind.Basic, type);
            var basic = KickMotions.BasicKick(type);

            created.Count.ShouldBe(basic.Count);
            for (var i = 0; i < basic.Count; i++)
            {
                created[i].Duration.ShouldBe(basic[i].Duration);
                created[i].Targets.ShouldBe(basic[i].Targets);
            }
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        public void パスは強シュートより動作全体が短い(int type)
        {
            TotalTime(KickMotions.Pass(type)).ShouldBeLessThan(TotalTime(KickMotions.PowerShot(type)));
            TotalTime(KickMotions.Pass(type)).ShouldBeLessThan(TotalTime(KickMotions.BasicKick(type)));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void 強シュートは基本キックより後ろへ深く長く引き速く高く振り抜く(int type)
        {
            var basic = KickMotions.BasicKick(type);
            var power = KickMotions.PowerShot(type);

            power[1].Duration.ShouldBeGreaterThan(basic[1].Duration); // 踏み込み（バックスイング）が長い
            power[1].Targets["rlj3"].ShouldBeLessThan(basic[1].Targets["rlj3"]); // 股関節を後ろへ引く
            power[1].Targets["rlj4"].ShouldBeLessThan(basic[1].Targets["rlj4"]); // 膝を深く畳む
            power[2].Duration.ShouldBeLessThan(basic[2].Duration); // 蹴り出しが速い
            power[2].Targets["rlj3"].ShouldBeGreaterThan(basic[2].Targets["rlj3"]); // 高く振り抜く
        }

        [Fact]
        public void 可動域の上限に近いタイプ4でも強シュートは可動域内にクランプする()
        {
            var power = KickMotions.PowerShot(4);
            var robot = RobotType.Nao(4);

            power[1].Targets["rlj4"].ShouldBe(robot.FindJoint("rlj4")!.Min);
            power[2].Targets["rlj3"].ShouldBe(robot.FindJoint("rlj3")!.Max);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(3)]
        public void パスは基本キックより穏やかに振る(int type)
        {
            var basic = KickMotions.BasicKick(type);
            var pass = KickMotions.Pass(type);

            pass[1].Targets["rlj4"].ShouldBeGreaterThan(basic[1].Targets["rlj4"]); // 膝の畳みが浅い
            pass[2].Targets["rlj3"].ShouldBeLessThan(basic[2].Targets["rlj3"]); // 振り上げが小さい
            pass[2].Duration.ShouldBeGreaterThan(basic[2].Duration); // ゆっくり振る
        }

        [Theory]
        [InlineData(0)]
        [InlineData(4)]
        public void 右足の横蹴りは踏み込みで右脚を外へ開き蹴り出しで内へ振る(int type)
        {
            var side = KickMotions.SideKickLeft(type);

            side[1].Targets["rlj2"].ShouldBeGreaterThan(0.0); // 外転
            side[2].Targets["rlj2"].ShouldBeLessThan(0.0); // 内転でボールを左へ
            side[2].Targets.Keys.ShouldNotContain("llj2"); // 支持脚の股関節ロールは準備姿勢のまま
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        public void 左の横蹴りは右の横蹴りの関節名を左右入れ替えただけの鏡像で符号を反転しない(int type)
        {
            var left = KickMotions.SideKickLeft(type);
            var right = KickMotions.SideKickRight(type);

            right.Count.ShouldBe(left.Count);
            for (var i = 0; i < left.Count; i++)
            {
                right[i].Duration.ShouldBe(left[i].Duration);
                right[i].Targets.Count.ShouldBe(left[i].Targets.Count);
                foreach (var (joint, angle) in left[i].Targets)
                {
                    right[i].Targets[GoalkeeperMotions.MirrorJointName(joint)].ShouldBe(angle, joint);
                }
            }
            right[2].Targets["llj2"].ShouldBe(KickMotions.SideSwingHipRollDeg); // 左足が蹴り足
        }

        [Fact]
        public void キックパラメータの調整が派生した全種類に反映される()
        {
            var baseline = KickParameters.ForRobotType(0);
            var tuned = baseline with { SwingTime = 0.2, LeanSupportKneeDeg = -50.0 };

            foreach (var kind in Enum.GetValues<KickKind>())
            {
                var defaults = KickMotions.Create(kind, 0);
                var motion = KickMotions.Create(kind, 0, tuned);

                motion[2].Duration.ShouldBeGreaterThan(defaults[2].Duration, kind.ToString());
                var supportKnee = kind.IsLeftFoot() ? "rlj4" : "llj4"; // 左足で蹴る横蹴りは右脚が支持脚
                motion[1].Targets[supportKnee].ShouldBe(-50.0, kind.ToString());
            }
        }

        [Fact]
        public void 未定義の種類と範囲外のタイプは拒否する()
        {
            Should.Throw<ArgumentOutOfRangeException>(() => KickMotions.Create((KickKind)99, 0));
            Should.Throw<ArgumentOutOfRangeException>(() => KickMotions.PowerShot(5));
            Should.Throw<ArgumentOutOfRangeException>(() => KickMotions.SideKickRight(-1));
        }

        [Fact]
        public void 種類ごとに蹴り足と蹴り出す向きとFatProxyの強さが決まる()
        {
            KickKind.Basic.DirectionOffsetDeg().ShouldBe(0.0);
            KickKind.PowerShot.DirectionOffsetDeg().ShouldBe(0.0);
            KickKind.SideLeft.DirectionOffsetDeg().ShouldBe(KickKindExtensions.SideKickAngleDeg);
            KickKind.SideRight.DirectionOffsetDeg().ShouldBe(-KickKindExtensions.SideKickAngleDeg);
            KickKind.SideRight.IsLeftFoot().ShouldBeTrue();
            KickKind.SideLeft.IsLeftFoot().ShouldBeFalse();
            KickKind.PowerShot.ProxyPowerRatio().ShouldBe(1.0);
            KickKind.Pass.ProxyPowerRatio().ShouldBeLessThan(KickKind.PowerShot.ProxyPowerRatio());
        }
    }
}
