using System;

namespace UnityEngine
{
    /// <summary>
    /// Unity の <c>UnityEngine.Debug</c> の代わり（dotnet ビルド専用）。
    /// 出たログは <see cref="LogMessageReceived"/> で通知する。テスト側の <c>LogAssert</c> の代わりがこれを受け取り、
    /// Unity Test Framework と同じ基準でテストの成否に反映する。
    /// </summary>
    public static class Debug
    {
        /// <summary>
        /// ログが出るたびに呼ばれる（Unity の <c>Application.logMessageReceivedThreaded</c> に相当）。
        /// 引数はメッセージとログの種類。どのスレッドからも呼ばれ得る。
        /// </summary>
        public static event Action<string, LogType> LogMessageReceived;

        public static void Log(object message) => Emit(ToText(message), LogType.Log);

        public static void LogFormat(string format, params object[] args) => Emit(string.Format(format, args), LogType.Log);

        public static void LogWarning(object message) => Emit(ToText(message), LogType.Warning);

        public static void LogWarningFormat(string format, params object[] args) => Emit(string.Format(format, args), LogType.Warning);

        public static void LogError(object message) => Emit(ToText(message), LogType.Error);

        public static void LogErrorFormat(string format, params object[] args) => Emit(string.Format(format, args), LogType.Error);

        /// <summary>Unity と同じく「型名: メッセージ」の形で <see cref="LogType.Exception"/> として出す。</summary>
        public static void LogException(Exception exception)
        {
            var text = exception == null ? "Null" : exception.GetType().Name + ": " + exception.Message;
            Emit(text, LogType.Exception);
        }

        private static string ToText(object message) => message == null ? "Null" : message.ToString();

        private static void Emit(string message, LogType type)
        {
            LogMessageReceived?.Invoke(message, type);
        }
    }
}
