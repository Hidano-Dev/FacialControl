using System;
using System.Collections;
using System.Collections.Generic;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;

namespace Hidano.FacialControl.Domain.Services
{
    /// <summary>
    /// 1 フレームぶんの「入力源ごとの出力」と、下流が読む付随情報を持つ事前確保のバッファ（HID-580）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// REC は入力源ごとの出力で記録する（HID-576 の案 A-2）。記録点は <see cref="LayerInputSourceAggregator"/> の
    /// <c>TryWriteValues</c> の直後の 1 か所で、全スロットの出力がここに入る。利用者が自作した <see cref="IInputSource"/>
    /// も、レイヤーに接続されていれば何も登録せずに記録される。
    /// </para>
    /// <para>
    /// 1 スロット（レイヤー × 入力源）・1 フレームごとに持つもの:
    /// 値（<c>TryWriteValues</c> が書いた BlendShape 値）、validity（その戻り値）、<see cref="IInputSource.ContributeMask"/>、
    /// 補間率（<see cref="IBlendCoverageSource"/>）、Expression ごとの適用度（<see cref="IExpressionWeightSource"/> の生の値と、
    /// <see cref="ISuppressionAwareExpressionWeightSource"/> の抑止を差し引いた値）、active な Expression の集合
    /// （<see cref="IActiveExpressionIdSource"/>）。
    /// </para>
    /// <para>
    /// Aggregator を通らない経路として、レイヤー weight と合成への参加、系1 で Activate された表情（抑止で外す前）、
    /// 抑止だけに登録される状態入力源、目線の入力（xy と validity）も持つ。
    /// </para>
    /// <para>
    /// 再生（HID-582）は同じ形を逆向きに使う: Aggregator が <c>TryWriteValues</c> を呼ぶ代わりにここから値と付随情報を読む。
    /// </para>
    /// <para>
    /// 文字列 id はレイアウトを決めるときに整数のハンドルへ解決する。Expression のハンドルは、
    /// レイアウトに渡した Expression id 列（Profile の宣言順）の index。<see cref="BeginFrame"/> と各記録はヒープ確保をしない。
    /// 確保はレイアウトの作成・変更（<see cref="Relayout"/> / <see cref="EnsureSlotsPerLayer"/> /
    /// <see cref="EnsureStateSourceCapacity"/> / <see cref="SetGazeLayout"/>）のときだけ起きる。
    /// </para>
    /// <para>
    /// メインスレッド専用。記録済みの内容は次の <see cref="BeginFrame"/> まで有効。
    /// </para>
    /// </remarks>
    public sealed class SourceOutputFrame
    {
        private readonly Dictionary<string, int> _expressionHandleById = new Dictionary<string, int>(StringComparer.Ordinal);
        private string[] _expressionIds = Array.Empty<string>();

        // スロット（flat index = layer * SlotsPerLayer + slot）
        private bool[] _slotPresent;
        private string[] _slotIds;
        private InputSourceType[] _slotTypes;
        private bool[] _slotValid;
        private float[] _slotValues;           // [slot * BlendShapeCount + k]
        private bool[] _slotMasks;             // [slot * BlendShapeCount + k]
        private bool[] _slotProvidesCoverage;
        private float[] _slotCoverage;         // [slot * BlendShapeCount + k]
        private bool[] _slotHasWeights;
        private bool[] _slotWeightHandled;     // [slot * ExpressionCount + e]
        private float[] _slotWeights;          // [slot * ExpressionCount + e]
        private float[] _slotSuppressedWeights; // [slot * ExpressionCount + e]
        private int[] _slotActiveCounts;
        private int[] _slotActiveHandles;      // [slot * ExpressionCount + i]

        // レイヤー
        private float[] _layerWeights;
        private bool[] _layerParticipates;

        // 系1 で Activate された表情（抑止で外す前）
        private int _system1Count;
        private int[] _system1Handles;

        // 抑止だけに登録される状態入力源
        private int _stateSourceCapacity;
        private int _stateSourceCount;
        private bool[] _stateWeightHandled;    // [i * ExpressionCount + e]
        private float[] _stateWeights;         // [i * ExpressionCount + e]
        private int[] _stateActiveCounts;
        private int[] _stateActiveHandles;     // [i * ExpressionCount + j]

        // 目線
        private string[] _gazeChannelIds = Array.Empty<string>();
        private bool[] _gazeIsLeftEye = Array.Empty<bool>();
        private bool[] _gazePresent = Array.Empty<bool>();
        private bool[] _gazeValid = Array.Empty<bool>();
        private float[] _gazeX = Array.Empty<float>();
        private float[] _gazeY = Array.Empty<float>();

        // LerpFrom で Expression の並びが違うときの対応表（このフレームの Expression → 相手の Expression。足りないときだけ広げる）。
        private int[] _lerpExpressionMap = Array.Empty<int>();

        /// <summary>
        /// レイアウトを決めてバッファを確保する。
        /// </summary>
        /// <param name="layerCount">レイヤー数（Profile のレイヤー宣言順）。</param>
        /// <param name="slotsPerLayer">1 レイヤーあたりのスロット数（<see cref="LayerInputSourceRegistry.MaxSourcesPerLayer"/>）。</param>
        /// <param name="blendShapeCount">BlendShape 数。</param>
        /// <param name="expressionIds">Expression の id 列。index がハンドルになる。同じ id は先のものを使う。</param>
        public SourceOutputFrame(int layerCount, int slotsPerLayer, int blendShapeCount, IReadOnlyList<string> expressionIds)
        {
            FrameIndex = -1;
            Relayout(layerCount, slotsPerLayer, blendShapeCount, expressionIds);
        }

        /// <summary>レイヤー数。</summary>
        public int LayerCount { get; private set; }

        /// <summary>1 レイヤーあたりのスロット数。</summary>
        public int SlotsPerLayer { get; private set; }

        /// <summary>BlendShape 数。</summary>
        public int BlendShapeCount { get; private set; }

        /// <summary>Expression の数（ハンドルの範囲）。</summary>
        public int ExpressionCount => _expressionIds.Length;

        /// <summary>レイアウトが変わるたびに増える番号。記録側はこれが変わったらレイアウト（id 表）を書き直す。</summary>
        public int LayoutVersion { get; private set; }

        /// <summary>記録したフレームの番号。最初のフレームが 0。記録前は -1。</summary>
        public long FrameIndex { get; private set; }

        /// <summary>このフレームの dt（パイプラインを進めた経過秒数）。</summary>
        public float DeltaTime { get; private set; }

        // ================================================================
        // レイアウト
        // ================================================================

        /// <summary>
        /// レイアウトを作り直す（Profile の切り替えなど）。フレーム番号は続ける。目線と状態入力源のレイアウトは保つ。
        /// </summary>
        public void Relayout(int layerCount, int slotsPerLayer, int blendShapeCount, IReadOnlyList<string> expressionIds)
        {
            if (layerCount < 0) throw new ArgumentOutOfRangeException(nameof(layerCount));
            if (slotsPerLayer < 0) throw new ArgumentOutOfRangeException(nameof(slotsPerLayer));
            if (blendShapeCount < 0) throw new ArgumentOutOfRangeException(nameof(blendShapeCount));

            _expressionHandleById.Clear();
            int expressionCount = expressionIds?.Count ?? 0;
            _expressionIds = expressionCount == 0 ? Array.Empty<string>() : new string[expressionCount];
            for (int i = 0; i < expressionCount; i++)
            {
                string id = expressionIds[i];
                _expressionIds[i] = id;
                if (id != null && !_expressionHandleById.ContainsKey(id))
                {
                    _expressionHandleById.Add(id, i);
                }
            }

            LayerCount = layerCount;
            BlendShapeCount = blendShapeCount;
            _layerWeights = new float[layerCount];
            _layerParticipates = new bool[layerCount];
            _system1Handles = new int[expressionCount];
            _system1Count = 0;

            AllocateSlots(slotsPerLayer);
            AllocateStateSources(_stateSourceCapacity);
        }

        /// <summary>
        /// スロット数が <paramref name="slotsPerLayer"/> に足りなければ作り直す（後付けの入力源で registry が広がったとき）。
        /// 足りていれば何もしない。
        /// </summary>
        public void EnsureSlotsPerLayer(int slotsPerLayer)
        {
            if (slotsPerLayer <= SlotsPerLayer)
            {
                return;
            }

            AllocateSlots(slotsPerLayer);
        }

        /// <summary>状態入力源の容量が <paramref name="count"/> に足りなければ作り直す。</summary>
        public void EnsureStateSourceCapacity(int count)
        {
            if (count <= _stateSourceCapacity)
            {
                return;
            }

            AllocateStateSources(count);
            LayoutVersion++;
        }

        /// <summary>
        /// 目線のエントリ（目ごと）のレイアウトを決める。<paramref name="channelIds"/> と <paramref name="isLeftEye"/> は同じ長さ。
        /// </summary>
        public void SetGazeLayout(IReadOnlyList<string> channelIds, IReadOnlyList<bool> isLeftEye)
        {
            int count = channelIds?.Count ?? 0;
            if (isLeftEye == null || isLeftEye.Count != count)
            {
                throw new ArgumentException("channelIds と isLeftEye は同じ長さにしてください。", nameof(isLeftEye));
            }

            _gazeChannelIds = new string[count];
            _gazeIsLeftEye = new bool[count];
            for (int i = 0; i < count; i++)
            {
                _gazeChannelIds[i] = channelIds[i];
                _gazeIsLeftEye[i] = isLeftEye[i];
            }

            _gazePresent = new bool[count];
            _gazeValid = new bool[count];
            _gazeX = new float[count];
            _gazeY = new float[count];
            LayoutVersion++;
        }

        /// <summary>Expression のハンドル（無ければ -1）。</summary>
        public int FindExpressionHandle(string expressionId)
        {
            return expressionId != null && _expressionHandleById.TryGetValue(expressionId, out int handle) ? handle : -1;
        }

        /// <summary>ハンドルの Expression id。</summary>
        public string GetExpressionId(int handle) => _expressionIds[handle];

        // ================================================================
        // フレーム
        // ================================================================

        /// <summary>
        /// 新しいフレームを始める。フレーム番号を進めて dt を持ち、前のフレームの記録を「無し」に戻す。
        /// </summary>
        public void BeginFrame(float deltaTime)
        {
            FrameIndex++;
            DeltaTime = deltaTime;
            Array.Clear(_slotPresent, 0, _slotPresent.Length);
            Array.Clear(_layerParticipates, 0, _layerParticipates.Length);
            Array.Clear(_gazePresent, 0, _gazePresent.Length);
            _system1Count = 0;
            _stateSourceCount = 0;
        }

        // ================================================================
        // スロットの記録
        // ================================================================

        /// <summary>
        /// 1 スロットの出力と付随情報を記録する。Aggregator が <c>TryWriteValues</c> の直後に呼ぶ。
        /// </summary>
        /// <param name="layerIdx">レイヤー index。</param>
        /// <param name="slotIdx">レイヤー内のスロット index。</param>
        /// <param name="slotId">スロットの同定キー（レイヤー宣言の id）。</param>
        /// <param name="source">入力源。</param>
        /// <param name="isValid"><c>TryWriteValues</c> の戻り値。</param>
        /// <param name="values"><c>TryWriteValues</c> が書いた値（無効ならゼロ）。</param>
        /// <param name="suppression">今の抑止の状態。null なら抑止なし。</param>
        public void CaptureSlot(
            int layerIdx,
            int slotIdx,
            string slotId,
            IInputSource source,
            bool isValid,
            ReadOnlySpan<float> values,
            ExpressionSuppressionState suppression)
        {
            int slot = FlatSlot(layerIdx, slotIdx);
            if (slot < 0 || source == null)
            {
                return;
            }

            _slotPresent[slot] = true;
            _slotIds[slot] = slotId ?? source.Id;
            _slotTypes[slot] = source.Type;
            _slotValid[slot] = isValid;

            int bs = BlendShapeCount;
            int baseIdx = slot * bs;
            var dstValues = new Span<float>(_slotValues, baseIdx, bs);
            dstValues.Clear();
            int len = values.Length < bs ? values.Length : bs;
            values.Slice(0, len).CopyTo(dstValues);

            CaptureMask(source.ContributeMask, baseIdx, bs);

            var coverage = new Span<float>(_slotCoverage, baseIdx, bs);
            coverage.Clear();
            // 補間率を出す入力源かどうかは validity と別に記録する。Aggregator はレイヤーに補間率を出す入力源が
            // 1 本でもあれば（無効でも）補間率つきで合成するため、再生（HID-582）で同じ判定をするのに要る。
            // 補間率の値は有効なときだけ読む。
            bool providesCoverage = source is IBlendCoverageSource coverageSource
                && coverageSource.ProvidesBlendCoverage;
            _slotProvidesCoverage[slot] = providesCoverage;
            if (providesCoverage && isValid)
            {
                ((IBlendCoverageSource)source).WriteBlendCoverage(coverage);
            }

            int e = ExpressionCount;
            int weightBase = slot * e;
            _slotHasWeights[slot] = CaptureWeights(
                source as IExpressionWeightSource,
                suppression,
                _slotWeightHandled,
                _slotWeights,
                _slotSuppressedWeights,
                weightBase);
            _slotActiveCounts[slot] = CaptureActiveSet(source as IActiveExpressionIdSource, _slotActiveHandles, weightBase);
        }

        /// <summary>このフレームにスロットが記録されたか。</summary>
        public bool IsSlotPresent(int layerIdx, int slotIdx)
        {
            int slot = FlatSlot(layerIdx, slotIdx);
            return slot >= 0 && _slotPresent[slot];
        }

        /// <summary>スロットの同定キー。</summary>
        public string GetSlotId(int layerIdx, int slotIdx) => _slotIds[CheckedSlot(layerIdx, slotIdx)];

        /// <summary>スロットの入力源の種別。</summary>
        public InputSourceType GetSlotType(int layerIdx, int slotIdx) => _slotTypes[CheckedSlot(layerIdx, slotIdx)];

        /// <summary>スロットの validity（<c>TryWriteValues</c> の戻り値）。</summary>
        public bool IsSlotValid(int layerIdx, int slotIdx) => _slotValid[CheckedSlot(layerIdx, slotIdx)];

        /// <summary>スロットの値（BlendShape index 順）。</summary>
        public ReadOnlySpan<float> GetSlotValues(int layerIdx, int slotIdx)
        {
            return new ReadOnlySpan<float>(_slotValues, CheckedSlot(layerIdx, slotIdx) * BlendShapeCount, BlendShapeCount);
        }

        /// <summary>スロットの ContributeMask（BlendShape index 順。マスクが null の入力源は全 true）。</summary>
        public ReadOnlySpan<bool> GetSlotContributeMask(int layerIdx, int slotIdx)
        {
            return new ReadOnlySpan<bool>(_slotMasks, CheckedSlot(layerIdx, slotIdx) * BlendShapeCount, BlendShapeCount);
        }

        /// <summary>
        /// スロットの入力源が補間率を出す入力源か（<see cref="IBlendCoverageSource.ProvidesBlendCoverage"/> が true）。
        /// validity とは独立。補間率の値（<see cref="GetSlotCoverage"/>）は有効なスロットでだけ意味を持つ。
        /// </summary>
        public bool SlotProvidesCoverage(int layerIdx, int slotIdx) => _slotProvidesCoverage[CheckedSlot(layerIdx, slotIdx)];

        /// <summary>スロットの補間率（出さないスロットはゼロ）。</summary>
        public ReadOnlySpan<float> GetSlotCoverage(int layerIdx, int slotIdx)
        {
            return new ReadOnlySpan<float>(_slotCoverage, CheckedSlot(layerIdx, slotIdx) * BlendShapeCount, BlendShapeCount);
        }

        /// <summary>スロットの入力源が Expression ごとの適用度を出すか（<see cref="IExpressionWeightSource"/>）。</summary>
        public bool SlotHasExpressionWeights(int layerIdx, int slotIdx) => _slotHasWeights[CheckedSlot(layerIdx, slotIdx)];

        /// <summary>スロットの生の適用度（<see cref="IExpressionWeightSource.TryGetExpressionWeight"/>）。</summary>
        /// <returns>入力源がその Expression を扱うなら true。</returns>
        public bool TryGetSlotExpressionWeight(int layerIdx, int slotIdx, int expressionHandle, out float weight)
        {
            int slot = CheckedSlot(layerIdx, slotIdx);
            return ReadWeight(_slotHasWeights[slot], _slotWeightHandled, _slotWeights, slot * ExpressionCount, expressionHandle, out weight);
        }

        /// <summary>
        /// スロットの、差し替え元の抑止を差し引いた適用度（<see cref="ISuppressionAwareExpressionWeightSource"/>）。
        /// その口を持たない入力源・抑止の無いフレームでは生の適用度と同じ。
        /// </summary>
        public bool TryGetSlotSuppressedExpressionWeight(int layerIdx, int slotIdx, int expressionHandle, out float weight)
        {
            int slot = CheckedSlot(layerIdx, slotIdx);
            return ReadWeight(_slotHasWeights[slot], _slotWeightHandled, _slotSuppressedWeights, slot * ExpressionCount, expressionHandle, out weight);
        }

        /// <summary>スロットの active な Expression の数（Profile に無い id は数えない）。</summary>
        public int GetSlotActiveExpressionCount(int layerIdx, int slotIdx) => _slotActiveCounts[CheckedSlot(layerIdx, slotIdx)];

        /// <summary>スロットの active な Expression の <paramref name="index"/> 番目のハンドル（末尾が最新）。</summary>
        public int GetSlotActiveExpressionHandle(int layerIdx, int slotIdx, int index)
        {
            int slot = CheckedSlot(layerIdx, slotIdx);
            if ((uint)index >= (uint)_slotActiveCounts[slot]) throw new ArgumentOutOfRangeException(nameof(index));
            return _slotActiveHandles[(slot * ExpressionCount) + index];
        }

        // ================================================================
        // レイヤー・系1・状態入力源
        // ================================================================

        /// <summary>
        /// レイヤーのこのフレームの weight と、最終の合成に参加する候補か（OverrideMask の抑制を掛ける前）を記録する。
        /// </summary>
        public void SetLayerState(int layerIdx, float weight, bool participates)
        {
            _layerWeights[layerIdx] = weight;
            _layerParticipates[layerIdx] = participates;
        }

        /// <summary>レイヤーの weight。</summary>
        public float GetLayerWeight(int layerIdx) => _layerWeights[layerIdx];

        /// <summary>レイヤーが合成に参加する候補か（OverrideMask の抑制を掛ける前）。</summary>
        public bool GetLayerParticipates(int layerIdx) => _layerParticipates[layerIdx];

        /// <summary>
        /// 系1（<c>FacialController.Activate</c>）で Activate されている表情を、抑止で外す前の並びで記録する。
        /// 抑止係数の計算は、抑止で外した表情も適用度 1 として読むため。
        /// </summary>
        public void CaptureSystem1Activated(IReadOnlyList<Expression> activated)
        {
            _system1Count = 0;
            if (activated == null)
            {
                return;
            }

            for (int i = 0; i < activated.Count && _system1Count < _system1Handles.Length; i++)
            {
                int handle = FindExpressionHandle(activated[i].Id);
                if (handle >= 0)
                {
                    _system1Handles[_system1Count++] = handle;
                }
            }
        }

        /// <summary>系1 で Activate されている表情の数。</summary>
        public int System1ActivatedCount => _system1Count;

        /// <summary>系1 で Activate されている表情の <paramref name="index"/> 番目のハンドル。</summary>
        public int GetSystem1ActivatedHandle(int index)
        {
            if ((uint)index >= (uint)_system1Count) throw new ArgumentOutOfRangeException(nameof(index));
            return _system1Handles[index];
        }

        /// <summary>
        /// 抑止だけに登録される状態入力源（<c>TryRegisterLayerStateSource</c>）の <paramref name="index"/> 番目を記録する。
        /// 容量は <see cref="EnsureStateSourceCapacity"/> で先に確保しておく。
        /// </summary>
        public void CaptureStateSource(int index, IActiveExpressionIdSource activeSource, IExpressionWeightSource weightSource)
        {
            if ((uint)index >= (uint)_stateSourceCapacity)
            {
                return;
            }

            int baseIdx = index * ExpressionCount;
            CaptureWeights(weightSource, null, _stateWeightHandled, _stateWeights, null, baseIdx);
            _stateActiveCounts[index] = CaptureActiveSet(activeSource, _stateActiveHandles, baseIdx);
        }

        /// <summary>このフレームに記録した状態入力源の数を決める。</summary>
        public void SetStateSourceCount(int count)
        {
            _stateSourceCount = count < 0 ? 0 : (count > _stateSourceCapacity ? _stateSourceCapacity : count);
        }

        /// <summary>このフレームに記録した状態入力源の数。</summary>
        public int StateSourceCount => _stateSourceCount;

        /// <summary>状態入力源の active な Expression の数。</summary>
        public int GetStateSourceActiveExpressionCount(int index) => _stateActiveCounts[CheckedState(index)];

        /// <summary>状態入力源の active な Expression の <paramref name="activeIndex"/> 番目のハンドル。</summary>
        public int GetStateSourceActiveExpressionHandle(int index, int activeIndex)
        {
            int state = CheckedState(index);
            if ((uint)activeIndex >= (uint)_stateActiveCounts[state]) throw new ArgumentOutOfRangeException(nameof(activeIndex));
            return _stateActiveHandles[(state * ExpressionCount) + activeIndex];
        }

        /// <summary>状態入力源の適用度。</summary>
        public bool TryGetStateSourceExpressionWeight(int index, int expressionHandle, out float weight)
        {
            int state = CheckedState(index);
            return ReadWeight(true, _stateWeightHandled, _stateWeights, state * ExpressionCount, expressionHandle, out weight);
        }

        // ================================================================
        // 目線
        // ================================================================

        /// <summary>目線のエントリ数（目ごと）。</summary>
        public int GazeCount => _gazeChannelIds.Length;

        /// <summary>目線のエントリの channel id。</summary>
        public string GetGazeChannelId(int index) => _gazeChannelIds[index];

        /// <summary>目線のエントリが左目か。</summary>
        public bool IsGazeLeftEye(int index) => _gazeIsLeftEye[index];

        /// <summary>
        /// 目線の入力（<c>GazeInputReader.TryReadXY</c> の結果。バイアスを掛ける前）を記録する。
        /// </summary>
        public void CaptureGaze(int index, bool isValid, float x, float y)
        {
            if ((uint)index >= (uint)_gazePresent.Length)
            {
                return;
            }

            _gazePresent[index] = true;
            _gazeValid[index] = isValid;
            _gazeX[index] = isValid ? x : 0f;
            _gazeY[index] = isValid ? y : 0f;
        }

        /// <summary>このフレームに目線のエントリが記録されたか。</summary>
        public bool IsGazePresent(int index) => _gazePresent[index];

        /// <summary>目線の入力が有効だったか。</summary>
        public bool IsGazeValid(int index) => _gazeValid[index];

        /// <summary>目線の入力 x（-1..1）。</summary>
        public float GetGazeX(int index) => _gazeX[index];

        /// <summary>目線の入力 y（-1..1。バイアスを掛ける前）。</summary>
        public float GetGazeY(int index) => _gazeY[index];

        // ================================================================
        // 記録からの復元（HID-581 の読み出し / HID-582 の再生）
        // ================================================================

        /// <summary>
        /// 記録から復元するフレームを始める。<see cref="BeginFrame"/> と同じく前のフレームの記録を「無し」に戻し、
        /// フレーム番号と dt は記録の値にする。
        /// </summary>
        public void BeginRestoredFrame(long frameIndex, float deltaTime)
        {
            FrameIndex = frameIndex - 1;
            BeginFrame(deltaTime);
        }

        /// <summary>
        /// 記録したスロットの出力（値・validity・ContributeMask・補間率）を復元する。
        /// 各 span は BlendShape 数より短ければ残りをゼロ（mask は false）にする。
        /// </summary>
        public void RestoreSlot(
            int layerIdx,
            int slotIdx,
            string slotId,
            InputSourceType type,
            bool isValid,
            ReadOnlySpan<float> values,
            ReadOnlySpan<bool> contributeMask,
            bool providesCoverage,
            ReadOnlySpan<float> coverage)
        {
            int slot = CheckedSlot(layerIdx, slotIdx);
            _slotPresent[slot] = true;
            _slotIds[slot] = slotId;
            _slotTypes[slot] = type;
            _slotValid[slot] = isValid;
            _slotProvidesCoverage[slot] = providesCoverage;

            int bs = BlendShapeCount;
            int baseIdx = slot * bs;
            CopyClamped(values, new Span<float>(_slotValues, baseIdx, bs));
            CopyClamped(contributeMask, new Span<bool>(_slotMasks, baseIdx, bs));
            CopyClamped(coverage, new Span<float>(_slotCoverage, baseIdx, bs));
        }

        /// <summary>
        /// 記録したスロットの Expression ごとの適用度を復元する。<paramref name="hasWeights"/> が false なら全て「扱わない」にする。
        /// 各 span は Expression 数より短ければ残りを「扱わない」・ゼロにする。
        /// </summary>
        public void RestoreSlotExpressionWeights(
            int layerIdx,
            int slotIdx,
            bool hasWeights,
            ReadOnlySpan<bool> handled,
            ReadOnlySpan<float> weights,
            ReadOnlySpan<float> suppressedWeights)
        {
            int slot = CheckedSlot(layerIdx, slotIdx);
            int e = ExpressionCount;
            int baseIdx = slot * e;
            _slotHasWeights[slot] = hasWeights;
            if (!hasWeights)
            {
                Array.Clear(_slotWeightHandled, baseIdx, e);
                Array.Clear(_slotWeights, baseIdx, e);
                Array.Clear(_slotSuppressedWeights, baseIdx, e);
                return;
            }

            CopyClamped(handled, new Span<bool>(_slotWeightHandled, baseIdx, e));
            CopyClamped(weights, new Span<float>(_slotWeights, baseIdx, e));
            CopyClamped(suppressedWeights, new Span<float>(_slotSuppressedWeights, baseIdx, e));
        }

        /// <summary>記録したスロットの active な Expression のハンドル列（末尾が最新）を復元する。範囲外のハンドルは捨てる。</summary>
        public void RestoreSlotActiveExpressions(int layerIdx, int slotIdx, ReadOnlySpan<int> handles)
        {
            int slot = CheckedSlot(layerIdx, slotIdx);
            _slotActiveCounts[slot] = CopyHandles(handles, _slotActiveHandles, slot * ExpressionCount);
        }

        /// <summary>記録した系1 の Activate 集合（ハンドル列）を復元する。範囲外のハンドルは捨てる。</summary>
        public void RestoreSystem1Activated(ReadOnlySpan<int> handles)
        {
            _system1Count = CopyHandles(handles, _system1Handles, 0);
        }

        /// <summary>
        /// 記録した状態入力源の <paramref name="index"/> 番目を復元する。容量は <see cref="EnsureStateSourceCapacity"/> で先に確保しておく。
        /// 数は <see cref="SetStateSourceCount"/> で決める。
        /// </summary>
        public void RestoreStateSource(int index, ReadOnlySpan<bool> handled, ReadOnlySpan<float> weights, ReadOnlySpan<int> activeHandles)
        {
            if ((uint)index >= (uint)_stateSourceCapacity)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }

            int e = ExpressionCount;
            int baseIdx = index * e;
            CopyClamped(handled, new Span<bool>(_stateWeightHandled, baseIdx, e));
            CopyClamped(weights, new Span<float>(_stateWeights, baseIdx, e));
            _stateActiveCounts[index] = CopyHandles(activeHandles, _stateActiveHandles, baseIdx);
        }

        /// <summary>状態入力源の容量（<see cref="EnsureStateSourceCapacity"/> で確保した数）。</summary>
        public int StateSourceCapacity => _stateSourceCapacity;

        // ================================================================
        // 複製と補間（HID-582 の再生）
        // ================================================================

        /// <summary>
        /// <paramref name="source"/> の内容（レイアウトとフレームの記録）をこのフレームへ写す。
        /// レイアウトが同じならヒープ確保をしない（違えば作り直す）。
        /// </summary>
        public void CopyFrom(SourceOutputFrame source)
        {
            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            if (ReferenceEquals(source, this))
            {
                return;
            }

            MatchLayout(source);

            FrameIndex = source.FrameIndex;
            DeltaTime = source.DeltaTime;
            Array.Copy(source._slotPresent, _slotPresent, _slotPresent.Length);
            Array.Copy(source._slotIds, _slotIds, _slotIds.Length);
            Array.Copy(source._slotTypes, _slotTypes, _slotTypes.Length);
            Array.Copy(source._slotValid, _slotValid, _slotValid.Length);
            Array.Copy(source._slotValues, _slotValues, _slotValues.Length);
            Array.Copy(source._slotMasks, _slotMasks, _slotMasks.Length);
            Array.Copy(source._slotProvidesCoverage, _slotProvidesCoverage, _slotProvidesCoverage.Length);
            Array.Copy(source._slotCoverage, _slotCoverage, _slotCoverage.Length);
            Array.Copy(source._slotHasWeights, _slotHasWeights, _slotHasWeights.Length);
            Array.Copy(source._slotWeightHandled, _slotWeightHandled, _slotWeightHandled.Length);
            Array.Copy(source._slotWeights, _slotWeights, _slotWeights.Length);
            Array.Copy(source._slotSuppressedWeights, _slotSuppressedWeights, _slotSuppressedWeights.Length);
            Array.Copy(source._slotActiveCounts, _slotActiveCounts, _slotActiveCounts.Length);
            Array.Copy(source._slotActiveHandles, _slotActiveHandles, _slotActiveHandles.Length);
            Array.Copy(source._layerWeights, _layerWeights, _layerWeights.Length);
            Array.Copy(source._layerParticipates, _layerParticipates, _layerParticipates.Length);
            _system1Count = source._system1Count;
            Array.Copy(source._system1Handles, _system1Handles, _system1Handles.Length);
            _stateSourceCount = source._stateSourceCount;
            Array.Copy(source._stateWeightHandled, _stateWeightHandled, _stateWeightHandled.Length);
            Array.Copy(source._stateWeights, _stateWeights, _stateWeights.Length);
            Array.Copy(source._stateActiveCounts, _stateActiveCounts, _stateActiveCounts.Length);
            Array.Copy(source._stateActiveHandles, _stateActiveHandles, _stateActiveHandles.Length);
            Array.Copy(source._gazePresent, _gazePresent, _gazePresent.Length);
            Array.Copy(source._gazeValid, _gazeValid, _gazeValid.Length);
            Array.Copy(source._gazeX, _gazeX, _gazeX.Length);
            Array.Copy(source._gazeY, _gazeY, _gazeY.Length);
        }

        /// <summary>
        /// <paramref name="from"/> と <paramref name="to"/> の間を <paramref name="t"/>（0..1）で補間したフレームにする。
        /// 離散の情報（validity・ContributeMask・active な集合・系1・参加など）は <paramref name="to"/> のものを使い、
        /// 連続の値（BlendShape 値・補間率・適用度・レイヤー weight・目線の xy）だけを、両方に記録があるところで線形補間する。
        /// スロットは番号ではなく入力源 id で対応づけ（同じレイヤーの中）、<paramref name="from"/> に同じ id が無ければ <paramref name="to"/> の値のまま。
        /// 2 つのレイアウトが違っても（目線の入力源の追加・削除、レイヤーごとのスロット数の変化、Expression の差し替え）、
        /// 入力源 id・レイヤー・Expression id・目線の channel と左右で対応づけられるものは補間する（BlendShape の数が違えば値と補間率は補間しない）。
        /// <paramref name="t"/> が 1 以上なら <paramref name="to"/> と同じ。
        /// </summary>
        /// <remarks>
        /// Timeline に書き出した値・レイヤー weight・目線のカーブは (レイヤー, id)・レイヤー・(channel, 左右) ごとなので、レイアウトが変わる
        /// フレームの間も補間される。REC 再生も同じ対応づけで補間して、両者をそろえる（HID-586）。
        /// レイアウトが同じなら確保しない。Expression の並びが違うときだけ、対応表の配列が足りなければ広げる（レイアウトが変わる区間だけ）。
        /// </remarks>
        public void LerpFrom(SourceOutputFrame from, SourceOutputFrame to, float t)
        {
            if (from == null) throw new ArgumentNullException(nameof(from));
            if (to == null) throw new ArgumentNullException(nameof(to));

            CopyFrom(to);
            if (!(t < 1f) || ReferenceEquals(from, this))
            {
                return;
            }

            if (t < 0f)
            {
                t = 0f;
            }

            bool sameExpressions = HasSameExpressionIds(from);
            if (!sameExpressions)
            {
                BuildExpressionMap(from);
            }

            int bs = BlendShapeCount;
            bool sameBlendShapes = from.BlendShapeCount == bs;
            int e = ExpressionCount;
            int fromE = from.ExpressionCount;
            int perLayer = SlotsPerLayer;
            int slots = _slotPresent.Length;
            for (int slot = 0; slot < slots; slot++)
            {
                if (!_slotPresent[slot])
                {
                    continue;
                }

                // スロットは番号ではなく入力源 id で対応づける（録画中に前の入力源が外れて後ろが詰まると、同じ番号に別の入力源が入る。
                // レイヤーごとのスロット数が変われば番号もずれる）。相手の同じレイヤーに同じ id が無ければ補間しない。
                // Timeline の値トラックも (レイヤー, id) ごとなので同じ規則になる。
                int layer = slot / perLayer;
                int fromSlot = from.FindPresentSlotWithSameId(layer, slot - (layer * perLayer), _slotIds[slot]);
                if (fromSlot < 0)
                {
                    continue;
                }

                if (sameBlendShapes)
                {
                    LerpRange(from._slotValues, fromSlot * bs, _slotValues, slot * bs, bs, t);
                    if (_slotProvidesCoverage[slot] && from._slotProvidesCoverage[fromSlot])
                    {
                        LerpRange(from._slotCoverage, fromSlot * bs, _slotCoverage, slot * bs, bs, t);
                    }
                }

                if (_slotHasWeights[slot] && from._slotHasWeights[fromSlot])
                {
                    LerpExpressions(from._slotWeights, fromSlot * fromE, _slotWeights, slot * e, sameExpressions, t);
                    LerpExpressions(from._slotSuppressedWeights, fromSlot * fromE, _slotSuppressedWeights, slot * e, sameExpressions, t);
                }
            }

            int layers = _layerWeights.Length < from._layerWeights.Length ? _layerWeights.Length : from._layerWeights.Length;
            LerpRange(from._layerWeights, _layerWeights, 0, layers, t);

            int stateCount = _stateSourceCount < from._stateSourceCount ? _stateSourceCount : from._stateSourceCount;
            for (int st = 0; st < stateCount; st++)
            {
                LerpExpressions(from._stateWeights, st * fromE, _stateWeights, st * e, sameExpressions, t);
            }

            // 目線のエントリは channel id と左右で対応づける（目線の入力源が増減すると番号がずれる）。
            bool sameGaze = HasSameGazeLayout(from);
            for (int g = 0; g < _gazePresent.Length; g++)
            {
                int fg = sameGaze ? g : from.FindGazeEntry(_gazeChannelIds[g], _gazeIsLeftEye[g]);
                if (fg >= 0 && _gazePresent[g] && from._gazePresent[fg] && _gazeValid[g] && from._gazeValid[fg])
                {
                    _gazeX[g] = from._gazeX[fg] + ((_gazeX[g] - from._gazeX[fg]) * t);
                    _gazeY[g] = from._gazeY[fg] + ((_gazeY[g] - from._gazeY[fg]) * t);
                }
            }
        }

        // Expression ごとの値を補間する。並びが同じなら同じ番号どうし、違えば Expression id で対応づける（_lerpExpressionMap）。
        private void LerpExpressions(float[] from, int fromStart, float[] to, int toStart, bool sameExpressions, float t)
        {
            int e = ExpressionCount;
            if (sameExpressions)
            {
                LerpRange(from, fromStart, to, toStart, e, t);
                return;
            }

            for (int h = 0; h < e; h++)
            {
                int fh = _lerpExpressionMap[h];
                if (fh >= 0)
                {
                    float a = from[fromStart + fh];
                    to[toStart + h] = a + ((to[toStart + h] - a) * t);
                }
            }
        }

        // このフレームの Expression h → from の同じ id の Expression（無ければ -1）。配列は足りないときだけ広げる。
        private void BuildExpressionMap(SourceOutputFrame from)
        {
            int e = _expressionIds.Length;
            if (_lerpExpressionMap.Length < e)
            {
                _lerpExpressionMap = new int[e];
            }

            for (int h = 0; h < e; h++)
            {
                int found = -1;
                for (int f = 0; f < from._expressionIds.Length; f++)
                {
                    if (string.Equals(from._expressionIds[f], _expressionIds[h], StringComparison.Ordinal))
                    {
                        found = f;
                        break;
                    }
                }

                _lerpExpressionMap[h] = found;
            }
        }

        private bool HasSameExpressionIds(SourceOutputFrame other)
        {
            if (other._expressionIds.Length != _expressionIds.Length)
            {
                return false;
            }

            for (int i = 0; i < _expressionIds.Length; i++)
            {
                if (!string.Equals(other._expressionIds[i], _expressionIds[i], StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        private bool HasSameGazeLayout(SourceOutputFrame other)
        {
            if (other._gazeChannelIds.Length != _gazeChannelIds.Length)
            {
                return false;
            }

            for (int i = 0; i < _gazeChannelIds.Length; i++)
            {
                if (other._gazeIsLeftEye[i] != _gazeIsLeftEye[i]
                    || !string.Equals(other._gazeChannelIds[i], _gazeChannelIds[i], StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        // channel id と左右が同じ目線のエントリ（無ければ -1）。
        private int FindGazeEntry(string channelId, bool isLeftEye)
        {
            for (int g = 0; g < _gazeChannelIds.Length; g++)
            {
                if (_gazeIsLeftEye[g] == isLeftEye && string.Equals(_gazeChannelIds[g], channelId, StringComparison.Ordinal))
                {
                    return g;
                }
            }

            return -1;
        }

        // to[i] = from[i] + (to[i] - from[i]) * t（to はこのフレームの配列で、既に to の値が入っている）。
        private static void LerpRange(float[] from, float[] to, int start, int length, float t)
        {
            LerpRange(from, start, to, start, length, t);
        }

        private static void LerpRange(float[] from, int fromStart, float[] to, int toStart, int length, float t)
        {
            for (int i = 0; i < length; i++)
            {
                float a = from[fromStart + i];
                to[toStart + i] = a + ((to[toStart + i] - a) * t);
            }
        }

        // レイヤー layer で、id が id の記録されたスロットの平坦な番号（無ければ -1）。レイヤーの中の同じ番号 slotInLayer を先に見る。確保はしない。
        private int FindPresentSlotWithSameId(int layer, int slotInLayer, string id)
        {
            int perLayer = SlotsPerLayer;
            if (perLayer <= 0 || layer >= LayerCount)
            {
                return -1;
            }

            int layerStart = layer * perLayer;
            int hint = slotInLayer < perLayer ? layerStart + slotInLayer : -1;
            if (hint >= 0 && _slotPresent[hint] && SameId(_slotIds[hint], id))
            {
                return hint;
            }

            for (int s = layerStart; s < layerStart + perLayer; s++)
            {
                if (s != hint && _slotPresent[s] && SameId(_slotIds[s], id))
                {
                    return s;
                }
            }

            return -1;
        }

        // id は記録の文字列（RecStringTable で共有）なので、参照が同じなら比較を省ける。
        private static bool SameId(string a, string b)
        {
            return ReferenceEquals(a, b) || string.Equals(a, b, StringComparison.Ordinal);
        }

        private bool HasSameLayout(SourceOutputFrame other)
        {
            if (other.LayerCount != LayerCount
                || other.SlotsPerLayer != SlotsPerLayer
                || other.BlendShapeCount != BlendShapeCount
                || other._expressionIds.Length != _expressionIds.Length
                || other._stateSourceCapacity != _stateSourceCapacity)
            {
                return false;
            }

            return HasSameExpressionIds(other) && HasSameGazeLayout(other);
        }

        // レイアウトを source と同じにする（同じなら何もしない。違うときだけ確保する）。
        private void MatchLayout(SourceOutputFrame source)
        {
            if (HasSameLayout(source))
            {
                return;
            }

            Relayout(source.LayerCount, source.SlotsPerLayer, source.BlendShapeCount, source._expressionIds);
            if (source._stateSourceCapacity != _stateSourceCapacity)
            {
                AllocateStateSources(source._stateSourceCapacity);
                LayoutVersion++;
            }

            SetGazeLayout(source._gazeChannelIds, source._gazeIsLeftEye);
        }

        // ================================================================
        // 内部
        // ================================================================

        private static void CopyClamped<T>(ReadOnlySpan<T> source, Span<T> destination)
        {
            destination.Clear();
            int len = source.Length < destination.Length ? source.Length : destination.Length;
            source.Slice(0, len).CopyTo(destination);
        }

        private int CopyHandles(ReadOnlySpan<int> handles, int[] destination, int baseIdx)
        {
            int capacity = ExpressionCount;
            int count = 0;
            for (int i = 0; i < handles.Length && count < capacity; i++)
            {
                int handle = handles[i];
                if ((uint)handle < (uint)capacity)
                {
                    destination[baseIdx + count++] = handle;
                }
            }

            return count;
        }

        private void AllocateSlots(int slotsPerLayer)
        {
            SlotsPerLayer = slotsPerLayer;
            int slots = LayerCount * slotsPerLayer;
            int bs = BlendShapeCount;
            int e = ExpressionCount;
            _slotPresent = new bool[slots];
            _slotIds = new string[slots];
            _slotTypes = new InputSourceType[slots];
            _slotValid = new bool[slots];
            _slotValues = new float[slots * bs];
            _slotMasks = new bool[slots * bs];
            _slotProvidesCoverage = new bool[slots];
            _slotCoverage = new float[slots * bs];
            _slotHasWeights = new bool[slots];
            _slotWeightHandled = new bool[slots * e];
            _slotWeights = new float[slots * e];
            _slotSuppressedWeights = new float[slots * e];
            _slotActiveCounts = new int[slots];
            _slotActiveHandles = new int[slots * e];
            LayoutVersion++;
        }

        private void AllocateStateSources(int capacity)
        {
            _stateSourceCapacity = capacity;
            int e = ExpressionCount;
            _stateWeightHandled = new bool[capacity * e];
            _stateWeights = new float[capacity * e];
            _stateActiveCounts = new int[capacity];
            _stateActiveHandles = new int[capacity * e];
            _stateSourceCount = 0;
        }

        private void CaptureMask(BitArray mask, int baseIdx, int bs)
        {
            if (mask == null)
            {
                for (int k = 0; k < bs; k++)
                {
                    _slotMasks[baseIdx + k] = true;
                }
                return;
            }

            int maskLen = mask.Length;
            for (int k = 0; k < bs; k++)
            {
                _slotMasks[baseIdx + k] = k < maskLen && mask[k];
            }
        }

        private bool CaptureWeights(
            IExpressionWeightSource weightSource,
            ExpressionSuppressionState suppression,
            bool[] handled,
            float[] weights,
            float[] suppressedWeights,
            int baseIdx)
        {
            int e = ExpressionCount;
            if (weightSource == null)
            {
                Array.Clear(handled, baseIdx, e);
                Array.Clear(weights, baseIdx, e);
                if (suppressedWeights != null)
                {
                    Array.Clear(suppressedWeights, baseIdx, e);
                }
                return false;
            }

            var suppressionAware = suppression != null ? weightSource as ISuppressionAwareExpressionWeightSource : null;
            for (int i = 0; i < e; i++)
            {
                string id = _expressionIds[i];
                float weight = 0f;
                bool isHandled = id != null && weightSource.TryGetExpressionWeight(id, out weight);
                handled[baseIdx + i] = isHandled;
                weights[baseIdx + i] = isHandled ? weight : 0f;
                if (suppressedWeights == null)
                {
                    continue;
                }

                float suppressed = isHandled ? weight : 0f;
                if (isHandled && suppressionAware != null
                    && suppressionAware.TryGetSuppressedExpressionWeight(id, suppression, out float suppressedWeight))
                {
                    suppressed = suppressedWeight;
                }
                suppressedWeights[baseIdx + i] = suppressed;
            }

            return true;
        }

        private int CaptureActiveSet(IActiveExpressionIdSource activeSource, int[] handles, int baseIdx)
        {
            IReadOnlyList<string> ids = activeSource?.ActiveExpressionIds;
            if (ids == null)
            {
                return 0;
            }

            int capacity = ExpressionCount;
            int count = 0;
            for (int i = 0; i < ids.Count && count < capacity; i++)
            {
                int handle = FindExpressionHandle(ids[i]);
                if (handle >= 0)
                {
                    handles[baseIdx + count++] = handle;
                }
            }

            return count;
        }

        private bool ReadWeight(bool hasWeights, bool[] handled, float[] weights, int baseIdx, int expressionHandle, out float weight)
        {
            weight = 0f;
            if (!hasWeights || (uint)expressionHandle >= (uint)ExpressionCount)
            {
                return false;
            }

            if (!handled[baseIdx + expressionHandle])
            {
                return false;
            }

            weight = weights[baseIdx + expressionHandle];
            return true;
        }

        private int FlatSlot(int layerIdx, int slotIdx)
        {
            if ((uint)layerIdx >= (uint)LayerCount || (uint)slotIdx >= (uint)SlotsPerLayer)
            {
                return -1;
            }
            return (layerIdx * SlotsPerLayer) + slotIdx;
        }

        private int CheckedSlot(int layerIdx, int slotIdx)
        {
            int slot = FlatSlot(layerIdx, slotIdx);
            if (slot < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(slotIdx), $"slot ({layerIdx}, {slotIdx}) はレイアウトの範囲外です。");
            }
            return slot;
        }

        private int CheckedState(int index)
        {
            if ((uint)index >= (uint)_stateSourceCount)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }
            return index;
        }
    }
}
