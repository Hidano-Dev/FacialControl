using System;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Services;
using UnityEngine.Playables;

namespace Hidano.FacialControl.Timeline.Adapters.Session
{
    /// <summary>
    /// Timeline の再生時刻のフレームを FacialController の記録再生の口へ渡す（HID-583）。
    /// </summary>
    /// <remarks>
    /// FacialController は LateUpdate で <see cref="AdvanceFrame"/> を呼び、返したフレームから下流を録画の開始時の設定
    /// （<see cref="TimelineRecordedFrameBuilder.Snapshot"/>）で計算し直す。時刻は Director の今の時刻を使う
    /// （dt で進めない。シークやループでも Timeline と同じ時刻を出す）。
    /// </remarks>
    public sealed class TimelineRecordedReplaySource : ISourceOutputFrameSource
    {
        private readonly TimelineRecordedFrameBuilder _builder;
        private readonly PlayableDirector _director;

        public TimelineRecordedReplaySource(TimelineRecordedFrameBuilder builder, PlayableDirector director)
        {
            _builder = builder ?? throw new ArgumentNullException(nameof(builder));
            _director = director;
        }

        /// <summary>再生が止められたか（FacialController 側の再初期化・無効化を含む）。</summary>
        public bool Stopped { get; private set; }

        /// <inheritdoc />
        public SourceOutputFrame AdvanceFrame(float deltaTime)
        {
            if (_director == null)
            {
                return null;
            }

            return _builder.Build(_director.time, deltaTime);
        }

        /// <inheritdoc />
        public void OnReplayStopped()
        {
            Stopped = true;
        }
    }
}
