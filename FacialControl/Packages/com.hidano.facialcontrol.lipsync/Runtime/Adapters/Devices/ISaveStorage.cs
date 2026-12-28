namespace Hidano.FacialControl.LipSync.Adapters.Devices
{
    /// <summary>
    /// キー・値形式の永続化ストレージの抽象（<c>UnityEngine.PlayerPrefs</c> 相当）。
    /// 保存ロジックを Unity API に触れずに記述・テストするための境界。
    /// 本番実装は <c>DefaultPlayerPrefsBackend</c>（<see cref="IPlayerPrefsBackend"/> 経由）、
    /// テストは lipsync の Tests/Shared の <c>InMemorySaveStorage</c> を使い分ける。
    /// </summary>
    public interface ISaveStorage
    {
        string GetString(string key, string defaultValue);
        int GetInt(string key, int defaultValue);
        void SetString(string key, string value);
        void SetInt(string key, int value);

        /// <summary>保留中の変更を永続化する。</summary>
        void Save();
    }
}
