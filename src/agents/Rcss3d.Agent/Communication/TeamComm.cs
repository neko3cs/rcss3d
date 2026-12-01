using System.Numerics;
using Rcss3d.Agent.Model;

namespace Rcss3d.Agent.Communication;

/// <summary>チーム内通信（F-14）で共有する 1 選手分の情報。座標は自チーム基準のフィールド座標（m）。</summary>
/// <param name="Unum">発話者の背番号（1〜11）。</param>
/// <param name="Position">発話者の自己位置（m）。</param>
/// <param name="IsFallen">発話者が転倒中か。</param>
/// <param name="Ball">発話者が最近見たボールの位置（m）。見ていなければ <c>null</c>。</param>
public sealed record TeamMessage(int Unum, Vector2 Position, bool IsFallen, Vector2? Ball);

/// <summary>
/// チーム内通信（F-14、仕様 §1.7）のエンコード／デコードと発話の時分割。
/// メッセージは 11 文字固定（ヘッダ 1 文字 + データ 9 文字 + チェックサム 1 文字）で、英数字と <c>+</c>・<c>/</c> の
/// 64 文字（1 文字 6 bit）だけを使うため、空白・括弧・引用符・<c>\</c>・<c>;</c> を一切含まない。
/// データ 54 bit の内訳: 背番号 4 bit、転倒 1 bit、ボール有無 1 bit、自己位置 x・y、ボール位置 x・y（各 12 bit）。
/// </summary>
public static class TeamComm
{
    /// <summary>データ文字に使う 64 文字（安全な印字可能 ASCII のみ）。</summary>
    public const string Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz+/";

    /// <summary>メッセージ先頭のヘッダ（プロトコル版数）。他形式の発話と取り違えないために使う。</summary>
    public const char Header = 'T';

    /// <summary>エンコード後のメッセージ長（文字）。<c>say</c> の上限 20 文字以内。</summary>
    public const int MessageLength = 11;

    /// <summary>座標 x の符号化範囲の下限（m、フィールド外へ少しはみ出す分を含む）。</summary>
    public const double MinX = -16.0;

    /// <summary>座標 x の符号化範囲の上限（m）。</summary>
    public const double MaxX = 16.0;

    /// <summary>座標 y の符号化範囲の下限（m）。</summary>
    public const double MinY = -11.0;

    /// <summary>座標 y の符号化範囲の上限（m）。</summary>
    public const double MaxY = 11.0;

    /// <summary>座標 1 成分あたりのビット数。</summary>
    public const int CoordinateBits = 12;

    /// <summary>1 人の発話枠の間隔（サイクル）。UT と同じく 2 サイクルに 1 人。</summary>
    public const int SlotCycles = 2;

    /// <summary>チーム人数（時分割の周期 = 人数 × <see cref="SlotCycles"/>）。</summary>
    public const int TeamSize = 11;

    /// <summary>データ部の文字数。</summary>
    private const int DataLength = 9;

    /// <summary>座標の量子化の最大値。</summary>
    private const int CoordinateMax = (1 << CoordinateBits) - 1;

    /// <summary>
    /// 情報をメッセージ文字列へエンコードする。座標は符号化範囲にクランプする。
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">背番号が 1〜11 でない。</exception>
    /// <exception cref="ArgumentException">座標に非有限値を含む。</exception>
    public static string Encode(TeamMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentOutOfRangeException.ThrowIfLessThan(message.Unum, 1, nameof(message));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(message.Unum, TeamSize, nameof(message));
        if (!IsFinite(message.Position) || (message.Ball is { } b && !IsFinite(b)))
        {
            throw new ArgumentException("Team message coordinates must be finite.", nameof(message));
        }

        var ball = message.Ball ?? Vector2.Zero;
        ulong bits = (ulong)message.Unum;
        bits = (bits << 1) | (message.IsFallen ? 1UL : 0UL);
        bits = (bits << 1) | (message.Ball is not null ? 1UL : 0UL);
        bits = (bits << CoordinateBits) | Quantize(message.Position.X, MinX, MaxX);
        bits = (bits << CoordinateBits) | Quantize(message.Position.Y, MinY, MaxY);
        bits = (bits << CoordinateBits) | Quantize(ball.X, MinX, MaxX);
        bits = (bits << CoordinateBits) | Quantize(ball.Y, MinY, MaxY);

        var data = new int[DataLength];
        for (var i = DataLength - 1; i >= 0; i--)
        {
            data[i] = (int)(bits & 0x3F);
            bits >>= 6;
        }
        var chars = new char[MessageLength];
        chars[0] = Header;
        for (var i = 0; i < DataLength; i++)
        {
            chars[i + 1] = Alphabet[data[i]];
        }
        chars[^1] = Alphabet[Checksum(data)];
        return new string(chars);
    }

    /// <summary>
    /// メッセージ文字列をデコードする。長さ・ヘッダ・文字種・チェックサム・背番号のいずれかが不正なら <c>null</c>
    /// （相手チームや他形式の発話、通信で壊れた発話を捨てるため）。
    /// </summary>
    public static TeamMessage? Decode(string? text)
    {
        if (text is null || text.Length != MessageLength || text[0] != Header)
        {
            return null;
        }
        var data = new int[DataLength];
        for (var i = 0; i < DataLength; i++)
        {
            var index = Alphabet.IndexOf(text[i + 1], StringComparison.Ordinal);
            if (index < 0)
            {
                return null;
            }
            data[i] = index;
        }
        if (Alphabet.IndexOf(text[^1], StringComparison.Ordinal) != Checksum(data))
        {
            return null;
        }

        ulong bits = 0;
        foreach (var d in data)
        {
            bits = (bits << 6) | (uint)d;
        }
        var by = Dequantize(bits & CoordinateMax, MinY, MaxY);
        bits >>= CoordinateBits;
        var bx = Dequantize(bits & CoordinateMax, MinX, MaxX);
        bits >>= CoordinateBits;
        var y = Dequantize(bits & CoordinateMax, MinY, MaxY);
        bits >>= CoordinateBits;
        var x = Dequantize(bits & CoordinateMax, MinX, MaxX);
        bits >>= CoordinateBits;
        var hasBall = (bits & 1UL) != 0;
        bits >>= 1;
        var fallen = (bits & 1UL) != 0;
        bits >>= 1;
        var unum = (int)bits;
        if (unum is < 1 or > TeamSize)
        {
            return null;
        }
        return new TeamMessage(unum, new Vector2(x, y), fallen, hasBall ? new Vector2(bx, by) : null);
    }

    /// <summary>サーバー時刻を 50 Hz のサイクル数へ変換する（UT <c>int(serverTime × 50 + 0.1)</c>）。</summary>
    public static long Cycles(double serverTime) => (long)Math.Floor((serverTime * 50.0) + 0.1);

    /// <summary>
    /// 背番号 <paramref name="unum"/> の選手がサーバー時刻 <paramref name="serverTime"/> のサイクルで発話してよいか
    /// （UT の時分割: <c>cycles % 22 == (unum − 1) × 2</c>）。必ずサーバー時刻を使うこと（仕様 §1.3.1）。
    /// </summary>
    public static bool IsSendSlot(double serverTime, int unum)
    {
        if (!double.IsFinite(serverTime) || unum is < 1 or > TeamSize)
        {
            return false;
        }
        const int period = TeamSize * SlotCycles;
        var phase = ((Cycles(serverTime) % period) + period) % period;
        return phase == (unum - 1) * SlotCycles;
    }

    /// <summary>
    /// 世界状態と身体状態から自分の発話内容を作る。自己位置が未推定なら共有できないため <c>null</c>。
    /// ボールは自分の視覚で最近見たものだけを載せ、味方から聞いたボールは中継しない（古い情報の循環を防ぐ）。
    /// </summary>
    /// <param name="world">世界状態。</param>
    /// <param name="body">身体状態（転倒判定に使う）。</param>
    /// <param name="unum">自分の背番号（1〜11）。</param>
    public static TeamMessage? CreateMessage(WorldModel world, BodyModel body, int unum)
    {
        if (!world.SelfPose.HasEstimate || unum is < 1 or > TeamSize)
        {
            return null;
        }
        var ball = world.IsBallFresh ? world.Ball.EstimatedPosition : null;
        return new TeamMessage(unum, world.SelfPose.Position2D, body.FallState.IsFallen, ball);
    }

    /// <summary>値を範囲にクランプして <see cref="CoordinateBits"/> bit に量子化する。</summary>
    private static ulong Quantize(double value, double min, double max) =>
        (ulong)Math.Round((Math.Clamp(value, min, max) - min) / (max - min) * CoordinateMax);

    /// <summary>量子化値を座標へ戻す。</summary>
    private static float Dequantize(ulong q, double min, double max) => (float)(min + (q * (max - min) / CoordinateMax));

    /// <summary>位置で重み付けしたデータ文字の和（並べ替え・1 文字化けを検出する）。</summary>
    private static int Checksum(int[] data)
    {
        var sum = 0;
        for (var i = 0; i < data.Length; i++)
        {
            sum += (i + 1) * data[i];
        }
        return sum % Alphabet.Length;
    }

    /// <summary>2 成分とも有限か。</summary>
    private static bool IsFinite(Vector2 v) => float.IsFinite(v.X) && float.IsFinite(v.Y);
}
