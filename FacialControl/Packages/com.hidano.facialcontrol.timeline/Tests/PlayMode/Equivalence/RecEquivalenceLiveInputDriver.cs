#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using Hidano.FacialControl.Adapters.InputSources;
using Hidano.FacialControl.Adapters.Playable;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Rec.Domain.Interfaces;
using Hidano.FacialControl.Rec.Domain.Models;
using Hidano.FacialControl.Timeline.Tests.Shared;

namespace Hidano.FacialControl.Timeline.Tests.PlayMode
{
    /// <summary>
    /// シナリオの <see cref="RecTimeline"/>（入力の台本）を、ライブのキャラクターの実際の入力源へ流す（HID-549）。
    /// </summary>
    /// <remarks>
    /// <para>流し先は FacialController の registry に登録された入力源そのもの（Profile SO の Fake binding が登録したもの）で、
    /// REC の注入（RecTriggerInjector など）は通さない。録画は実機と同じく入力の観測（trigger の通知・Analog / 値提供型のサンプリング・
    /// レイヤー weight の通知）から作られる。</para>
    /// <list type="bullet">
    ///   <item>TriggerOn / TriggerOff → trigger 入力源の <see cref="ExpressionTriggerInputSourceBase.TriggerOn"/> / <see cref="ExpressionTriggerInputSourceBase.TriggerOff"/></item>
    ///   <item>Analog（<c>osc:lt</c> / <c>osc:gaze</c>）→ <see cref="FakeAnalogInputSource.SetAxis"/></item>
    ///   <item>値提供型（<c>ifm</c>）→ <see cref="FakeLiveValueProvider.Apply"/>。Analog の消費者（<c>osc:analog</c>）のレコードは
    ///     <c>osc:lt</c> から実際の消費者が作るので流さない</item>
    ///   <item>レイヤー weight → <see cref="FacialController.SetLayerWeight"/></item>
    /// </list>
    /// </remarks>
    internal sealed class RecEquivalenceLiveInputDriver
    {
        private readonly FacialController _controller;
        private readonly RecTimeline _script;
        private int _nextEventIndex;

        public RecEquivalenceLiveInputDriver(FacialController controller, RecTimeline script)
        {
            _controller = controller ?? throw new ArgumentNullException(nameof(controller));
            _script = script ?? throw new ArgumentNullException(nameof(script));
        }

        /// <summary>台本の入力をすべて流したか。</summary>
        public bool AppliedAll => _nextEventIndex >= _script.Events.Count;

        /// <summary>録画開始時の状態（押したままの表情・目線・値提供型・レイヤー weight）を入力源に流す。</summary>
        public void ApplyBaseline()
        {
            RecBaselineState baseline = _script.Baseline;
            IReadOnlyList<RecBaselineState.TriggerEntry> triggers = baseline.TriggerEntries;
            for (int i = 0; i < triggers.Count; i++)
            {
                ExpressionTriggerInputSourceBase source = ResolveTrigger(triggers[i].SourceId);
                IReadOnlyList<string> expressionIds = triggers[i].ExpressionIds;
                for (int e = 0; e < expressionIds.Count; e++)
                {
                    source.TriggerOn(expressionIds[e]);
                }
            }

            IReadOnlyList<RecBaselineState.AnalogEntry> analogs = baseline.AnalogEntries;
            for (int i = 0; i < analogs.Count; i++)
            {
                FakeAnalogInputSource source = ResolveAnalog(analogs[i].SourceId);
                IReadOnlyList<float> axes = analogs[i].Axes;
                for (int axis = 0; axis < axes.Count; axis++)
                {
                    source.SetAxis(axis, axes[axis]);
                }
            }

            IReadOnlyList<RecBaselineState.ValueProviderEntry> valueProviders = baseline.ValueProviderEntries;
            for (int i = 0; i < valueProviders.Count; i++)
            {
                RecBaselineState.ValueProviderEntry entry = valueProviders[i];
                if (IsDerivedValueProvider(entry.SourceId))
                {
                    continue;
                }

                ResolveValueProvider(entry.SourceId).Apply(entry.IsValid, ToArray(entry.MaskBytes), ToArray(entry.Values));
            }

            IReadOnlyList<LayerWeightEntry> weights = baseline.LayerWeightEntries;
            for (int i = 0; i < weights.Count; i++)
            {
                _controller.SetLayerWeight(weights[i].LayerName, weights[i].Weight);
            }
        }

        /// <summary>時刻が <paramref name="timeSeconds"/> 以下でまだ流していない入力を、台本の順に流す。</summary>
        public void ApplyUntil(double timeSeconds)
        {
            IReadOnlyList<RecEvent> events = _script.Events;
            while (_nextEventIndex < events.Count && events[_nextEventIndex].TimestampSeconds <= timeSeconds)
            {
                Apply(_nextEventIndex);
                _nextEventIndex++;
            }
        }

        private void Apply(int eventIndex)
        {
            RecEvent evt = _script.Events[eventIndex];
            switch (evt.Kind)
            {
                case RecEventKind.TriggerOn:
                    ResolveTrigger(_script.SourceIds[evt.SourceIdIndex]).TriggerOn(_script.ExpressionIds[evt.ExpressionIdIndex]);
                    break;
                case RecEventKind.TriggerOff:
                    ResolveTrigger(_script.SourceIds[evt.SourceIdIndex]).TriggerOff(_script.ExpressionIds[evt.ExpressionIdIndex]);
                    break;
                case RecEventKind.AnalogSample:
                {
                    FakeAnalogInputSource source = ResolveAnalog(_script.SourceIds[evt.SourceIdIndex]);
                    ReadOnlySpan<float> axes = _script.GetPayloadSpan(eventIndex);
                    for (int axis = 0; axis < axes.Length; axis++)
                    {
                        source.SetAxis(axis, axes[axis]);
                    }

                    break;
                }

                case RecEventKind.ValueProviderSample:
                {
                    string sourceId = _script.SourceIds[evt.SourceIdIndex];
                    if (IsDerivedValueProvider(sourceId))
                    {
                        break;
                    }

                    bool isValid = (evt.Flags & RecValueProviderFlags.IsValid) != 0;
                    ResolveValueProvider(sourceId).Apply(isValid, _script.GetMaskBytesSpan(eventIndex), _script.GetPayloadSpan(eventIndex));
                    break;
                }

                case RecEventKind.LayerWeightSample:
                    _controller.SetLayerWeight(_script.LayerIds[evt.LayerIdIndex], _script.GetPayloadSpan(eventIndex)[0]);
                    break;
                default:
                    throw new NotSupportedException("live driver: 流せない入力の種類です: " + evt.Kind);
            }
        }

        /// <summary>Analog の消費者（<c>osc:analog</c>）の出力。<c>osc:lt</c> を流せば実際の消費者が作る。</summary>
        private static bool IsDerivedValueProvider(string sourceId)
        {
            return string.Equals(sourceId, RecEquivalenceSpec.AnalogExpressionSourceId, StringComparison.Ordinal);
        }

        private ExpressionTriggerInputSourceBase ResolveTrigger(string sourceId)
        {
            if (!_controller.TryGetExpressionTriggerSourceById(sourceId, out ExpressionTriggerInputSourceBase source) || source == null)
            {
                throw new InvalidOperationException("live driver: trigger 入力源が登録されていません: " + sourceId);
            }

            return source;
        }

        private FakeAnalogInputSource ResolveAnalog(string sourceId)
        {
            return Resolve<FakeAnalogInputSource>(sourceId);
        }

        private FakeLiveValueProvider ResolveValueProvider(string sourceId)
        {
            return Resolve<FakeLiveValueProvider>(sourceId);
        }

        private T Resolve<T>(string sourceId)
            where T : class
        {
            IInputSourceRegistry registry = _controller.InputSourceRegistry;
            if (registry == null || !registry.TryResolve(sourceId, out IInputSource source) || !(source is T typed))
            {
                throw new InvalidOperationException("live driver: " + typeof(T).Name + " が登録されていません: " + sourceId);
            }

            return typed;
        }

        private static T[] ToArray<T>(IReadOnlyList<T> list)
        {
            var array = new T[list.Count];
            for (int i = 0; i < array.Length; i++)
            {
                array[i] = list[i];
            }

            return array;
        }
    }

    /// <summary>
    /// ライブ録画の記録クロック。テストが毎フレーム設定するフレームの時刻（REC 再生の経過時間と同じ dt の和）を、
    /// <c>lead</c> 秒だけ手前にして返す（0 未満にはしない）。
    /// </summary>
    internal sealed class LiveFrameClock : IRecClock
    {
        private readonly double _leadSeconds;
        private double _frameTime;

        public LiveFrameClock(double leadSeconds)
        {
            _leadSeconds = leadSeconds;
        }

        public double ElapsedSeconds => Math.Max(0d, _frameTime - _leadSeconds);

        public void Reset()
        {
            _frameTime = 0d;
        }

        public void SetFrameTime(double frameTimeSeconds)
        {
            _frameTime = frameTimeSeconds;
        }
    }
}
#endif
