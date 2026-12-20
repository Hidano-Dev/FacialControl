using UnityEditor;

namespace Hidano.FacialControl.Timeline.Editor
{
    /// <summary>
    /// <see cref="ObjectChangeEvents"/> のイベント引数から、変更されたオブジェクトを引く。すでに無ければ null。
    /// </summary>
    /// <remarks>
    /// Unity 6.4 でイベント引数の ID が int（instanceId）から EntityId（entityId）に変わり、6.5 で int 版が使えなくなった。
    /// バージョンごとの違いをここに閉じ込める。
    /// </remarks>
    internal static class ObjectChangeEventTargets
    {
        public static UnityEngine.Object Resolve(ChangeGameObjectOrComponentPropertiesEventArgs args)
        {
#if UNITY_6000_4_OR_NEWER
            return EditorUtility.EntityIdToObject(args.entityId);
#else
            return EditorUtility.InstanceIDToObject(args.instanceId);
#endif
        }

        public static UnityEngine.Object Resolve(ChangeAssetObjectPropertiesEventArgs args)
        {
#if UNITY_6000_4_OR_NEWER
            return EditorUtility.EntityIdToObject(args.entityId);
#else
            return EditorUtility.InstanceIDToObject(args.instanceId);
#endif
        }

        public static UnityEngine.Object Resolve(CreateAssetObjectEventArgs args)
        {
#if UNITY_6000_4_OR_NEWER
            return EditorUtility.EntityIdToObject(args.entityId);
#else
            return EditorUtility.InstanceIDToObject(args.instanceId);
#endif
        }
    }
}
