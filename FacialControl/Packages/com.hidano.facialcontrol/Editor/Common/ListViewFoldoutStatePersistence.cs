using Hidano.FacialControl.Adapters;
using UnityEditor;
using UnityEngine.UIElements;

namespace Hidano.FacialControl.Editor.Common
{
    /// <summary>
    /// <see cref="ListView.showFoldoutHeader"/> 付き ListView のヘッダー Foldout 開閉状態を
    /// SessionState に保存・復元するユーティリティ。domain reload や Inspector 再構築を
    /// またいで直前の展開状態を再現する（Editor 再起動でリセット）。
    /// </summary>
    public static class ListViewFoldoutStatePersistence
    {
        private const string KeyPrefix = "Hidano.FacialControl.ListViewFoldout";

        /// <summary>
        /// 対象 array の SerializedProperty から SessionState 保存キーを組み立てる。
        /// targetObject の ID（<see cref="UnityObjectId"/>）+ propertyPath で一意化する。
        /// </summary>
        public static string GetSessionStateKey(SerializedProperty listProperty)
        {
            var target = listProperty != null ? listProperty.serializedObject.targetObject : null;
            long id = target != null ? UnityObjectId.Of(target) : UnityObjectId.None;
            string path = listProperty != null ? listProperty.propertyPath : string.Empty;
            return $"{KeyPrefix}.{id}.{path}";
        }

        /// <summary>
        /// ListView のヘッダー Foldout に SessionState 永続化を仕込む。
        /// 保存済みの開閉状態があれば即時復元し、以後は開閉トグル時（ChangeEvent）と
        /// panel からの detach 時に現在値を保存する。
        /// </summary>
        public static void Register(
            ListView listView, SerializedProperty listProperty, bool defaultOpen = true)
        {
            if (listView == null)
            {
                return;
            }

            var foldout = listView.Q<Foldout>(className: BaseListView.foldoutHeaderUssClassName);
            if (foldout == null)
            {
                return;
            }

            string key = GetSessionStateKey(listProperty);
            foldout.value = SessionState.GetBool(key, defaultOpen);
            foldout.RegisterValueChangedCallback(evt =>
            {
                // 行内の Toggle / 子 Foldout の ChangeEvent<bool> も bubble してくるため、
                // ヘッダー Foldout 自身の開閉のみを保存する。
                if (evt.target == foldout)
                {
                    SessionState.SetBool(key, evt.newValue);
                }
            });
            // ChangeEvent は panel 未接続時にディスパッチされないため、detach 時にも
            // 現在値を保存して破棄直前の変更を取りこぼさない。
            // Inspector 切替時の detach では SerializedObject が既に破棄されていることがあるため、
            // キーを再計算（targetObject アクセス）せず Register 時に確定したキーで保存する。
            listView.RegisterCallback<DetachFromPanelEvent>(_ => SaveState(listView, key));
        }

        /// <summary>
        /// ヘッダー Foldout の現在の開閉状態を SessionState へ保存する。
        /// </summary>
        public static void SaveState(ListView listView, SerializedProperty listProperty)
        {
            SaveState(listView, GetSessionStateKey(listProperty));
        }

        /// <summary>
        /// ヘッダー Foldout の現在の開閉状態を、確定済みの保存キーで SessionState へ保存する。
        /// SerializedObject 破棄後（Inspector 切替時の detach 等）でも安全に呼び出せる。
        /// </summary>
        public static void SaveState(ListView listView, string sessionStateKey)
        {
            var foldout = listView?.Q<Foldout>(className: BaseListView.foldoutHeaderUssClassName);
            if (foldout == null)
            {
                return;
            }

            SessionState.SetBool(sessionStateKey, foldout.value);
        }
    }
}
