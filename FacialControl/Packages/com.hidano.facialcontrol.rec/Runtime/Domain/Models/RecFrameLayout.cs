using System;
using System.Collections.Generic;

namespace Hidano.FacialControl.Rec.Domain.Models
{
    /// <summary>
    /// <c>.fcrec</c> v2 のレイアウトのレコード（HID-581）。<see cref="Hidano.FacialControl.Domain.Services.SourceOutputFrame"/> の
    /// レイアウト（レイヤー数・スロット数・BlendShape 数・Expression のハンドル・目線のエントリ）を表す。
    /// </summary>
    /// <remarks>
    /// 録画中に <c>SourceOutputFrame.LayoutVersion</c> が変わったフレームの直前に書かれ、そのフレームから効く。
    /// </remarks>
    public sealed class RecFrameLayout
    {
        public RecFrameLayout(
            long frameIndex,
            int layerCount,
            int slotsPerLayer,
            int blendShapeCount,
            IReadOnlyList<string> expressionIds,
            IReadOnlyList<string> gazeChannelIds,
            IReadOnlyList<bool> gazeIsLeftEye)
        {
            if (layerCount < 0) throw new ArgumentOutOfRangeException(nameof(layerCount));
            if (slotsPerLayer < 0) throw new ArgumentOutOfRangeException(nameof(slotsPerLayer));
            if (blendShapeCount < 0) throw new ArgumentOutOfRangeException(nameof(blendShapeCount));

            int gazeCount = gazeChannelIds?.Count ?? 0;
            if ((gazeIsLeftEye?.Count ?? 0) != gazeCount)
            {
                throw new ArgumentException("gazeChannelIds と gazeIsLeftEye は同じ長さにしてください。", nameof(gazeIsLeftEye));
            }

            FrameIndex = frameIndex;
            LayerCount = layerCount;
            SlotsPerLayer = slotsPerLayer;
            BlendShapeCount = blendShapeCount;
            ExpressionIds = Copy(expressionIds);
            GazeChannelIds = Copy(gazeChannelIds);
            GazeIsLeftEye = Copy(gazeIsLeftEye);
        }

        /// <summary>このレイアウトが効き始めるフレームの番号。</summary>
        public long FrameIndex { get; }

        public int LayerCount { get; }

        public int SlotsPerLayer { get; }

        public int BlendShapeCount { get; }

        /// <summary>Expression の id 列（index がハンドル）。</summary>
        public IReadOnlyList<string> ExpressionIds { get; }

        /// <summary>目線のエントリ（目ごと）の channel id。</summary>
        public IReadOnlyList<string> GazeChannelIds { get; }

        /// <summary>目線のエントリが左目か。</summary>
        public IReadOnlyList<bool> GazeIsLeftEye { get; }

        private static T[] Copy<T>(IReadOnlyList<T> source)
        {
            if (source == null || source.Count == 0)
            {
                return Array.Empty<T>();
            }

            var copy = new T[source.Count];
            for (int i = 0; i < copy.Length; i++)
            {
                copy[i] = source[i];
            }

            return copy;
        }
    }
}
