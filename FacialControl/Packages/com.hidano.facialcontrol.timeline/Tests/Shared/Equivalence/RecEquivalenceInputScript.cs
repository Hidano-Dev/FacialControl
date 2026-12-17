using System;
using System.Collections.Generic;
using Hidano.FacialControl.Domain.Models;

namespace Hidano.FacialControl.Timeline.Tests.Shared
{
    /// <summary>往復検証のシナリオでライブの入力源へ流す入力の種類。</summary>
    public enum RecEquivalenceInputKind
    {
        /// <summary>trigger 入力源の TriggerOn（<see cref="RecEquivalenceInput.SourceId"/> / <see cref="RecEquivalenceInput.ExpressionId"/>）。</summary>
        TriggerOn,

        /// <summary>trigger 入力源の TriggerOff（<see cref="RecEquivalenceInput.SourceId"/> / <see cref="RecEquivalenceInput.ExpressionId"/>）。</summary>
        TriggerOff,

        /// <summary>Analog 入力源の軸値（<see cref="RecEquivalenceInput.Values"/> が軸 0, 1, ... の値）。</summary>
        AnalogSample,

        /// <summary>
        /// 値提供型の状態（<see cref="RecEquivalenceInput.IsValid"/> / <see cref="RecEquivalenceInput.MaskBytes"/> /
        /// <see cref="RecEquivalenceInput.Values"/>。空の mask / 値は「従来のまま」）。
        /// </summary>
        ValueProviderSample,

        /// <summary>レイヤー weight（<see cref="RecEquivalenceInput.LayerId"/> のレイヤーへ <see cref="RecEquivalenceInput.Values"/>[0]）。</summary>
        LayerWeightSample,
    }

    /// <summary>
    /// 往復検証のシナリオの、時刻付きの入力 1 件（ライブのキャラクターの入力源へ流す内容）。
    /// </summary>
    /// <remarks>
    /// 使わない項目は種類によって決まる（trigger なら <see cref="ExpressionId"/>、レイヤー weight なら <see cref="LayerId"/> 等）。
    /// 使わない文字列は null、使わない配列は空。
    /// </remarks>
    public sealed class RecEquivalenceInput
    {
        private readonly float[] _values;
        private readonly byte[] _maskBytes;

        public RecEquivalenceInput(
            double timeSeconds,
            RecEquivalenceInputKind kind,
            string sourceId,
            string expressionId,
            string layerId,
            float[] values,
            byte[] maskBytes,
            bool isValid)
        {
            TimeSeconds = timeSeconds;
            Kind = kind;
            SourceId = sourceId;
            ExpressionId = expressionId;
            LayerId = layerId;
            _values = Copy(values);
            _maskBytes = Copy(maskBytes);
            IsValid = isValid;
        }

        /// <summary>入力を流す時刻（秒。記録の開始が 0）。</summary>
        public double TimeSeconds { get; }

        public RecEquivalenceInputKind Kind { get; }

        /// <summary>入力源 id（レイヤー weight では null）。</summary>
        public string SourceId { get; }

        /// <summary>表情 id（TriggerOn / TriggerOff のみ）。</summary>
        public string ExpressionId { get; }

        /// <summary>レイヤー名（LayerWeightSample のみ）。</summary>
        public string LayerId { get; }

        /// <summary>軸値・値提供型の値・レイヤー weight（種類による）。</summary>
        public IReadOnlyList<float> Values => _values;

        /// <summary>値提供型の LSB-first の mask（空なら「従来のまま」）。</summary>
        public IReadOnlyList<byte> MaskBytes => _maskBytes;

        /// <summary><see cref="Values"/> を割り当てなしで返す。</summary>
        public ReadOnlySpan<float> ValuesSpan => _values;

        /// <summary><see cref="MaskBytes"/> を割り当てなしで返す。</summary>
        public ReadOnlySpan<byte> MaskBytesSpan => _maskBytes;

        /// <summary>値提供型の有効フラグ（ValueProviderSample のみ）。</summary>
        public bool IsValid { get; }

        public static RecEquivalenceInput TriggerOn(double timeSeconds, string sourceId, string expressionId)
        {
            return new RecEquivalenceInput(timeSeconds, RecEquivalenceInputKind.TriggerOn, sourceId, expressionId, null, null, null, false);
        }

        public static RecEquivalenceInput TriggerOff(double timeSeconds, string sourceId, string expressionId)
        {
            return new RecEquivalenceInput(timeSeconds, RecEquivalenceInputKind.TriggerOff, sourceId, expressionId, null, null, null, false);
        }

        public static RecEquivalenceInput AnalogSample(double timeSeconds, string sourceId, float[] axes)
        {
            return new RecEquivalenceInput(timeSeconds, RecEquivalenceInputKind.AnalogSample, sourceId, null, null, axes, null, false);
        }

        public static RecEquivalenceInput ValueProviderSample(double timeSeconds, string sourceId, bool isValid, byte[] maskBytes, float[] values)
        {
            return new RecEquivalenceInput(
                timeSeconds, RecEquivalenceInputKind.ValueProviderSample, sourceId, null, null, values, maskBytes, isValid);
        }

        public static RecEquivalenceInput LayerWeightSample(double timeSeconds, string layerId, float weight)
        {
            return new RecEquivalenceInput(
                timeSeconds, RecEquivalenceInputKind.LayerWeightSample, null, null, layerId, new[] { weight }, null, false);
        }

        private static T[] Copy<T>(T[] source)
        {
            if (source == null || source.Length == 0)
            {
                return Array.Empty<T>();
            }

            return (T[])source.Clone();
        }
    }

    /// <summary>
    /// 往復検証のシナリオの、記録開始時（t=0）に入力源へ流しておく状態（押したままの表情・目線などの軸値・値提供型・レイヤー weight）。
    /// </summary>
    public sealed class RecEquivalenceInitialState
    {
        public RecEquivalenceInitialState(
            IEnumerable<TriggerEntry> triggers,
            IEnumerable<AnalogEntry> analogs,
            IEnumerable<ValueProviderEntry> valueProviders,
            IEnumerable<LayerWeightEntry> layerWeights)
        {
            Triggers = ToArray(triggers);
            Analogs = ToArray(analogs);
            ValueProviders = ToArray(valueProviders);
            LayerWeights = ToArray(layerWeights);
        }

        /// <summary>押したままの表情（入力源ごと。押した順）。</summary>
        public IReadOnlyList<TriggerEntry> Triggers { get; }

        /// <summary>Analog 入力源の軸値。</summary>
        public IReadOnlyList<AnalogEntry> Analogs { get; }

        /// <summary>値提供型の状態。</summary>
        public IReadOnlyList<ValueProviderEntry> ValueProviders { get; }

        /// <summary>レイヤー weight。</summary>
        public IReadOnlyList<LayerWeightEntry> LayerWeights { get; }

        private static T[] ToArray<T>(IEnumerable<T> source)
        {
            return source == null ? Array.Empty<T>() : new List<T>(source).ToArray();
        }

        public readonly struct TriggerEntry
        {
            public TriggerEntry(string sourceId, string[] expressionIds)
            {
                SourceId = sourceId;
                ExpressionIds = expressionIds == null ? Array.Empty<string>() : (string[])expressionIds.Clone();
            }

            public string SourceId { get; }

            public IReadOnlyList<string> ExpressionIds { get; }
        }

        public readonly struct AnalogEntry
        {
            public AnalogEntry(string sourceId, float[] axes)
            {
                SourceId = sourceId;
                Axes = axes == null ? Array.Empty<float>() : (float[])axes.Clone();
            }

            public string SourceId { get; }

            public IReadOnlyList<float> Axes { get; }
        }

        public readonly struct ValueProviderEntry
        {
            public ValueProviderEntry(string sourceId, bool isValid, byte[] maskBytes, float[] values)
            {
                SourceId = sourceId;
                IsValid = isValid;
                MaskBytes = maskBytes == null ? Array.Empty<byte>() : (byte[])maskBytes.Clone();
                Values = values == null ? Array.Empty<float>() : (float[])values.Clone();
            }

            public string SourceId { get; }

            public bool IsValid { get; }

            public IReadOnlyList<byte> MaskBytes { get; }

            public IReadOnlyList<float> Values { get; }
        }
    }

    /// <summary>
    /// 往復検証のシナリオの入力の台本（記録開始時の状態と、時刻の非減少順の入力列）。ライブのキャラクターへ流して記録を作る。
    /// </summary>
    public sealed class RecEquivalenceInputScript
    {
        private readonly RecEquivalenceInput[] _inputs;

        public RecEquivalenceInputScript(RecEquivalenceInitialState initialState, IEnumerable<RecEquivalenceInput> inputs, double durationSeconds)
        {
            InitialState = initialState ?? new RecEquivalenceInitialState(null, null, null, null);
            _inputs = inputs == null ? Array.Empty<RecEquivalenceInput>() : new List<RecEquivalenceInput>(inputs).ToArray();
            for (int i = 1; i < _inputs.Length; i++)
            {
                if (_inputs[i].TimeSeconds < _inputs[i - 1].TimeSeconds)
                {
                    throw new ArgumentException("inputs must be sorted by non-decreasing time.", nameof(inputs));
                }
            }

            DurationSeconds = durationSeconds;
        }

        public RecEquivalenceInitialState InitialState { get; }

        /// <summary>時刻の非減少順の入力（同時刻は追加順）。</summary>
        public IReadOnlyList<RecEquivalenceInput> Inputs => _inputs;

        public double DurationSeconds { get; }
    }
}
