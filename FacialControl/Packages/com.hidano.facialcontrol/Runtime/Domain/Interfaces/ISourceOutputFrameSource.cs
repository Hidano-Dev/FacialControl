using Hidano.FacialControl.Domain.Services;

namespace Hidano.FacialControl.Domain.Interfaces
{
    /// <summary>
    /// 記録した「入力源ごとの出力」を 1 フレームずつ渡す口（HID-582）。REC の再生側が実装する。
    /// </summary>
    /// <remarks>
    /// <para>
    /// FacialController は再生中、毎フレームの LateUpdate で <see cref="AdvanceFrame"/> を 1 回呼び、返したフレームから
    /// 下流（合成・OverrideMask・抑止・目線のボーン）を記録の開始時の設定で計算し直して出力する。
    /// ライブの入力源は差し替えないので、再生をやめるとライブの出力にそのまま戻る。
    /// </para>
    /// <para>
    /// 呼び出しはすべてメインスレッドから同期で行う。<see cref="AdvanceFrame"/> は毎フレーム呼ばれるので、
    /// 実装はヒープ確保をしないこと。返すフレームは使い回してよい（次の呼び出しまで有効であればよい）。
    /// </para>
    /// </remarks>
    public interface ISourceOutputFrameSource
    {
        /// <summary>
        /// 再生の時刻を <paramref name="deltaTime"/> 秒進め、このフレームに表示する記録のフレームを返す。
        /// 記録の終わりを過ぎても最後のフレームを返し続けてよい（再生の停止までライブの出力は止めたまま）。
        /// </summary>
        /// <param name="deltaTime">前のフレームからの経過秒数。</param>
        /// <returns>表示するフレーム。null なら前のフレームの出力を保つ。</returns>
        SourceOutputFrame AdvanceFrame(float deltaTime);

        /// <summary>
        /// 再生を止めたとき（明示の停止、または FacialController の再初期化・無効化・破棄）に 1 回呼ぶ。
        /// </summary>
        void OnReplayStopped();
    }
}
