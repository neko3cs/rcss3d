namespace Rcss3d.Agent.Skill;

/// <summary>ONNX 歩行モデルの読み込み・検証に失敗した（ファイルなし、壊れたモデル、入出力の形状・名前が契約と不一致）。</summary>
public sealed class OnnxWalkException : Exception
{
    /// <summary>メッセージ付きで作成する。</summary>
    public OnnxWalkException(string message)
        : base(message)
    {
    }

    /// <summary>メッセージと原因付きで作成する。</summary>
    public OnnxWalkException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
