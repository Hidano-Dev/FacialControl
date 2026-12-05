using System.Collections.Generic;

namespace Hidano.FacialControl.Domain.Adapters
{
    /// <summary>
    /// binding が登録する複数のソースを、それぞれ決まったレイヤーの <c>inputSources</c> 宣言へ起動時に自動で補うことを表す。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="IAdapterBindingTargetLayerInput"/> の複数版。InputSystem の Overlay 行のように、
    /// 行ごとに重ね先レイヤーを持つ binding が実装する。Profile アセットは書き換えない。
    /// 補い方は <see cref="Hidano.FacialControl.Domain.Services.TargetLayerInputSourceResolver"/> が決める
    /// （手動宣言を優先・同じ id を 2 回補わない・レイヤー名が空なら先頭レイヤー・無いレイヤーは警告）。
    /// </para>
    /// </remarks>
    public interface IAdapterBindingTargetLayerInputs
    {
        /// <summary>
        /// 補うソースの一覧を返す。
        /// </summary>
        /// <param name="configured">
        /// true なら起動状態に依存しない設定上の一覧（Editor のルーティング表示など）。
        /// false ならランタイムで実際に登録した一覧（起動に失敗した・登録しなかったソースは含めない）。
        /// </param>
        IReadOnlyList<TargetLayerInput> GetTargetLayerInputs(bool configured);
    }

    /// <summary>
    /// <see cref="IAdapterBindingTargetLayerInputs"/> が補う 1 件（どのレイヤーへどのソース id を足すか）。
    /// </summary>
    public readonly struct TargetLayerInput
    {
        public TargetLayerInput(string layerName, string inputSourceId)
        {
            LayerName = layerName;
            InputSourceId = inputSourceId;
        }

        /// <summary>ソースを足すレイヤーの名前。null / 空白なら先頭レイヤー。</summary>
        public string LayerName { get; }

        /// <summary>補うソース id。null / 空白なら何も補わない。</summary>
        public string InputSourceId { get; }
    }
}
