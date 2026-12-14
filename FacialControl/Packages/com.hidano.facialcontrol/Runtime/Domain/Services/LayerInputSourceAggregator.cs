using System;
using System.Collections;
using Hidano.FacialControl.Domain.Adapters;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;

namespace Hidano.FacialControl.Domain.Services
{
    /// <summary>
    /// レイヤー毎に複数の <see cref="Hidano.FacialControl.Domain.Interfaces.IInputSource"/> 出力を
    /// 単純和で集約し、最後に <c>[0, 1]</c> へクランプする Domain サービス (2 段パイプラインの前段)。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 毎フレーム 1 回 <see cref="Aggregate(float, Span{LayerBlender.LayerInput})"/> が呼ばれ、
    /// 全 (layer, source) の <c>source.Tick(deltaTime)</c> の後に各 (layer, source) の
    /// <c>source.TryWriteValues(scratch)</c> を呼び出し、
    /// <c>output[k] = clamp01(Σ values_i[k])</c> を per-layer float バッファに書込む。
    /// 入力源ごとの weight は持たない（入力源は常に 1 で足し合わせる。HID-535）。
    /// </para>
    /// <para>
    /// 出力は <see cref="LayerBlender.LayerInput"/> の <see cref="Span{T}"/> として受け取る。
    /// per-layer の <c>float[]</c> はコンストラクタで一度だけ確保して使い回すため
    /// GC アロケーションは発生しない。
    /// </para>
    /// <para>
    /// overlap-only 契約: 各 <c>source.TryWriteValues(scratch)</c> の直前に scratch を
    /// <see cref="Span{T}.Clear"/> でゼロ初期化し、source が BlendShape 個数未満しか書込まない場合も
    /// 未書込インデックスはゼロ寄与として加算されるようにする (前フレームの値が leak しない)。
    /// 無効ソース (戻り値 false) は寄与 0 として扱う。
    /// </para>
    /// <para>
    /// 空レイヤー契約: 当該レイヤーに登録された source が 0 本、または全 source が
    /// <see cref="Hidano.FacialControl.Domain.Interfaces.IInputSource.TryWriteValues"/> で
    /// false を返した場合、そのレイヤーの出力はゼロに保たれ、<see cref="UnityEngine.Debug.LogWarning(object)"/>
    /// がそのレイヤーについてセッション (= Aggregator インスタンス) あたり 1 回だけ発火する。
    /// </para>
    /// <para>
    /// 2 段パイプライン: intra-layer の和 + クランプと、inter-layer の
    /// <see cref="LayerBlender.LayerInput.Weight"/>（レイヤー weight）による優先度ブレンドは独立に適用される。
    /// 呼出側から渡されたレイヤー weight はそのまま <see cref="LayerBlender.LayerInput"/> の <c>weight</c> に載せる。
    /// </para>
    /// </remarks>
    public sealed class LayerInputSourceAggregator
    {
        private readonly LayerInputSourceRegistry _registry;
        private readonly float[][] _perLayerOutput;
        private readonly BitArray[] _perLayerMask;

        // 補間率（HID-544）。補間率を出す入力源があるレイヤーでだけ使う。
        private readonly float[][] _perLayerCoverage;
        private readonly float[] _coverageScratch;
        private readonly bool[] _emptyLayerWarned;
        private readonly LayerBlender.LayerInput[] _layerInputScratch;

        // 観測フック用の InputSourceId の slot 単位キャッシュ (regex 再評価を避ける)。
        private readonly IInputSource[] _cachedSources;
        private readonly InputSourceId[] _cachedSourceIds;
        private readonly int _cachedMaxSourcesPerLayer;
        private ILayerSourceValueObserver _sourceValueObserver;
        private Action _sourcesTicked;

        // 入力源ごとの出力の記録先（HID-580）。null なら記録しない。
        private SourceOutputFrame _captureFrame;
        private ExpressionSuppressionState _captureSuppression;

        public int LayerCount => _registry.LayerCount;

        /// <summary>
        /// Aggregator を構築する。per-layer 出力用の <c>float[]</c> を各レイヤー分
        /// 1 本ずつ確保する (レイヤー数 × blendShapeCount のメモリコスト)。
        /// </summary>
        /// <param name="registry">レイヤー × ソースの対応表 + scratch プール。非 null。</param>
        /// <param name="blendShapeCount">1 レイヤーの出力 BlendShape 個数。0 以上。</param>
        public LayerInputSourceAggregator(LayerInputSourceRegistry registry, int blendShapeCount)
        {
            if (registry == null)
            {
                throw new ArgumentNullException(nameof(registry));
            }

            if (blendShapeCount < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(blendShapeCount), blendShapeCount,
                    "blendShapeCount は 0 以上を指定してください。");
            }

            _registry = registry;

            int layerCount = registry.LayerCount;
            _perLayerOutput = layerCount == 0 ? Array.Empty<float[]>() : new float[layerCount][];
            _perLayerMask = layerCount == 0 ? Array.Empty<BitArray>() : new BitArray[layerCount];
            _perLayerCoverage = layerCount == 0 ? Array.Empty<float[]>() : new float[layerCount][];
            for (int l = 0; l < layerCount; l++)
            {
                _perLayerOutput[l] = blendShapeCount == 0 ? Array.Empty<float>() : new float[blendShapeCount];
                _perLayerMask[l] = new BitArray(blendShapeCount);
                _perLayerCoverage[l] = blendShapeCount == 0 ? Array.Empty<float>() : new float[blendShapeCount];
            }
            _coverageScratch = blendShapeCount == 0 ? Array.Empty<float>() : new float[blendShapeCount];
            _emptyLayerWarned = layerCount == 0 ? Array.Empty<bool>() : new bool[layerCount];
            _layerInputScratch = layerCount == 0
                ? Array.Empty<LayerBlender.LayerInput>()
                : new LayerBlender.LayerInput[layerCount];

            // 容量は「構築時点の registry.LayerCount × registry.MaxSourcesPerLayer」。
            // 以後 registry が TryAddSource で拡張された場合、超過した slot 分の
            // Id は ResolveCachedSourceId 側でフォールバック経路を取る。
            _cachedMaxSourcesPerLayer = registry.MaxSourcesPerLayer;
            int slotCount = layerCount * _cachedMaxSourcesPerLayer;
            _cachedSources = slotCount == 0 ? Array.Empty<IInputSource>() : new IInputSource[slotCount];
            _cachedSourceIds = slotCount == 0 ? Array.Empty<InputSourceId>() : new InputSourceId[slotCount];
            _sourceValueObserver = null;
        }

        /// <summary>
        /// 1 フレーム分の per-layer 集約を行う。
        /// </summary>
        /// <param name="deltaTime">前フレームからの経過秒数 (>= 0)。各 source の <c>Tick</c> にそのまま渡す。</param>
        /// <param name="outputPerLayer">
        /// 書込先。長さは <c>registry.LayerCount</c> と一致する必要がある。
        /// 各要素は <c>new LayerBlender.LayerInput(priority, weight, pooledBuffer)</c> で上書きされる。
        /// </param>
        /// <remarks>
        /// 主ループ:
        /// <list type="number">
        ///   <item>各 layer について per-layer 累積バッファをゼロクリア。</item>
        ///   <item>全 (layer, source) の <c>Tick</c> を先に済ませ、<see cref="SetSourcesTickedCallback"/> の通知を呼ぶ。</item>
        ///   <item>各 (layer, source) について scratch ゼロクリア → <c>TryWriteValues</c> を実行。</item>
        ///   <item>true を返した source の scratch を累積バッファに加算。</item>
        ///   <item>累積バッファを <c>[0, 1]</c> にクランプし、<c>outputPerLayer[l]</c> に <see cref="LayerBlender.LayerInput"/> として代入。</item>
        /// </list>
        /// </remarks>
        public void Aggregate(float deltaTime, Span<LayerBlender.LayerInput> outputPerLayer)
        {
            AggregateInternal(deltaTime, priorities: default, layerWeights: default, outputPerLayer);
        }

        /// <summary>
        /// priorities / layerWeights をレイヤー単位で指定する <see cref="Aggregate(float, Span{LayerBlender.LayerInput})"/>
        /// の overload。2 段パイプラインの前段として使い、後段 (inter-layer blend) に渡す
        /// <see cref="LayerBlender.LayerInput.Priority"/> / <see cref="LayerBlender.LayerInput.Weight"/> を
        /// 呼出側が決めたい場合に用いる。
        /// </summary>
        /// <param name="deltaTime">前フレームからの経過秒数 (>= 0)。</param>
        /// <param name="priorities">レイヤー毎の優先度。長さは <c>registry.LayerCount</c> 以上。</param>
        /// <param name="layerWeights">レイヤー毎の inter-layer weight (0〜1 想定。<see cref="LayerBlender"/> 側で clamp)。
        /// 長さは <c>registry.LayerCount</c> 以上。</param>
        /// <param name="outputPerLayer">書込先。長さは <c>registry.LayerCount</c> と一致する必要がある。</param>
        public void Aggregate(
            float deltaTime,
            ReadOnlySpan<int> priorities,
            ReadOnlySpan<float> layerWeights,
            Span<LayerBlender.LayerInput> outputPerLayer)
        {
            int layerCount = _registry.LayerCount;
            if (priorities.Length < layerCount)
            {
                throw new ArgumentException(
                    $"priorities.Length ({priorities.Length}) は registry.LayerCount ({layerCount}) 以上である必要があります。",
                    nameof(priorities));
            }
            if (layerWeights.Length < layerCount)
            {
                throw new ArgumentException(
                    $"layerWeights.Length ({layerWeights.Length}) は registry.LayerCount ({layerCount}) 以上である必要があります。",
                    nameof(layerWeights));
            }

            AggregateInternal(deltaTime, priorities, layerWeights, outputPerLayer);
        }

        /// <summary>
        /// 2 段パイプラインを 1 呼出しで回すエントリポイント。
        /// per-layer 和 + クランプを行った後、事前確保済みの
        /// <see cref="LayerBlender.LayerInput"/> スクラッチ経由で
        /// <see cref="LayerBlender.Blend(ReadOnlySpan{LayerBlender.LayerInput}, Span{float})"/>
        /// を呼び、最終 BlendShape 配列 (<paramref name="finalOutput"/>) を書込む。
        /// </summary>
        public void AggregateAndBlend(
            float deltaTime,
            ReadOnlySpan<int> priorities,
            ReadOnlySpan<float> layerWeights,
            Span<float> finalOutput)
        {
            int layerCount = _registry.LayerCount;
            var scratchSpan = new Span<LayerBlender.LayerInput>(_layerInputScratch, 0, layerCount);

            Aggregate(deltaTime, priorities, layerWeights, scratchSpan);

            LayerBlender.Blend((ReadOnlySpan<LayerBlender.LayerInput>)scratchSpan, finalOutput);
        }

        /// <summary>
        /// Registers an optional observer for per-source values sampled during aggregation.
        /// Passing <c>null</c> disables the hook.
        /// </summary>
        public void SetSourceValueObserver(ILayerSourceValueObserver observer)
        {
            _sourceValueObserver = observer;
        }

        /// <summary>
        /// 全入力源の <c>Tick</c> を終え、<c>TryWriteValues</c> を始める前に呼ぶ通知を登録する（HID-550）。
        /// このフレームの適用度から決まる値（抑止係数など）を、書込みの前に計算し直すために使う。
        /// <c>null</c> で解除する。
        /// </summary>
        public void SetSourcesTickedCallback(Action callback)
        {
            _sourcesTicked = callback;
        }

        /// <summary>
        /// 入力源ごとの出力の記録先を設定する（HID-580）。<c>null</c> で記録をやめる。
        /// </summary>
        /// <remarks>
        /// 設定中は、各スロットの <c>TryWriteValues</c> の直後に、値と付随情報（validity・ContributeMask・補間率・
        /// Expression ごとの適用度・active な Expression の集合）を <paramref name="frame"/> へ書く。
        /// 全スロットを同じ 1 か所で記録するので、REC を知らない入力源も何も登録せずに記録される。
        /// フレームの開始（<see cref="SourceOutputFrame.BeginFrame"/>）と容量の確保は呼び出し側が行う。
        /// </remarks>
        /// <param name="frame">記録先。</param>
        /// <param name="suppression">抑止を差し引いた適用度の記録に使う抑止の状態。null なら抑止なし。</param>
        public void SetSourceOutputCapture(SourceOutputFrame frame, ExpressionSuppressionState suppression)
        {
            _captureFrame = frame;
            _captureSuppression = frame != null ? suppression : null;
        }

        private void AggregateInternal(
            float deltaTime,
            ReadOnlySpan<int> priorities,
            ReadOnlySpan<float> layerWeights,
            Span<LayerBlender.LayerInput> outputPerLayer)
        {
            int layerCount = _registry.LayerCount;
            bool useCustomPriorities = priorities.Length >= layerCount;
            bool useCustomWeights = layerWeights.Length >= layerCount;
            ILayerSourceValueObserver sourceValueObserver = _sourceValueObserver;
            SourceOutputFrame captureFrame = _captureFrame;

            // 全入力源の時間を先に進める。書込みは全員の Tick の後に行うので、
            // TryWriteValues は他の入力源のこのフレームの状態（抑止元の適用度など）を前提にできる（HID-550）。
            for (int l = 0; l < layerCount; l++)
            {
                int tickSourceCount = _registry.GetSourceCountForLayer(l);
                for (int s = 0; s < tickSourceCount; s++)
                {
                    _registry.GetSource(l, s)?.Tick(deltaTime);
                }
            }

            _sourcesTicked?.Invoke();

            for (int l = 0; l < layerCount; l++)
            {
                var layerOutput = _perLayerOutput[l];
                var layerMask = _perLayerMask[l];
                Array.Clear(layerOutput, 0, layerOutput.Length);
                layerMask.SetAll(false);

                bool hasAnyValidSource = false;
                int sourceCount = _registry.GetSourceCountForLayer(l);
                bool layerUsesCoverage = LayerHasCoverageSource(l, sourceCount);
                float[] layerCoverage = _perLayerCoverage[l];
                if (layerUsesCoverage)
                {
                    Array.Clear(layerCoverage, 0, layerCoverage.Length);
                }

                for (int s = 0; s < sourceCount; s++)
                {
                    var source = _registry.GetSource(l, s);
                    if (source == null)
                    {
                        continue;
                    }

                    var scratchSpan = _registry.GetScratchBuffer(l, s).Span;
                    scratchSpan.Clear();

                    bool sourceIsValid = source.TryWriteValues(scratchSpan);
                    if (sourceValueObserver != null)
                    {
                        sourceValueObserver.OnSourceValuesObserved(
                            layerIdx: l,
                            sourceIdx: s,
                            source: source,
                            sourceId: ResolveCachedSourceId(l, s, source),
                            isValid: sourceIsValid,
                            preWeightValues: scratchSpan);
                    }

                    bool coverageCaptured = false;
                    if (captureFrame != null)
                    {
                        captureFrame.CaptureSlot(l, s, _registry.GetSlotId(l, s), source, sourceIsValid, scratchSpan, _captureSuppression);
                        coverageCaptured = captureFrame.IsSlotPresent(l, s) && captureFrame.SlotProvidesCoverage(l, s);
                    }

                    if (!sourceIsValid)
                    {
                        continue;
                    }

                    hasAnyValidSource = true;
                    layerMask.Or(source.ContributeMask);
                    int len = layerOutput.Length < scratchSpan.Length
                        ? layerOutput.Length
                        : scratchSpan.Length;
                    for (int k = 0; k < len; k++)
                    {
                        layerOutput[k] += scratchSpan[k];
                    }

                    if (layerUsesCoverage)
                    {
                        if (coverageCaptured)
                        {
                            // 記録時に読んだ補間率を使う（補間率の読み出しは 1 フレーム 1 回）。
                            AddCoverage(captureFrame.GetSlotCoverage(l, s), layerCoverage);
                        }
                        else
                        {
                            AccumulateCoverage(source, layerCoverage);
                        }
                    }
                }

                if (!hasAnyValidSource)
                {
                    WarnEmptyLayerOnce(l);
                }

                Clamp01InPlace(layerOutput);
                if (layerUsesCoverage)
                {
                    Clamp01InPlace(layerCoverage);
                }

                if ((uint)l < (uint)outputPerLayer.Length)
                {
                    int priority = useCustomPriorities ? priorities[l] : l;
                    float layerWeight = useCustomWeights ? layerWeights[l] : 1f;
                    outputPerLayer[l] = new LayerBlender.LayerInput(
                        priority: priority,
                        weight: layerWeight,
                        blendShapeValues: layerOutput,
                        contributeMask: layerMask,
                        blendCoverage: layerUsesCoverage ? layerCoverage : null);
                }
            }
        }

        // レイヤー l に補間率を出す入力源があるか（HID-544）。無ければ補間率を作らず従来どおり置き換えで合成する。
        private bool LayerHasCoverageSource(int layerIdx, int sourceCount)
        {
            for (int s = 0; s < sourceCount; s++)
            {
                if (_registry.GetSource(layerIdx, s) is IBlendCoverageSource coverageSource
                    && coverageSource.ProvidesBlendCoverage)
                {
                    return true;
                }
            }
            return false;
        }

        // 有効だった入力源 1 本ぶんの補間率をレイヤーの補間率に足す。
        // 補間率を出さない入力源は、自分の ContributeMask の BlendShape を補間率 1 とする（置き換え）。
        private void AccumulateCoverage(IInputSource source, float[] layerCoverage)
        {
            if (source is IBlendCoverageSource coverageSource && coverageSource.ProvidesBlendCoverage)
            {
                Span<float> scratch = _coverageScratch;
                scratch.Clear();
                coverageSource.WriteBlendCoverage(scratch);
                for (int k = 0; k < layerCoverage.Length; k++)
                {
                    layerCoverage[k] += scratch[k];
                }
                return;
            }

            BitArray mask = source.ContributeMask;
            if (mask == null)
            {
                for (int k = 0; k < layerCoverage.Length; k++)
                {
                    layerCoverage[k] += 1f;
                }
                return;
            }

            int len = layerCoverage.Length < mask.Length ? layerCoverage.Length : mask.Length;
            for (int k = 0; k < len; k++)
            {
                if (mask[k])
                {
                    layerCoverage[k] += 1f;
                }
            }
        }

        private static void AddCoverage(ReadOnlySpan<float> coverage, float[] layerCoverage)
        {
            int len = layerCoverage.Length < coverage.Length ? layerCoverage.Length : coverage.Length;
            for (int k = 0; k < len; k++)
            {
                layerCoverage[k] += coverage[k];
            }
        }

        private static void Clamp01InPlace(float[] values)
        {
            for (int k = 0; k < values.Length; k++)
            {
                float v = values[k];
                if (v < 0f)
                {
                    values[k] = 0f;
                }
                else if (v > 1f)
                {
                    values[k] = 1f;
                }
            }
        }

        /// <summary>
        /// (layer, source) slot に対する <see cref="InputSourceId"/> を返す。
        /// 同一 source 参照が連続で観測される限りは regex 検証を繰返さずキャッシュを返す
        /// (Aggregate 経路の per-frame 0-alloc 契約への寄与)。
        /// </summary>
        /// <remarks>
        /// 構築時点の MaxSourcesPerLayer を超える slot (registry が TryAddSource で拡張)
        /// は cache 対象外。その場合のみフォールバックで都度 <see cref="InputSourceId.TryParse"/> を呼ぶ。
        /// </remarks>
        private InputSourceId ResolveCachedSourceId(int layerIdx, int sourceIdx, IInputSource source)
        {
            // 観測 ID はスロットの同定キー（レイヤー宣言の id = InputSourceRegistry の登録キー）。
            // source.Id は OscInputSource のように常に同じ値のことがあり、宣言 id と一致しない。
            int slot = (layerIdx * _cachedMaxSourcesPerLayer) + sourceIdx;
            if (sourceIdx >= _cachedMaxSourcesPerLayer || (uint)slot >= (uint)_cachedSources.Length)
            {
                InputSourceId.TryParse(_registry.GetSlotId(layerIdx, sourceIdx) ?? source.Id, out var fallback);
                return fallback;
            }

            if (!ReferenceEquals(_cachedSources[slot], source))
            {
                _cachedSources[slot] = source;
                InputSourceId.TryParse(_registry.GetSlotId(layerIdx, sourceIdx) ?? source.Id, out var parsed);
                _cachedSourceIds[slot] = parsed;
            }

            return _cachedSourceIds[slot];
        }

        private void WarnEmptyLayerOnce(int layerIdx)
        {
            if (_emptyLayerWarned[layerIdx])
            {
                return;
            }
            _emptyLayerWarned[layerIdx] = true;
            UnityEngine.Debug.LogWarning(
                $"[LayerInputSourceAggregator] layer {layerIdx}: no valid input source " +
                "(all sources reported IsValid=false or no source registered). " +
                "Output will be zero. This warning is emitted only once per layer per session.");
        }
    }
}
