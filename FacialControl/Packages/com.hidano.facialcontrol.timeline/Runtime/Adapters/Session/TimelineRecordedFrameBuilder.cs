using System;
using System.Collections.Generic;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Timeline.Adapters.Assets;
using Hidano.FacialControl.Timeline.Clips;
using Hidano.FacialControl.Timeline.Tracks;
using UnityEngine;
using UnityEngine.Timeline;

namespace Hidano.FacialControl.Timeline.Adapters.Session
{
    /// <summary>
    /// REC v2 から Export した Timeline のトラックの値と、録画由来の付随情報（<see cref="FacialRecordedDownstream"/>）から、
    /// 時刻ごとの「入力源ごとの出力」（<see cref="SourceOutputFrame"/>）を組み立てる（HID-583）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 入力源の値・レイヤー weight・目線はトラックの Clip のカーブを時刻で評価する（ユーザーの編集が効く）。
    /// Expression ごとの適用度・active な Expression の集合・系1・状態入力源・レイヤーの合成への参加は録画のまま使う。
    /// </para>
    /// <para>
    /// トラックの解決は構築時に 1 回だけ行う。<see cref="Build"/> はヒープ確保をしない。メインスレッド専用。
    /// </para>
    /// </remarks>
    public sealed class TimelineRecordedFrameBuilder
    {
        private readonly FacialRecordedDownstream _data;
        private readonly SourceOutputFrame _frame;
        private readonly FacialRecordedDownstream.Scratch _scratch;
        private readonly TimelineClip[][] _slotClips;
        // 値トラックを書き出した入力源か（構築時に決まる）。
        private readonly bool[] _slotHasValueTrack;
        // その時刻に付随情報を当てるか（Build ごとに、値クリップを解決できたかで決める）。
        private readonly bool[] _slotSideInfoEnabled;
        private readonly TimelineClip[][] _gazeClips;
        private readonly TimelineClip[][] _layerWeightClips;
        private readonly float[] _values;
        private readonly bool[] _mask;
        private readonly float[] _coverage;
        private long _frameIndex;

        /// <summary>
        /// 組み立て器を作る。
        /// </summary>
        /// <param name="characterTrack">録画由来の情報を持つ Facial Character トラック。</param>
        public TimelineRecordedFrameBuilder(FacialCharacterTrack characterTrack)
        {
            if (characterTrack == null)
            {
                throw new ArgumentNullException(nameof(characterTrack));
            }

            _data = characterTrack.RecordedDownstream;
            if (!_data.HasData)
            {
                throw new ArgumentException("Facial Character トラックに録画由来の情報がありません。", nameof(characterTrack));
            }

            int layerCount = _data.LayerCount;
            int bs = _data.BlendShapeCount;
            _frame = new SourceOutputFrame(layerCount, _data.SlotsPerLayer, bs, _data.LayoutExpressionIds);
            var gazeIds = new string[_data.GazeEntries.Count];
            var gazeLeft = new bool[gazeIds.Length];
            for (int i = 0; i < gazeIds.Length; i++)
            {
                gazeIds[i] = _data.GazeEntries[i].channelId;
                gazeLeft[i] = _data.GazeEntries[i].isLeftEye;
            }

            _frame.SetGazeLayout(gazeIds, gazeLeft);
            if (_data.StateSourceCapacity > 0)
            {
                _frame.EnsureStateSourceCapacity(_data.StateSourceCapacity);
            }

            _scratch = new FacialRecordedDownstream.Scratch(_data.LayoutExpressionIds.Count);
            _values = new float[bs];
            _mask = new bool[bs];
            _coverage = new float[bs];

            var valueTracks = new List<FacialValueTrack>();
            var weightTracks = new List<FacialLayerWeightTrack>();
            foreach (TrackAsset child in characterTrack.GetChildTracks())
            {
                if (child == null || FacialCharacterTrackBinding.IsMutedInHierarchy(child))
                {
                    continue;
                }

                if (child is FacialValueTrack valueTrack)
                {
                    valueTracks.Add(valueTrack);
                }
                else if (child is FacialLayerWeightTrack weightTrack)
                {
                    weightTracks.Add(weightTrack);
                }
            }

            _slotClips = new TimelineClip[_data.Slots.Count][];
            _slotHasValueTrack = new bool[_data.Slots.Count];
            _slotSideInfoEnabled = new bool[_data.Slots.Count];
            for (int i = 0; i < _slotClips.Length; i++)
            {
                FacialRecordedDownstream.SlotEntry slot = _data.Slots[i];
                _slotHasValueTrack[i] = !string.IsNullOrEmpty(slot.trackChannelSubId);
                _slotClips[i] = string.IsNullOrEmpty(slot.recordedId) || !_slotHasValueTrack[i]
                    ? null
                    : ClipsOf(FindValueTrack(valueTracks, slot.trackChannelSubId, slot.trackLayerName ?? string.Empty, gaze: false));
            }

            _gazeClips = new TimelineClip[gazeIds.Length][];
            for (int i = 0; i < _gazeClips.Length; i++)
            {
                string id = _data.GazeEntries[i].trackChannelSubId;
                _gazeClips[i] = string.IsNullOrEmpty(id) ? null : ClipsOf(FindValueTrack(valueTracks, id, null, gaze: true));
            }

            _layerWeightClips = new TimelineClip[layerCount][];
            for (int l = 0; l < layerCount; l++)
            {
                string layerName = _data.Layers[l].weightTrackLayer;
                if (string.IsNullOrEmpty(layerName))
                {
                    continue;
                }

                foreach (FacialLayerWeightTrack weightTrack in weightTracks)
                {
                    if (string.Equals(weightTrack.LayerName, layerName, StringComparison.Ordinal))
                    {
                        _layerWeightClips[l] = ClipsOf(weightTrack);
                        break;
                    }
                }
            }
        }

        /// <summary>録画の開始時の下流の設定。</summary>
        public Hidano.FacialControl.Domain.Models.DownstreamConfigSnapshot Snapshot => _data.GetSnapshot();

        /// <summary>
        /// 時刻 <paramref name="timeSeconds"/> のフレームを組み立てる。返すフレームは次の呼び出しまで有効（使い回す）。
        /// </summary>
        public SourceOutputFrame Build(double timeSeconds, float deltaTime)
        {
            _frame.BeginRestoredFrame(_frameIndex++, deltaTime);

            for (int l = 0; l < _data.LayerCount; l++)
            {
                float weight = 1f;
                if (TryFindClip(_layerWeightClips[l], timeSeconds, out TimelineClip clip, out float local)
                    && clip.asset is FacialLayerWeightClip weightClip && weightClip.Weight != null)
                {
                    weight = Mathf.Clamp01(weightClip.Weight.Evaluate(local));
                }

                _frame.SetLayerState(l, weight, true);
            }

            int slotsPerLayer = _data.SlotsPerLayer;
            for (int i = 0; i < _slotClips.Length; i++)
            {
                FacialRecordedDownstream.SlotEntry slot = _data.Slots[i];
                if (string.IsNullOrEmpty(slot.recordedId))
                {
                    _slotSideInfoEnabled[i] = false;
                    continue;
                }

                bool valid = EvaluateSlot(_slotClips[i], timeSeconds, out bool clipFound);

                // 値トラックを書き出した入力源は、その時刻に値クリップを解決できたときだけ付随情報（適用度・active 集合）を当てる
                // （トラックのミュート・削除、クリップの削除・短縮で値の無い区間に、OverrideMask の抑止や目線バイアスを残さない。
                // Export の対応表で除外した入力源と同じ扱い）。値トラックを書き出さなかった入力源（値を出さない入力源）は、
                // 付随情報だけを録画のまま使う。
                _slotSideInfoEnabled[i] = !_slotHasValueTrack[i] || clipFound;
                _frame.RestoreSlot(
                    i / slotsPerLayer,
                    i % slotsPerLayer,
                    slot.recordedId,
                    slot.type,
                    valid,
                    _values,
                    _mask,
                    slot.providesCoverage,
                    _coverage);
                _frame.RestoreSlotExpressionWeights(i / slotsPerLayer, i % slotsPerLayer, false, default, default, default);
                _frame.RestoreSlotActiveExpressions(i / slotsPerLayer, i % slotsPerLayer, default);
            }

            _data.ApplyAt(timeSeconds, _frame, _scratch, _slotSideInfoEnabled);

            for (int i = 0; i < _gazeClips.Length; i++)
            {
                if (TryFindClip(_gazeClips[i], timeSeconds, out TimelineClip clip, out float local)
                    && clip.asset is FacialValueClip gazeClip && gazeClip.Axes != null && gazeClip.Axes.Length >= 2)
                {
                    _frame.CaptureGaze(i, true, Evaluate(gazeClip.Axes[0], local), Evaluate(gazeClip.Axes[1], local));
                }
            }

            return _frame;
        }

        /// <param name="clipFound">時刻 <paramref name="timeSeconds"/> に値クリップを解決できたか。</param>
        private bool EvaluateSlot(TimelineClip[] clips, double timeSeconds, out bool clipFound)
        {
            Array.Clear(_values, 0, _values.Length);
            Array.Clear(_mask, 0, _mask.Length);
            Array.Clear(_coverage, 0, _coverage.Length);
            if (!TryFindClip(clips, timeSeconds, out TimelineClip clip, out float local) || !(clip.asset is FacialValueClip valueClip))
            {
                clipFound = false;
                return false;
            }

            clipFound = true;

            bool valid = valueClip.Validity == null || valueClip.Validity.length == 0 || valueClip.Validity.Evaluate(local) >= 0.5f;
            AnimationCurve[] axes = valueClip.Axes;
            int[] indices = valueClip.BlendShapeIndices;
            if (axes == null || indices == null)
            {
                return valid;
            }

            AnimationCurve[] contributes = valueClip.Contributes;
            AnimationCurve[] coverages = valueClip.Coverages;
            int count = axes.Length < indices.Length ? axes.Length : indices.Length;
            for (int a = 0; a < count; a++)
            {
                int k = indices[a];
                if ((uint)k >= (uint)_values.Length)
                {
                    continue;
                }

                _values[k] = Evaluate(axes[a], local);
                _mask[k] = contributes == null || a >= contributes.Length || contributes[a] == null || contributes[a].Evaluate(local) >= 0.5f;
                if (coverages != null && a < coverages.Length)
                {
                    _coverage[k] = Evaluate(coverages[a], local);
                }
            }

            return valid;
        }

        private static float Evaluate(AnimationCurve curve, float local)
        {
            return curve != null ? curve.Evaluate(local) : 0f;
        }

        private static bool TryFindClip(TimelineClip[] clips, double timeSeconds, out TimelineClip found, out float local)
        {
            found = null;
            local = 0f;
            if (clips == null)
            {
                return false;
            }

            for (int i = clips.Length - 1; i >= 0; i--)
            {
                TimelineClip clip = clips[i];
                if (timeSeconds >= clip.start && timeSeconds <= clip.end)
                {
                    found = clip;
                    local = (float)clip.ToLocalTime(timeSeconds);
                    return true;
                }
            }

            return false;
        }

        private static FacialValueTrack FindValueTrack(List<FacialValueTrack> tracks, string channelSubId, string layerName, bool gaze)
        {
            foreach (FacialValueTrack track in tracks)
            {
                if (!string.Equals(track.ChannelSubId, channelSubId, StringComparison.Ordinal))
                {
                    continue;
                }

                if (gaze != (track.ChannelKind == FacialValueChannelKind.Gaze))
                {
                    continue;
                }

                if (layerName != null && !string.Equals(track.LayerName ?? string.Empty, layerName, StringComparison.Ordinal))
                {
                    continue;
                }

                return track;
            }

            return null;
        }

        private static TimelineClip[] ClipsOf(TrackAsset track)
        {
            if (track == null)
            {
                return null;
            }

            var clips = new List<TimelineClip>(track.GetClips());
            clips.Sort((a, b) => a.start.CompareTo(b.start));
            return clips.ToArray();
        }
    }
}
