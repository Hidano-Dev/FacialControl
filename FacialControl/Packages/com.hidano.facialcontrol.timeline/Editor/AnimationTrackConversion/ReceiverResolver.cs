using Hidano.FacialControl.Timeline.Adapters;
using UnityEngine.Playables;
using UnityEngine.Timeline;

namespace Hidano.FacialControl.Timeline.Editor.AnimationTrackConversion
{
    /// <summary>
    /// トラックが紐づく Receiver を解決する。対象は祖先の Facial Character トラックに Bind された FacialController で、
    /// 親トラックが無い（旧構造）・Bind されていないトラックは null（シーンから推測しない。HID-408）。
    /// </summary>
    internal sealed class ReceiverResolver
    {
        private readonly PlayableDirector _director;

        public ReceiverResolver(PlayableDirector director)
        {
            _director = director;
        }

        public FacialTimelineReceiver Resolve(TrackAsset track)
        {
            return FacialTimelineEditorPreview.ResolveBoundReceiver(_director, track);
        }
    }
}
