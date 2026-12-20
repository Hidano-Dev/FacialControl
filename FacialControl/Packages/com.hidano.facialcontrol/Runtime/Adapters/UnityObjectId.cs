using UnityEngine;

namespace Hidano.FacialControl.Adapters
{
    /// <summary>
    /// Unity オブジェクトを Editor / Player の起動中に識別する ID を、Unity のバージョンに依らず <see cref="long"/> で返す。
    /// </summary>
    /// <remarks>
    /// <para>Unity 6.4 でオブジェクトの ID が int（instanceID）から EntityId に変わり、6.5 で int 版の API が使えなくなった。
    /// EntityId は int に収まらないため、辞書のキーやログに使う値は long に揃える。</para>
    /// <para>値は同じ起動中の同一性の比較にだけ使う。Editor / Player の再起動をまたいで保存しない（別のオブジェクトに再利用されうる）。
    /// 値の中身（ビットの並び）にも依存しない。</para>
    /// </remarks>
    public static class UnityObjectId
    {
        /// <summary>オブジェクトなし（null）を表す値。</summary>
        public const long None = 0L;

        /// <summary>
        /// <paramref name="obj"/> の ID を返す。null は <see cref="None"/>。破棄済みのオブジェクトは破棄前と同じ値を返す。
        /// </summary>
        public static long Of(Object obj)
        {
            // 破棄済みのオブジェクトも ID は引けるので、Unity の == ではなく参照で null を判定する。
            if (ReferenceEquals(obj, null))
            {
                return None;
            }

#if UNITY_6000_4_OR_NEWER
            return unchecked((long)EntityId.ToULong(obj.GetEntityId()));
#else
            return obj.GetInstanceID();
#endif
        }
    }
}
