using Rcss3d.Agent.Model;

namespace Rcss3d.Agent.Skill;

/// <summary>関節名（知覚器名）→ 目標角（deg・内部表現）の辞書。</summary>
public sealed class JointTargets : Dictionary<string, double>
{
    /// <summary>
    /// この目標に適用する P ゲイン（(rad/s)/deg）。<c>null</c> ならコントローラ既定。
    /// 高速なキーフレーム（起き上がり等）は既定より強い追従が必要なため上書きする。
    /// </summary>
    public double? Gain { get; set; }
}

/// <summary>モーションスキル（歩行・キック・起き上がり等）。スキルは目標角の出力のみを担う。</summary>
public interface ISkill
{
    /// <summary>スキル名（ログ・描画用）。</summary>
    string Name { get; }

    /// <summary><c>false</c> の場合、<see cref="SkillExecutor"/> は完了まで実行を継続する。</summary>
    bool Interruptible { get; }

    /// <summary>現在の状態で実行可能か。</summary>
    bool IsReady(WorldModel world, BodyModel body);

    /// <summary>1 サイクル分の目標角を計算する。</summary>
    JointTargets Execute(WorldModel world, BodyModel body);

    /// <summary>スキルが完了したか。</summary>
    bool IsFinished();

    /// <summary>内部状態を初期化し、最初から実行できる状態に戻す。</summary>
    void Reset();
}
