using System;
using System.Collections.Generic;
using System.Globalization;
using Hidano.FacialControl.Domain.Models;

namespace Hidano.FacialControl.Timeline.Tests.Shared
{
    /// <summary>往復検証のシナリオに付けるタグ（どの差がどの Issue に当たるかを追うため）。</summary>
    public static class RecEquivalenceTags
    {
        public const string ExpressionTransition = "expression-transition";
        public const string Gaze = "gaze";
        public const string Analog = "analog";
        public const string ValueProvider = "value-provider";
        public const string LayerWeight = "layer-weight";
        public const string Baseline = "baseline";

        /// <summary>表情のレイヤーが下位レイヤーの BlendShape をどこまで上書きするか（寄与 mask。HID-295）。</summary>
        public const string ContributeMask = "contribute-mask";
    }

    /// <summary>REC の記録 1 本分のシナリオ（ライブに流す入力の台本 <see cref="RecEquivalenceInputScript"/> と、レポート用のイベント一覧）。</summary>
    public sealed class RecEquivalenceScenario
    {
        internal RecEquivalenceScenario(
            string name,
            int seed,
            IReadOnlyList<string> tags,
            double durationSeconds,
            RecEquivalenceInputScript script,
            IReadOnlyList<RecEquivalenceEventInfo> events,
            RecEquivalenceSpec.ProfileVariant profile = null)
        {
            Name = name;
            Seed = seed;
            Tags = tags;
            DurationSeconds = durationSeconds;
            Script = script;
            Events = events;
            Profile = profile ?? RecEquivalenceSpec.ProfileVariant.Standard;
        }

        /// <summary>この記録を再生するキャラクターの Profile の構成（既定は <see cref="RecEquivalenceSpec.ProfileVariant.Standard"/>）。</summary>
        public RecEquivalenceSpec.ProfileVariant Profile { get; }

        public string Name { get; }

        public int Seed { get; }

        public IReadOnlyList<string> Tags { get; }

        public double DurationSeconds { get; }

        /// <summary>ライブのキャラクターへ流す入力の台本（記録開始時の状態と時刻付きの入力）。</summary>
        public RecEquivalenceInputScript Script { get; }

        /// <summary>時刻順のイベント（基準は時刻 0）。レポートで不一致の前後を示すのに使う。</summary>
        public IReadOnlyList<RecEquivalenceEventInfo> Events { get; }

        public bool HasTag(string tag)
        {
            for (int i = 0; i < Tags.Count; i++)
            {
                if (string.Equals(Tags[i], tag, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        public override string ToString()
        {
            return Name;
        }
    }

    public readonly struct RecEquivalenceEventInfo
    {
        public RecEquivalenceEventInfo(double timeSeconds, string description)
        {
            TimeSeconds = timeSeconds;
            Description = description;
        }

        public double TimeSeconds { get; }

        public string Description { get; }

        public override string ToString()
        {
            return TimeSeconds.ToString("0.00000", CultureInfo.InvariantCulture) + " " + Description;
        }
    }

    /// <summary>
    /// シナリオの入力の台本を組み立てる。レイヤー weight の基準は、weight を動かしたレイヤーにだけ宣言値 1 を置く。
    /// </summary>
    public sealed class RecEquivalenceScenarioBuilder
    {
        private readonly string _name;
        private readonly int _seed;
        private readonly double _durationSeconds;
        private readonly List<string> _tags = new List<string>();
        private readonly List<string> _layerIds = new List<string>();
        private readonly List<PendingEvent> _events = new List<PendingEvent>();
        private readonly List<RecEquivalenceInitialState.TriggerEntry> _baselineTriggers = new List<RecEquivalenceInitialState.TriggerEntry>();
        private readonly List<RecEquivalenceInitialState.AnalogEntry> _baselineAnalogs = new List<RecEquivalenceInitialState.AnalogEntry>();
        private readonly List<RecEquivalenceInitialState.ValueProviderEntry> _baselineValueProviders = new List<RecEquivalenceInitialState.ValueProviderEntry>();
        private readonly List<LayerWeightEntry> _baselineLayerWeights = new List<LayerWeightEntry>();
        private readonly List<RecEquivalenceEventInfo> _baselineInfos = new List<RecEquivalenceEventInfo>();
        private bool _hasAnalogExpressionBaseline;
        private RecEquivalenceSpec.ProfileVariant _profile = RecEquivalenceSpec.ProfileVariant.Standard;

        public RecEquivalenceScenarioBuilder(string name, int seed, double durationSeconds)
        {
            if (string.IsNullOrEmpty(name))
            {
                throw new ArgumentException("name must be non-empty.", nameof(name));
            }

            _name = name;
            _seed = seed;
            _durationSeconds = durationSeconds;
        }

        public RecEquivalenceScenarioBuilder Tag(string tag)
        {
            if (!_tags.Contains(tag))
            {
                _tags.Add(tag);
            }

            return this;
        }

        /// <summary>キャラクターの Profile の構成を差し替える（既定は <see cref="RecEquivalenceSpec.ProfileVariant.Standard"/>）。</summary>
        public RecEquivalenceScenarioBuilder WithProfile(RecEquivalenceSpec.ProfileVariant profile)
        {
            _profile = profile ?? throw new ArgumentNullException(nameof(profile));
            return this;
        }

        public RecEquivalenceScenarioBuilder TriggerOn(double timeSeconds, string expressionId)
        {
            Tag(RecEquivalenceTags.ExpressionTransition);
            AddEvent(
                RecEquivalenceInput.TriggerOn(timeSeconds, RecEquivalenceSpec.TriggerSourceId, expressionId),
                "TriggerOn " + expressionId);
            return this;
        }

        public RecEquivalenceScenarioBuilder TriggerOff(double timeSeconds, string expressionId)
        {
            Tag(RecEquivalenceTags.ExpressionTransition);
            AddEvent(
                RecEquivalenceInput.TriggerOff(timeSeconds, RecEquivalenceSpec.TriggerSourceId, expressionId),
                "TriggerOff " + expressionId);
            return this;
        }

        /// <summary>録画開始時に押されていた表情（記録開始前に入力源へ流しておく）。</summary>
        public RecEquivalenceScenarioBuilder BaselineTrigger(params string[] expressionIds)
        {
            Tag(RecEquivalenceTags.Baseline);
            Tag(RecEquivalenceTags.ExpressionTransition);
            _baselineTriggers.Add(new RecEquivalenceInitialState.TriggerEntry(RecEquivalenceSpec.TriggerSourceId, expressionIds));
            _baselineInfos.Add(new RecEquivalenceEventInfo(0d, "Baseline trigger [" + string.Join(", ", expressionIds) + "]"));
            return this;
        }

        /// <summary>録画開始時の目線（記録開始前に入力源へ流しておく）。</summary>
        public RecEquivalenceScenarioBuilder BaselineGaze(float x, float y)
        {
            Tag(RecEquivalenceTags.Baseline);
            Tag(RecEquivalenceTags.Gaze);
            _baselineAnalogs.Add(new RecEquivalenceInitialState.AnalogEntry(RecEquivalenceSpec.GazeSourceId, new[] { x, y }));
            _baselineInfos.Add(new RecEquivalenceEventInfo(0d, "Baseline gaze " + Format(x) + ", " + Format(y)));
            return this;
        }

        public RecEquivalenceScenarioBuilder Gaze(double timeSeconds, float x, float y)
        {
            Tag(RecEquivalenceTags.Gaze);
            AddEvent(
                RecEquivalenceInput.AnalogSample(timeSeconds, RecEquivalenceSpec.GazeSourceId, new[] { x, y }),
                "Gaze " + Format(x) + ", " + Format(y));
            return this;
        }

        /// <summary>
        /// 1 軸の Analog 入力（<c>osc:lt</c>）。実際の記録と同じく、その値を読む消費者（<c>osc:analog</c>。値提供型）の
        /// 出力も値提供型のレコードとして同時刻に載せる。
        /// </summary>
        /// <remarks>
        /// 記録は登録済みの値提供型をすべて観測する（<c>RecBaselineCapture</c> / <c>RecordingUseCase.OnValueProviderSample</c>）ため、
        /// 実際の記録には消費者の出力が必ず入っており、REC 再生は消費者をそのレコードの再生源に差し替える
        /// （<c>RecValueProviderInjector</c>）。消費者のレコードを欠いた記録は REC 再生で Squint が常に 0 になり、実際には起きない
        /// 状態の比較になる。
        /// </remarks>
        public RecEquivalenceScenarioBuilder Analog(double timeSeconds, float value)
        {
            Tag(RecEquivalenceTags.Analog);
            AddEvent(
                RecEquivalenceInput.AnalogSample(timeSeconds, RecEquivalenceSpec.AnalogSourceId, new[] { value }),
                "Analog " + Format(value));

            byte[] squintMask = RecEquivalenceSpec.AnalogExpressionMaskBytes();
            if (!_hasAnalogExpressionBaseline)
            {
                // 記録開始時は lt = 0 で消費者は無効（mask は Expression の BlendShape）。
                _hasAnalogExpressionBaseline = true;
                AddValueProviderBaseline(RecEquivalenceSpec.AnalogExpressionSourceId, false, squintMask, new[] { 0f });
            }

            // AnalogExpressionInputSource の出力: lt が正なら Expression の値 × lt、0 以下なら無効。
            bool isValid = value > 0f;
            AddValueProviderSample(
                RecEquivalenceSpec.AnalogExpressionSourceId,
                timeSeconds,
                isValid,
                null,
                isValid ? new[] { RecEquivalenceSpec.AnalogExpressionValue * value } : null);
            return this;
        }

        /// <summary>値提供型の基準（t=0）。mask はメッシュの BlendShape 数ぶんのビット、values は mask の立った順の値。</summary>
        public RecEquivalenceScenarioBuilder ValueProviderBaseline(bool isValid, byte[] maskBytes, float[] values)
        {
            Tag(RecEquivalenceTags.ValueProvider);
            AddValueProviderBaseline(RecEquivalenceSpec.ValueProviderSourceId, isValid, maskBytes, values);
            return this;
        }

        /// <summary>値提供型の時刻付きレコード（記録と同じ差分形式。空の mask / 値は「従来のまま」）。</summary>
        public RecEquivalenceScenarioBuilder ValueProvider(double timeSeconds, bool isValid, byte[] maskBytes, float[] values)
        {
            Tag(RecEquivalenceTags.ValueProvider);
            AddValueProviderSample(RecEquivalenceSpec.ValueProviderSourceId, timeSeconds, isValid, maskBytes, values);
            return this;
        }

        /// <summary>emotion レイヤーの weight（基準は宣言値 1）。</summary>
        public RecEquivalenceScenarioBuilder LayerWeight(double timeSeconds, float weight)
        {
            Tag(RecEquivalenceTags.LayerWeight);
            if (!_layerIds.Contains(RecEquivalenceSpec.EmotionLayer))
            {
                _layerIds.Add(RecEquivalenceSpec.EmotionLayer);
            }

            AddEvent(
                RecEquivalenceInput.LayerWeightSample(timeSeconds, RecEquivalenceSpec.EmotionLayer, weight),
                "LayerWeight " + RecEquivalenceSpec.EmotionLayer + " " + Format(weight));
            return this;
        }

        public RecEquivalenceScenario Build()
        {
            if (_layerIds.Count > 0 && _baselineLayerWeights.Count == 0)
            {
                for (int i = 0; i < _layerIds.Count; i++)
                {
                    _baselineLayerWeights.Add(new LayerWeightEntry(_layerIds[i], 1f));
                }
            }

            var initialState = new RecEquivalenceInitialState(
                _baselineTriggers,
                _baselineAnalogs,
                _baselineValueProviders,
                _baselineLayerWeights);

            // 入力は時刻の非減少順に流す（同時刻は追加順を保つ安定ソート）。
            var ordered = new List<PendingEvent>(_events.Count);
            for (int i = 0; i < _events.Count; i++)
            {
                int insertAt = ordered.Count;
                while (insertAt > 0 && ordered[insertAt - 1].Input.TimeSeconds > _events[i].Input.TimeSeconds)
                {
                    insertAt--;
                }

                ordered.Insert(insertAt, _events[i]);
            }

            var inputs = new RecEquivalenceInput[ordered.Count];
            var infos = new List<RecEquivalenceEventInfo>(_baselineInfos);
            for (int i = 0; i < ordered.Count; i++)
            {
                inputs[i] = ordered[i].Input;
                infos.Add(new RecEquivalenceEventInfo(ordered[i].Input.TimeSeconds, ordered[i].Description));
            }

            var script = new RecEquivalenceInputScript(initialState, inputs, _durationSeconds);
            return new RecEquivalenceScenario(_name, _seed, _tags.ToArray(), _durationSeconds, script, infos, _profile);
        }

        /// <summary>
        /// 時刻を 1 ms 単位に丸めて 0.41 ms ずらす。1/60・1/120 秒の格子からは常に 77 µs 以上離れるので、
        /// どのフレームでイベントが効くかが浮動小数点の積算誤差で揺れない。
        /// </summary>
        public static double OffGrid(double timeSeconds)
        {
            return Math.Round(timeSeconds * 1000d) / 1000d + 0.00041d;
        }

        private void AddValueProviderBaseline(string sourceId, bool isValid, byte[] maskBytes, float[] values)
        {
            if (values == null)
            {
                throw new ArgumentNullException(nameof(values));
            }

            _baselineValueProviders.Add(new RecEquivalenceInitialState.ValueProviderEntry(sourceId, isValid, maskBytes, values));
            _baselineInfos.Add(new RecEquivalenceEventInfo(
                0d, "Baseline value provider " + sourceId + " valid=" + isValid + " " + FormatValues(maskBytes, values)));
        }

        private void AddValueProviderSample(string sourceId, double timeSeconds, bool isValid, byte[] maskBytes, float[] values)
        {
            maskBytes = maskBytes ?? Array.Empty<byte>();
            values = values ?? Array.Empty<float>();
            AddEvent(
                RecEquivalenceInput.ValueProviderSample(timeSeconds, sourceId, isValid, maskBytes, values),
                "ValueProvider " + sourceId + " valid=" + isValid + " " + FormatValues(maskBytes, values));
        }

        private void AddEvent(RecEquivalenceInput input, string description)
        {
            if (input.TimeSeconds > _durationSeconds)
            {
                throw new ArgumentOutOfRangeException(nameof(input), "event must be within the recording duration.");
            }

            _events.Add(new PendingEvent(input, description));
        }

        private static string Format(float value)
        {
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }

        private static string FormatValues(byte[] maskBytes, float[] values)
        {
            string mask = maskBytes == null || maskBytes.Length == 0 ? "-" : Convert.ToString(maskBytes[0], 2).PadLeft(8, '0');
            var parts = new string[values == null ? 0 : values.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                parts[i] = Format(values[i]);
            }

            return "mask=" + mask + " values=[" + string.Join(", ", parts) + "]";
        }

        private readonly struct PendingEvent
        {
            public PendingEvent(RecEquivalenceInput input, string description)
            {
                Input = input;
                Description = description;
            }

            public RecEquivalenceInput Input { get; }

            public string Description { get; }
        }
    }
}
