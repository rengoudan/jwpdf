namespace JwSteel.Core.Analysis;

/// <summary>解析の進行状況（画面のログ・進捗表示用）</summary>
public interface IAnalysisReporter
{
    void Message(string text);
    void StepStarted(string name, int index, int total);
    void StepFinished(string name, int index, int total, long elapsedMs, string? summary);

    /// <summary>true なら、ステップごとに識別した図形（<see cref="StepShapes"/>）も受け取る。</summary>
    bool WantsShapes => false;

    /// <summary>そのステップが終わった時点で識別できている図形（<see cref="StepFinished"/> の直前に呼ばれる）。</summary>
    void StepShapes(string name, RecognizedShapes shapes) { }

    /// <summary>解析の過程の出来事（推定・試行・採用など）。文字だけの報告先では <see cref="Message"/> と同じ。</summary>
    void Event(AnalysisEvent e)
    {
        if (!string.IsNullOrEmpty(e.Message)) Message(e.Message);
    }
}

public sealed class NullReporter : IAnalysisReporter
{
    public static readonly NullReporter Instance = new();
    public void Message(string text) { }
    public void StepStarted(string name, int index, int total) { }
    public void StepFinished(string name, int index, int total, long elapsedMs, string? summary) { }
}

/// <summary>解析のどのステップで失敗したかを伝える例外</summary>
public sealed class AnalysisStepException : Exception
{
    public string StepName { get; }
    public AnalysisStepException(string stepName, Exception inner)
        : base($"「{stepName}」で失敗しました: {inner.Message}", inner) => StepName = stepName;
}
