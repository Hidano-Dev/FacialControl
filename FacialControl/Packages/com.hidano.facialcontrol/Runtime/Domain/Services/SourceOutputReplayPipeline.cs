using System;
using System.Collections;
using System.Collections.Generic;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;

namespace Hidano.FacialControl.Domain.Services
{
    /// <summary>
    /// 記録した「入力源ごとの出力」（<see cref="SourceOutputFrame"/>）から、下流（レイヤー内の和と clamp・
    /// OverrideMask・レイヤー間の合成・抑止係数）を計算し直す再生用のパイプライン（HID-582）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// REC は入力源ごとの出力を Aggregator の記録点で記録し、再生では下流をライブと同じ計算で作り直す（HID-576 の案 A-2）。
    /// ここは Aggregator の各スロットの <c>TryWriteValues</c> の代わりに、記録したスロットの値と付随情報
    /// （validity・ContributeMask・補間率・Expression ごとの適用度・active な Expression の集合）を読む差し込み口。
    /// 入力源のインスタンスは差し替えない。
    /// </para>
    /// <para>
    /// 設定は記録の開始時の <see cref="DownstreamConfigSnapshot"/> を読み、今の Profile は読まない。
    /// 計算の順序と演算はライブ（<see cref="LayerInputSourceAggregator"/> と <c>LayerUseCase.UpdateWeights</c>）と同じなので、
    /// 同じ BlendShape の並びでは記録時の出力とビット単位で一致する。
    /// </para>
    /// <para>
    /// 出力は今の BlendShape の並び（<c>currentBlendShapeNames</c>）に名前で写す。記録に無い BlendShape は
    /// 今のベース値のままにする。
    /// </para>
    /// <para>
    /// バッファは構築時と、記録のレイアウトが変わったとき（<see cref="SourceOutputFrame.LayoutVersion"/>）だけ確保する。
    /// <see cref="Apply"/> と <see cref="TryGetExpressionWeight"/> はヒープ確保をしない。メインスレッド専用。
    /// </para>
    /// </remarks>
    public sealed class SourceOutputReplayPipeline : IExpressionWeightReader, IExpressionWeightSource
    {
        private readonly DownstreamConfigSnapshot _snapshot;
        private readonly int _blendShapeCount;
        private readonly int _layerCount;
        private readonly int[] _layerPriorities;
        private readonly string[] _layerNames;
        private readonly float[] _baseValues;

        private readonly float[][] _perLayerOutput;
        private readonly BitArray[] _perLayerMask;
        private readonly float[][] _perLayerCoverage;
        private readonly bool[] _layerSuppressed;
        private readonly LayerBlender.LayerInput[] _layerInputs;
        private readonly LayerBlender.LayerInput[] _filteredLayerInputs;
        private readonly float[] _snapshotOutput;

        // 今の BlendShape の並びへの写し。_currentToSnapshot[i] = 記録の index（無ければ -1）。
        private readonly float[] _output;
        private readonly int[] _currentToSnapshot;
        private readonly bool _identityMapping;

        // 抑止係数（記録の開始時の抑止リストから）。抑止リストを持つ Expression が無ければ null（ライブと同じ）。
        private readonly ExpressionSuppressionState _suppression;

        // 記録のレイアウトの Expression ハンドル → スナップショットの Expression index（無ければ -1）。
        private int[] _handleToExpression = Array.Empty<int>();
        private SourceOutputFrame _layoutFrame;
        private int _layoutVersion = int.MinValue;

        private SourceOutputFrame _frame;

        // 記録の適用度（Expression ハンドルごと・抑止を差し引く／引かない）のフレーム内メモ（HID-586）。
        // 1 回の読み出しはスロット数ぶん走査するので、目線バイアスのように同じフレームで何度も読む呼び出し元があっても、
        // 1 フレームの走査は「記録の適用度の表の大きさ」で頭打ちにする。添字は handle * 2 + (抑止を差し引くなら 1)。
        private int[] _weightMemoStamps = Array.Empty<int>();
        private float[] _weightMemoValues = Array.Empty<float>();
        private bool[] _weightMemoFound = Array.Empty<bool>();
        private int _weightMemoStamp;

        /// <summary>
        /// 再生用のパイプラインを作る。
        /// </summary>
        /// <param name="snapshot">記録の開始時に固めた下流の設定。</param>
        /// <param name="currentBlendShapeNames">今の BlendShape の並び（出力の並び）。</param>
        /// <param name="currentBaseValues">今のベース値（記録に無い BlendShape の出力）。null は全 0。</param>
        public SourceOutputReplayPipeline(
            DownstreamConfigSnapshot snapshot,
            IReadOnlyList<string> currentBlendShapeNames,
            IReadOnlyList<float> currentBaseValues)
        {
            _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
            if (currentBlendShapeNames == null)
            {
                throw new ArgumentNullException(nameof(currentBlendShapeNames));
            }

            _blendShapeCount = snapshot.BlendShapeNames.Count;
            _layerCount = snapshot.Layers.Count;
            _layerPriorities = new int[_layerCount];
            _layerNames = new string[_layerCount];
            for (int l = 0; l < _layerCount; l++)
            {
                _layerPriorities[l] = snapshot.Layers[l].Priority;
                _layerNames[l] = snapshot.Layers[l].Name;
            }

            _baseValues = new float[_blendShapeCount];
            for (int k = 0; k < _blendShapeCount && k < snapshot.BaseValues.Count; k++)
            {
                _baseValues[k] = snapshot.BaseValues[k];
            }

            _perLayerOutput = new float[_layerCount][];
            _perLayerMask = new BitArray[_layerCount];
            _perLayerCoverage = new float[_layerCount][];
            for (int l = 0; l < _layerCount; l++)
            {
                _perLayerOutput[l] = new float[_blendShapeCount];
                _perLayerMask[l] = new BitArray(_blendShapeCount);
                _perLayerCoverage[l] = new float[_blendShapeCount];
            }

            _layerSuppressed = new bool[_layerCount];
            _layerInputs = new LayerBlender.LayerInput[_layerCount];
            _filteredLayerInputs = new LayerBlender.LayerInput[_layerCount];
            _snapshotOutput = new float[_blendShapeCount];

            int currentCount = currentBlendShapeNames.Count;
            _output = new float[currentCount];
            _currentToSnapshot = new int[currentCount];
            var snapshotIndexByName = new Dictionary<string, int>(_blendShapeCount, StringComparer.Ordinal);
            for (int k = 0; k < _blendShapeCount; k++)
            {
                string name = snapshot.BlendShapeNames[k];
                if (name != null && !snapshotIndexByName.ContainsKey(name))
                {
                    snapshotIndexByName.Add(name, k);
                }
            }

            bool identity = currentCount == _blendShapeCount;
            for (int i = 0; i < currentCount; i++)
            {
                string name = currentBlendShapeNames[i];
                _currentToSnapshot[i] = name != null && snapshotIndexByName.TryGetValue(name, out int k) ? k : -1;
                identity &= _currentToSnapshot[i] == i;
                _output[i] = currentBaseValues != null && i < currentBaseValues.Count ? currentBaseValues[i] : 0f;
            }

            _identityMapping = identity;

            var suppression = new ExpressionSuppressionState(snapshot);
            _suppression = suppression.HasSuppressors ? suppression : null;
        }

        /// <summary>記録の開始時に固めた下流の設定。</summary>
        public DownstreamConfigSnapshot Snapshot => _snapshot;

        /// <summary>
        /// 直近の <see cref="Apply"/> の最終出力（今の BlendShape の並び）。次の <see cref="Apply"/> まで有効。
        /// </summary>
        public ReadOnlySpan<float> Output => _output;

        /// <summary>直近の <see cref="Apply"/> に渡したフレーム。未適用なら null。</summary>
        public SourceOutputFrame CurrentFrame => _frame;

        /// <summary>
        /// 1 フレームぶんの記録から最終出力を計算する。
        /// </summary>
        /// <param name="frame">記録したフレーム。レイアウトは記録の開始時のもの（スナップショットと同じ並び）。</param>
        public void Apply(SourceOutputFrame frame)
        {
            if (frame == null)
            {
                throw new ArgumentNullException(nameof(frame));
            }

            _frame = frame;
            EnsureHandleMap(frame);
            ResetWeightMemo(frame);

            // 抑止係数: ライブは入力源の Tick の後に計算し直した係数で書込み・読み出しをする（HID-550）。
            // 記録の適用度は Tick の後の値なので、同じ値で計算し直す。
            _suppression?.Recompute(this);

            ComputeOverrideMaskSuppression(frame);

            int layerCount = _layerCount < frame.LayerCount ? _layerCount : frame.LayerCount;
            int activeCount = 0;
            for (int l = 0; l < layerCount; l++)
            {
                AggregateLayer(frame, l);
                if (frame.GetLayerParticipates(l) && !_layerSuppressed[l])
                {
                    _filteredLayerInputs[activeCount++] = _layerInputs[l];
                }
            }

            // ライブと同じく、出力をベース表情の値で初期化してから優先度順に合成する。
            Array.Copy(_baseValues, _snapshotOutput, _snapshotOutput.Length);
            if (activeCount > 0)
            {
                LayerBlender.Blend(
                    new ReadOnlySpan<LayerBlender.LayerInput>(_filteredLayerInputs, 0, activeCount),
                    new Span<float>(_snapshotOutput));
            }

            if (_identityMapping)
            {
                Array.Copy(_snapshotOutput, _output, _output.Length);
                return;
            }

            for (int i = 0; i < _output.Length; i++)
            {
                int k = _currentToSnapshot[i];
                if (k >= 0)
                {
                    _output[i] = _snapshotOutput[k];
                }
            }
        }

        /// <summary>
        /// 直近の <see cref="Apply"/> のフレームでの <paramref name="expressionId"/> の適用度を返す。
        /// ライブの <c>LayerUseCase.TryGetExpressionWeight</c> と同じく、記録したスロットのうち適用度を出すものの最大値
        /// （差し替え元の抑止を差し引いた値）に、抑止係数ぶんを差し引いた値。
        /// </summary>
        public bool TryGetExpressionWeight(string expressionId, out float weight)
        {
            bool found = TryGetRecordedWeight(expressionId, suppressed: true, out weight);
            if (found && _suppression != null)
            {
                weight *= 1f - _suppression.GetFactor(expressionId);
            }
            return found;
        }

        /// <inheritdoc />
        /// <remarks>
        /// 抑止係数の計算に使う適用度。ライブと同じく抑止を差し引かない値に、系1 で Activate されていた表情
        /// （抑止で外す前）を適用度 1 として加える。
        /// </remarks>
        float IExpressionWeightReader.ReadExpressionWeight(string expressionId)
        {
            TryGetRecordedWeight(expressionId, suppressed: false, out float weight);
            if (weight < 1f && _frame != null)
            {
                int handle = _frame.FindExpressionHandle(expressionId);
                if (handle >= 0)
                {
                    int count = _frame.System1ActivatedCount;
                    for (int i = 0; i < count; i++)
                    {
                        if (_frame.GetSystem1ActivatedHandle(i) == handle)
                        {
                            return 1f;
                        }
                    }
                }
            }
            return weight;
        }

        private bool TryGetRecordedWeight(string expressionId, bool suppressed, out float weight)
        {
            weight = 0f;
            SourceOutputFrame frame = _frame;
            if (frame == null || string.IsNullOrEmpty(expressionId))
            {
                return false;
            }

            int handle = frame.FindExpressionHandle(expressionId);
            if (handle < 0)
            {
                return false;
            }

            int memo = (handle * 2) + (suppressed ? 1 : 0);
            bool memoUsable = memo < _weightMemoStamps.Length;
            if (memoUsable && _weightMemoStamps[memo] == _weightMemoStamp)
            {
                weight = _weightMemoValues[memo];
                return _weightMemoFound[memo];
            }

            bool found = ScanRecordedWeight(frame, handle, suppressed, out weight);
            if (memoUsable)
            {
                _weightMemoStamps[memo] = _weightMemoStamp;
                _weightMemoValues[memo] = weight;
                _weightMemoFound[memo] = found;
            }

            return found;
        }

        // フレームが変わるたびにメモを無効にする（Expression の数が変わったときだけ確保し直す）。
        private void ResetWeightMemo(SourceOutputFrame frame)
        {
            int size = frame.ExpressionCount * 2;
            if (_weightMemoStamps.Length != size)
            {
                _weightMemoStamps = size == 0 ? Array.Empty<int>() : new int[size];
                _weightMemoValues = size == 0 ? Array.Empty<float>() : new float[size];
                _weightMemoFound = size == 0 ? Array.Empty<bool>() : new bool[size];
                _weightMemoStamp = 0;
            }

            _weightMemoStamp++;
            if (_weightMemoStamp == int.MaxValue)
            {
                Array.Clear(_weightMemoStamps, 0, _weightMemoStamps.Length);
                _weightMemoStamp = 1;
            }
        }

        private static bool ScanRecordedWeight(SourceOutputFrame frame, int handle, bool suppressed, out float weight)
        {
            weight = 0f;
            bool found = false;
            int layerCount = frame.LayerCount;
            int slotsPerLayer = frame.SlotsPerLayer;
            for (int l = 0; l < layerCount; l++)
            {
                for (int s = 0; s < slotsPerLayer; s++)
                {
                    if (!frame.IsSlotPresent(l, s) || !frame.SlotHasExpressionWeights(l, s))
                    {
                        continue;
                    }

                    float sourceWeight;
                    bool handled = suppressed
                        ? frame.TryGetSlotSuppressedExpressionWeight(l, s, handle, out sourceWeight)
                        : frame.TryGetSlotExpressionWeight(l, s, handle, out sourceWeight);
                    if (!handled)
                    {
                        continue;
                    }

                    found = true;
                    if (sourceWeight > weight)
                    {
                        weight = sourceWeight;
                    }
                }
            }

            return SuppressionStateSourceSet.AccumulateRecordedWeight(frame, handle, found, ref weight);
        }

        // ライブの LayerInputSourceAggregator のレイヤー 1 本ぶんと同じ計算を、記録したスロットで行う。
        private void AggregateLayer(SourceOutputFrame frame, int l)
        {
            float[] layerOutput = _perLayerOutput[l];
            BitArray layerMask = _perLayerMask[l];
            float[] layerCoverage = _perLayerCoverage[l];
            Array.Clear(layerOutput, 0, layerOutput.Length);
            layerMask.SetAll(false);

            int slotsPerLayer = frame.SlotsPerLayer;
            bool layerUsesCoverage = false;
            for (int s = 0; s < slotsPerLayer; s++)
            {
                if (frame.IsSlotPresent(l, s) && frame.SlotProvidesCoverage(l, s))
                {
                    layerUsesCoverage = true;
                    break;
                }
            }

            if (layerUsesCoverage)
            {
                Array.Clear(layerCoverage, 0, layerCoverage.Length);
            }

            int bs = frame.BlendShapeCount < _blendShapeCount ? frame.BlendShapeCount : _blendShapeCount;
            for (int s = 0; s < slotsPerLayer; s++)
            {
                if (!frame.IsSlotPresent(l, s) || !frame.IsSlotValid(l, s))
                {
                    continue;
                }

                ReadOnlySpan<float> values = frame.GetSlotValues(l, s);
                ReadOnlySpan<bool> mask = frame.GetSlotContributeMask(l, s);
                for (int k = 0; k < bs; k++)
                {
                    layerOutput[k] += values[k];
                    if (mask[k])
                    {
                        layerMask[k] = true;
                    }
                }

                if (!layerUsesCoverage)
                {
                    continue;
                }

                if (frame.SlotProvidesCoverage(l, s))
                {
                    ReadOnlySpan<float> coverage = frame.GetSlotCoverage(l, s);
                    for (int k = 0; k < bs; k++)
                    {
                        layerCoverage[k] += coverage[k];
                    }
                }
                else
                {
                    // 補間率を出さない入力源は、自分の ContributeMask の BlendShape を補間率 1 とする（置き換え）。
                    for (int k = 0; k < bs; k++)
                    {
                        if (mask[k])
                        {
                            layerCoverage[k] += 1f;
                        }
                    }
                }
            }

            Clamp01InPlace(layerOutput);
            if (layerUsesCoverage)
            {
                Clamp01InPlace(layerCoverage);
            }

            _layerInputs[l] = new LayerBlender.LayerInput(
                priority: _layerPriorities[l],
                weight: frame.GetLayerWeight(l),
                blendShapeValues: layerOutput,
                contributeMask: layerMask,
                blendCoverage: layerUsesCoverage ? layerCoverage : null);
        }

        // ライブの OverrideMask と同じ: レイヤーに接続されたトリガー型入力源（slot 0 の系1 を除く）と、
        // 抑止だけの状態入力源の active な表情が OverrideMask に立てたレイヤー（自分のレイヤーを除く）を合成から外す。
        private void ComputeOverrideMaskSuppression(SourceOutputFrame frame)
        {
            Array.Clear(_layerSuppressed, 0, _layerSuppressed.Length);
            int layerCount = frame.LayerCount;
            int slotsPerLayer = frame.SlotsPerLayer;
            for (int l = 0; l < layerCount; l++)
            {
                for (int s = 1; s < slotsPerLayer; s++)
                {
                    if (!frame.IsSlotPresent(l, s))
                    {
                        continue;
                    }

                    int count = frame.GetSlotActiveExpressionCount(l, s);
                    for (int i = 0; i < count; i++)
                    {
                        ApplyOverrideMask(frame.GetSlotActiveExpressionHandle(l, s, i));
                    }
                }
            }

            int stateCount = frame.StateSourceCount;
            for (int i = 0; i < stateCount; i++)
            {
                int count = frame.GetStateSourceActiveExpressionCount(i);
                for (int j = 0; j < count; j++)
                {
                    ApplyOverrideMask(frame.GetStateSourceActiveExpressionHandle(i, j));
                }
            }
        }

        private void ApplyOverrideMask(int handle)
        {
            if ((uint)handle >= (uint)_handleToExpression.Length)
            {
                return;
            }

            int expressionIndex = _handleToExpression[handle];
            if (expressionIndex < 0)
            {
                return;
            }

            ExpressionConfigSnapshot expression = _snapshot.Expressions[expressionIndex];
            var mask = expression.OverrideMask;
            if (mask == LayerOverrideMask.None)
            {
                return;
            }

            string selfLayer = expression.Layer;
            for (int l = 0; l < _layerCount && l < 32; l++)
            {
                if (_layerNames[l] == selfLayer)
                {
                    continue;
                }
                if (((int)mask & (1 << l)) != 0)
                {
                    _layerSuppressed[l] = true;
                }
            }
        }

        // 記録のレイアウトが変わったときだけ、ハンドル → スナップショットの Expression の対応を作り直す（確保はここだけ）。
        private void EnsureHandleMap(SourceOutputFrame frame)
        {
            if (ReferenceEquals(frame, _layoutFrame) && frame.LayoutVersion == _layoutVersion)
            {
                return;
            }

            _layoutFrame = frame;
            _layoutVersion = frame.LayoutVersion;
            int count = frame.ExpressionCount;
            if (_handleToExpression.Length != count)
            {
                _handleToExpression = count == 0 ? Array.Empty<int>() : new int[count];
            }

            var expressions = _snapshot.Expressions;
            for (int h = 0; h < count; h++)
            {
                string id = frame.GetExpressionId(h);
                int found = -1;
                if (h < expressions.Count && expressions[h] != null && string.Equals(expressions[h].Id, id, StringComparison.Ordinal))
                {
                    found = h;
                }
                else
                {
                    for (int i = 0; i < expressions.Count; i++)
                    {
                        if (expressions[i] != null && string.Equals(expressions[i].Id, id, StringComparison.Ordinal))
                        {
                            found = i;
                            break;
                        }
                    }
                }
                _handleToExpression[h] = found;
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
    }
}
