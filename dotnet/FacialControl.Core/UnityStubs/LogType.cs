namespace UnityEngine
{
    /// <summary>
    /// Unity の <c>UnityEngine.LogType</c> の代わり（dotnet ビルド専用）。値の並びは Unity と同じ。
    /// </summary>
    public enum LogType
    {
        Error = 0,
        Assert = 1,
        Warning = 2,
        Log = 3,
        Exception = 4,
    }
}
