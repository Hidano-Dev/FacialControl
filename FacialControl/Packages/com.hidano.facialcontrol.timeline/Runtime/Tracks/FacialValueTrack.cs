using Hidano.FacialControl.Timeline.Adapters;
using Hidano.FacialControl.Timeline.Adapters.Assets;
using Hidano.FacialControl.Timeline.Clips;
using Hidano.FacialControl.Timeline.EditorPreview;
using Hidano.FacialControl.Timeline.Playables;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

namespace Hidano.FacialControl.Timeline.Tracks
{
    /// <summary>
    /// 連続値トラック（Analog / Gaze / 値提供型）。<see cref="FacialCharacterTrack"/> の子に置き、対象は親の binding を使う
    /// （本トラックは Bind を持たない。HID-408）。
    /// </summary>
    [TrackClipType(typeof(FacialValueClip))]
    [TrackColor(0.23f, 0.56f, 0.78f)]
    public sealed class FacialValueTrack : TrackAsset, IPropertyPreview, IFacialTimelineBakeHolder
    {
        [SerializeField] private string channelSubId = string.Empty;
        [SerializeField] private FacialValueChannelKind channelKind = FacialValueChannelKind.Analog;

        // REC に記録された目線ボーンのパス（Animator のルート相対、HID-192）。Gaze トラックのみ。目線ボーンは Play と同じく
        // 目線メニューのジョイント名 → Avatar の目線ボーンで解決し、このパスは AnimationTrack 変換でそれでも決まらない目にだけ使う（HID-292）。
        [SerializeField] private string leftEyeBonePath = string.Empty;
        [SerializeField] private string rightEyeBonePath = string.Empty;

        // REC v2 から書き出した値提供型トラックで、同じ入力源 id がレイヤーごとに違う出力を記録していたときのレイヤー名（HID-583）。
        // 空ならレイヤーを問わない（入力源 id 単位）。現在の再生（入力源 id での乗っ取り）はまだこの値を使わない。
        [SerializeField] private string layerName = string.Empty;

        // 内部キャッシュ（Bake サブアセット）への参照。Exporter / 再ベイクが全 Facial トラックへ同じ参照を書く（D5）。
        [SerializeField, HideInInspector] private FacialTimelineBakeAsset bake;

        public FacialTimelineBakeAsset Bake
        {
            get => bake;
            set => bake = value;
        }

        public string ChannelSubId
        {
            get => channelSubId;
            set => channelSubId = value ?? string.Empty;
        }

        public FacialValueChannelKind ChannelKind
        {
            get => channelKind;
            set => channelKind = value;
        }

        /// <summary>
        /// REC に記録された左目の目線ボーンのパス（Animator のルート相対）。Gaze トラックで REC から書き出したときだけ入る。
        /// Play と Edit プレビューは使わない（目線メニューのジョイント名 → Avatar の目線ボーンで解決する。HID-292）。
        /// AnimationTrack 変換（REC → AnimationClip 書き出しを含む）が、その規則で目線ボーンが決まらない目にだけ使う
        /// （Generic のモデルへの書き出し用。HID-192）。
        /// </summary>
        public string LeftEyeBonePath
        {
            get => leftEyeBonePath ?? string.Empty;
            set => leftEyeBonePath = value ?? string.Empty;
        }

        /// <summary>REC に記録された右目の目線ボーンのパス（Animator のルート相対）。<see cref="LeftEyeBonePath"/> を参照。</summary>
        public string RightEyeBonePath
        {
            get => rightEyeBonePath ?? string.Empty;
            set => rightEyeBonePath = value ?? string.Empty;
        }

        /// <summary>
        /// REC v2 から書き出した値提供型トラックで、同じ入力源 id がレイヤーごとに違う出力を記録していたときの、このトラックのレイヤー名
        /// （空ならレイヤーを問わない）。現在の再生は入力源 id で registry を乗っ取るため、この値はまだ使わない（HID-583）。
        /// </summary>
        public string LayerName
        {
            get => layerName ?? string.Empty;
            set => layerName = value ?? string.Empty;
        }

        public override Playable CreateTrackMixer(PlayableGraph graph, GameObject go, int inputCount)
        {
            ScriptPlayable<FacialValueMixerBehaviour> playable =
                ScriptPlayable<FacialValueMixerBehaviour>.Create(graph, inputCount);
            FacialValueMixerBehaviour behaviour = playable.GetBehaviour();
            behaviour.SetOwnerTrack(this);
            behaviour.Configure(channelSubId, channelKind, CollectClipSamples(this));
            return playable;
        }

        public override void GatherProperties(PlayableDirector director, IPropertyCollector driver)
        {
            FacialTimelineEditorPreviewBridge.GatherProperties?.Invoke(director, this, driver);
        }

        private static FacialValueMixerBehaviour.ClipSample[] CollectClipSamples(FacialValueTrack track)
        {
            if (track == null)
            {
                return Array.Empty<FacialValueMixerBehaviour.ClipSample>();
            }

            var clips = new List<FacialValueMixerBehaviour.ClipSample>();
            foreach (TimelineClip clip in track.GetClips())
            {
                if (!(clip.asset is FacialValueClip valueClip))
                {
                    continue;
                }

                clips.Add(new FacialValueMixerBehaviour.ClipSample(
                    clip.start,
                    clip.end,
                    valueClip.Axes,
                    valueClip.BlendShapeNames,
                    valueClip.BlendShapeIndices,
                    valueClip.Contributes,
                    valueClip.Validity,
                    valueClip.Coverages));
            }

            return clips.Count == 0
                ? Array.Empty<FacialValueMixerBehaviour.ClipSample>()
                : clips.ToArray();
        }
    }
}
