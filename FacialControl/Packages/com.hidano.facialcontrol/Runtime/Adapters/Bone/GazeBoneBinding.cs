using Hidano.FacialControl.Adapters.ScriptableObject;
using Hidano.FacialControl.Domain.Interfaces;

namespace Hidano.FacialControl.Adapters.Bone
{
    public readonly struct GazeBoneBinding
    {
        public GazeChannel Channel { get; }
        public IAnalogInputSource Source { get; }
        public IAnalogInputSource LeftSource { get; }
        public IAnalogInputSource RightSource { get; }

        /// <summary>
        /// 入力源やバイアスの有無にかかわらず両目を駆動するか。記録した目線の再生（HID-582）で、
        /// 再生時に目線の入力源が無い channel も記録どおりに目を回すために使う。
        /// </summary>
        public bool DrivesBothEyes { get; }

        public GazeBoneBinding(GazeChannel channel, IAnalogInputSource source)
            : this(channel, source, source) { }

        public GazeBoneBinding(GazeChannel channel, IAnalogInputSource leftSource, IAnalogInputSource rightSource)
            : this(channel, leftSource, rightSource, false) { }

        public GazeBoneBinding(GazeChannel channel, IAnalogInputSource leftSource, IAnalogInputSource rightSource, bool drivesBothEyes)
        {
            Channel = channel;
            Source = leftSource ?? rightSource;
            LeftSource = leftSource;
            RightSource = rightSource;
            DrivesBothEyes = drivesBothEyes;
        }
    }
}
