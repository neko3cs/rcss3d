namespace Rcss3d.Agent.Skill;

/// <summary>
/// GK（背番号 1）のシュートブロック用キーフレームモーション集。角度はすべて deg・内部表現（対称補正済み）で、
/// NAO タイプ 0〜4 共通の可動域内に収める。内部表現では左右の同名関節が同じ値で鏡像姿勢になるため、
/// 右へのダイブは左へのダイブの関節名を左右入れ替えるだけで作る（符号反転は通信層の <c>JointSymmetry</c> だけが行う）。
/// 倒れ込んだ後の復帰は意思決定側の転倒判定（<c>BodyModel.FallState</c>）から起き上がりモーションへ任せる。
/// </summary>
public static class GoalkeeperMotions
{
    /// <summary>ダイブの準備（沈み込みと重心移動）にかける時間（s）。</summary>
    public const double DivePrepareTime = 0.15;

    /// <summary>ダイブで腕と脚を伸ばし切るまでの時間（s）。</summary>
    public const double DiveExtendTime = 0.30;

    /// <summary>正面ブロックで腰を落とすまでの時間（s）。</summary>
    public const double BlockCrouchTime = 0.15;

    /// <summary>正面ブロックで両腕を広げて姿勢を保つ時間（s）。</summary>
    public const double BlockHoldTime = 0.25;

    /// <summary>
    /// 左側へ倒れ込みながら左腕を高く横へ伸ばし、左脚を外へ開いてシュートを遮るスロット列（合計 0.45 s）。
    /// 右脚で踏ん張って重心を左へ押し出す。
    /// </summary>
    public static IReadOnlyList<KeyframeSlot> DiveLeft()
    {
        var prepare = new Dictionary<string, double>
        {
            ["llj1"] = 0.0, ["rlj1"] = 0.0,
            ["llj2"] = 25.0, ["rlj2"] = -10.0,
            ["llj3"] = 30.0, ["rlj3"] = 35.0,
            ["llj4"] = -60.0, ["rlj4"] = -70.0,
            ["llj5"] = 30.0, ["rlj5"] = 35.0,
            ["llj6"] = -15.0, ["rlj6"] = 10.0,
            ["laj1"] = -90.0, ["raj1"] = -80.0,
            ["laj2"] = 70.0, ["raj2"] = 15.0,
            ["laj3"] = 0.0, ["raj3"] = 90.0,
            ["laj4"] = 0.0, ["raj4"] = 15.0,
        };
        var extend = new Dictionary<string, double>
        {
            ["llj2"] = 45.0, ["rlj2"] = -20.0,
            ["llj3"] = 10.0, ["rlj3"] = 45.0,
            ["llj4"] = -10.0, ["rlj4"] = -90.0,
            ["llj5"] = 5.0, ["rlj5"] = 45.0,
            ["llj6"] = -25.0, ["rlj6"] = 20.0,
            ["laj1"] = -110.0, ["raj1"] = -60.0,
            ["laj2"] = 90.0, ["raj2"] = 30.0,
            ["laj3"] = 0.0, ["raj3"] = 60.0,
            ["laj4"] = 0.0, ["raj4"] = 10.0,
        };
        return [new KeyframeSlot(DivePrepareTime, prepare), new KeyframeSlot(DiveExtendTime, extend)];
    }

    /// <summary><see cref="DiveLeft"/> の左右鏡像。右側へ倒れ込み右腕・右脚を伸ばす（合計 0.45 s）。</summary>
    public static IReadOnlyList<KeyframeSlot> DiveRight() => [.. DiveLeft().Select(Mirror)];

    /// <summary>正面で腰を深く落とし、足を左右に開いて両腕を横へ広げるブロック姿勢のスロット列（合計 0.4 s、左右対称）。</summary>
    public static IReadOnlyList<KeyframeSlot> BlockCenter()
    {
        var crouch = new Dictionary<string, double>
        {
            ["llj1"] = 0.0, ["rlj1"] = 0.0,
            ["llj2"] = 10.0, ["rlj2"] = 10.0,
            ["llj3"] = 45.0, ["rlj3"] = 45.0,
            ["llj4"] = -90.0, ["rlj4"] = -90.0,
            ["llj5"] = 45.0, ["rlj5"] = 45.0,
            ["llj6"] = -10.0, ["rlj6"] = -10.0,
            ["laj1"] = -60.0, ["raj1"] = -60.0,
            ["laj2"] = 60.0, ["raj2"] = 60.0,
            ["laj3"] = 0.0, ["raj3"] = 0.0,
            ["laj4"] = 0.0, ["raj4"] = 0.0,
        };
        var spread = new Dictionary<string, double>
        {
            ["llj2"] = 15.0, ["rlj2"] = 15.0,
            ["llj3"] = 55.0, ["rlj3"] = 55.0,
            ["llj4"] = -105.0, ["rlj4"] = -105.0,
            ["llj5"] = 50.0, ["rlj5"] = 50.0,
            ["llj6"] = -15.0, ["rlj6"] = -15.0,
            ["laj1"] = -20.0, ["raj1"] = -20.0,
            ["laj2"] = 85.0, ["raj2"] = 85.0,
        };
        return [new KeyframeSlot(BlockCrouchTime, crouch), new KeyframeSlot(BlockHoldTime, spread)];
    }

    /// <summary>スロットの関節名の左右（<c>l</c>/<c>r</c> の接頭辞）を入れ替える。内部表現では値はそのまま鏡像になる。</summary>
    internal static KeyframeSlot Mirror(KeyframeSlot slot) =>
        new(slot.Duration, slot.Targets.ToDictionary(kv => MirrorJointName(kv.Key), kv => kv.Value));

    /// <summary>関節名の左右を入れ替える（<c>llj2</c> ↔ <c>rlj2</c> など）。左右の無い関節（首）はそのまま返す。</summary>
    internal static string MirrorJointName(string joint) => joint switch
    {
        ['l', .. var rest] => "r" + rest,
        ['r', .. var rest] => "l" + rest,
        _ => joint,
    };
}
