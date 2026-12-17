using System.Collections.Generic;
using Hidano.FacialControl.Domain.Models;

namespace Hidano.FacialControl.Domain.Interfaces
{
    /// <summary>
    /// live のレイヤー weight 書き込みを止め、外から値を注入する口（Timeline のレイヤー weight トラック）。
    /// 旧 REC v1 専用だった <c>ResetWeightsToDeclared</c> / <c>TrySetBaselineLayerWeight</c> は HID-586 で削除した。
    /// </summary>
    public interface IWeightInjectionGate
    {
        bool IsLiveWeightSuspended { get; }
        bool LayerNamesAreUnique { get; }
        bool SuspendLiveWeights();
        bool ResumeLiveWeights();
        bool TryInjectLayerWeight(string layerName, float weight);
        void CollectLayerWeights(List<LayerWeightEntry> buffer);
    }
}
