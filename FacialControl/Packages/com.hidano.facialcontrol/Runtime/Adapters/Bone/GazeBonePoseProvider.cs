using System;
using System.Collections.Generic;
using Hidano.FacialControl.Adapters.InputSources;
using Hidano.FacialControl.Adapters.ScriptableObject;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Services;
using UnityEngine;

namespace Hidano.FacialControl.Adapters.Bone
{
    /// <summary>
    /// <see cref="GazeChannel"/> を毎フレーム評価し、左右目ボーンに直接 localRotation を書込む
    /// 目線ボーン専用 provider。アナログ入力 (Vector2) を yaw / pitch 角度に変換し、
    /// 設定された外側/内側/上下の角度制限と、各ボーンについてアセットデータから求めた local 軸を用いて
    /// <c>Quaternion.AngleAxis</c> 合成で姿勢を計算する。
    /// </summary>
    /// <remarks>
    /// <para>
    /// AnalogBonePoseProvider と異なり <see cref="IBonePoseProvider"/> 経由で snapshot を流す
    /// のではなく、bone の <see cref="Transform.localRotation"/> を直接書換える。これは目線回転が
    /// Euler 加算では正しく表現できず、各ボーン固有の rest pose と parent frame 軸を用いた
    /// quaternion 合成が必要なためである。
    /// </para>
    /// <para>
    /// 適用順は <c>localRotation = AngleAxis(yaw, yawAxisLocal) * AngleAxis(pitch, pitchAxisLocal) * Euler(rest)</c>。
    /// yaw を最も外側 (最後に適用) にすることで、視線左右が常に「水平」に動くように見える。
    /// </para>
    /// <para>
    /// 左右非対称制限: input.x が外側方向のとき outerYawAngle、内側方向のとき innerYawAngle で線形駆動する。
    /// 「外側」はキャラの鼻から見て当該の眼が遠ざかる側、すなわち左目では input.x &lt; 0、右目では input.x &gt; 0 の方向。
    /// </para>
    /// <para>
    /// <see cref="Dispose"/> 時には書込み開始前のオリジナル localRotation に各ボーンを復元する。
    /// </para>
    /// <para>
    /// 入力源 (<see cref="IAnalogInputSource"/>) と <see cref="GazeChannel"/> のペアは
    /// <see cref="GazeBoneBinding"/> として呼出側で解決済みの状態で渡す。これにより本クラスは
    /// Unity InputSystem・OSC・ARKit などの具体的な入力方式に依存しない。
    /// </para>
    /// </remarks>
    public sealed class GazeBonePoseProvider : IDisposable
    {
        private readonly EyeBinding[] _bindings;
        private readonly IExpressionWeightSource _expressionWeights;
        private bool _disposed;
        // 目線の入力の記録先（HID-580）。null なら記録しない。
        private SourceOutputFrame _captureFrame;

        /// <summary>
        /// <see cref="GazeBonePoseProvider"/> を構築する。目ごとの目線ボーンと rest 回転・軸は
        /// <paramref name="eyeResolver"/> で構築時に 1 回だけ解決する
        /// (ジョイント名 → 無ければ Avatar の目線ボーン)。<see cref="GazeChannel"/> に保存された
        /// InitialRotation / YawAxisLocal / PitchAxisLocal は使わない。
        /// </summary>
        /// <param name="eyeResolver">目線ボーンの resolver。FacialController が初期化ごとに 1 つ作って使い回す。</param>
        /// <param name="bindings"><see cref="GazeChannel"/> と入力源のペア配列。</param>
        /// <param name="expressionWeights">
        /// 目線バイアス (<see cref="GazeChannel.expressionBiases"/>。HID-532) に使う Expression の適用度。null ならバイアスを掛けない。
        /// </param>
        /// <remarks>
        /// 同じボーンに解決された目は、先の binding (channel 順、左目 → 右目) だけが駆動する。
        /// 複数の channel が同じ目を毎フレーム奪い合わないようにするため。
        /// 入力源の無い binding は、目線バイアスを持つ channel のときだけ両目を駆動する (入力 0 からバイアス分だけ下げる)。
        /// </remarks>
        public GazeBonePoseProvider(
            GazeEyeBoneResolver eyeResolver,
            IReadOnlyList<GazeBoneBinding> bindings,
            IExpressionWeightSource expressionWeights = null)
        {
            if (eyeResolver == null) throw new ArgumentNullException(nameof(eyeResolver));
            if (bindings == null) throw new ArgumentNullException(nameof(bindings));

            _expressionWeights = expressionWeights;

            var list = new List<EyeBinding>(bindings.Count * 2);
            for (int i = 0; i < bindings.Count; i++)
            {
                var cfg = bindings[i].Channel;
                if (cfg == null) continue;
                var leftSource = bindings[i].LeftSource ?? bindings[i].Source;
                var rightSource = bindings[i].RightSource ?? bindings[i].Source;
                bool biasOnly = leftSource == null && rightSource == null;
                if (biasOnly && (expressionWeights == null || !GazeExpressionBias.HasEntries(cfg))) continue;

                if (leftSource != null || biasOnly)
                {
                    TryAddEye(list, cfg, leftSource, eyeResolver.Resolve(cfg.leftEyeBonePath, isLeftEye: true), isLeftEye: true);
                }
                if (rightSource != null || biasOnly)
                {
                    TryAddEye(list, cfg, rightSource, eyeResolver.Resolve(cfg.rightEyeBonePath, isLeftEye: false), isLeftEye: false);
                }
            }

            _bindings = list.Count == 0 ? Array.Empty<EyeBinding>() : list.ToArray();
        }

        /// <summary>
        /// ジョイント名でも Avatar の目線ボーン (Humanoid の LeftEye / RightEye) でも目線ボーンを
        /// 解決できなかったために駆動できない目が 1 つ以上あるとき true。警告の要否判定に使う。
        /// </summary>
        public bool HasUnresolvedFallbackEye { get; private set; }

        private void TryAddEye(
            List<EyeBinding> list,
            GazeChannel cfg,
            IAnalogInputSource source,
            GazeEyeBoneFallback.FallbackEye eye,
            bool isLeftEye)
        {
            if (eye.Bone == null)
            {
                HasUnresolvedFallbackEye = true;
                return;
            }

            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Target == eye.Bone)
                {
                    return;
                }
            }

            list.Add(new EyeBinding(
                cfg,
                source,
                eye.Bone,
                eye.RestRotation,
                eye.YawAxisLocal,
                eye.PitchAxisLocal,
                isLeftEye,
                cfg.outerYawAngle,
                cfg.innerYawAngle,
                cfg.lookUpAngle,
                cfg.lookDownAngle));
        }

        /// <summary>
        /// per-frame に呼出され、各 GazeChannel の入力を読んで両目の <see cref="Transform.localRotation"/> を計算/書込みする。
        /// </summary>
        public void Apply()
        {
            if (_disposed)
            {
                return;
            }

            for (int i = 0; i < _bindings.Length; i++)
            {
                ref var b = ref _bindings[i];
                var target = b.Target;
                if (target == null)
                {
                    continue;
                }

                if (!b.HasInitialSnapshot)
                {
                    b.InitialLocalRotation = target.localRotation;
                    b.HasInitialSnapshot = true;
                }

                bool hasBias = _expressionWeights != null && GazeExpressionBias.HasEntries(b.Channel);
                bool hasInput = GazeInputReader.TryReadXY(b.Source, out float ix, out float iy);
                // 記録するのは入力源の xy と validity（バイアスを掛ける前）。バイアスは再生時に下流で計算し直す。
                _captureFrame?.CaptureGaze(i, hasInput, ix, iy);
                if (!hasInput && !hasBias)
                {
                    target.localRotation = b.RestRotation;
                    continue;
                }

                // 目線バイアス (HID-532): 入力が無いときも y = 0 から下げる。OSC 送信の値と同じ計算。
                if (hasBias)
                {
                    iy = GazeExpressionBias.ApplyToY(b.Channel, _expressionWeights, iy);
                }

                float yawDeg;
                if (b.IsLeftEye)
                {
                    // 左目: 後段の `yawDeg = -yawDeg` 反転と Unity 既定 (+Y/+X) 軸配置の組合せを踏まえ、
                    // input.x > 0 のとき左目は外側、input.x < 0 のとき内側方向に振れる。
                    yawDeg = ix >= 0f
                        ? ix * b.OuterYawAngle
                        : ix * b.InnerYawAngle;
                }
                else
                {
                    // 右目: 同様に input.x > 0 のとき内側、input.x < 0 のとき外側に振れる。
                    yawDeg = ix >= 0f
                        ? ix * b.InnerYawAngle
                        : ix * b.OuterYawAngle;
                }

                float pitchDeg = iy >= 0f
                    ? iy * b.LookUpAngle
                    : iy * b.LookDownAngle;

                // Unity の Quaternion.AngleAxis は左手系で「軸方向を見て時計回り = 正」。
                // アセットデータから求めた yawAxisLocal (+Y) / pitchAxisLocal (+X) と組み合わせると、
                // input.x > 0 で視線が左、input.y > 0 で視線が下に振れる (上下左右とも反転)。
                // InputActionAsset 側 Invert で毎回吸収するのは手間なのでコード側で符号反転する。
                yawDeg = -yawDeg;
                pitchDeg = -pitchDeg;

                var yawRot = Quaternion.AngleAxis(yawDeg, b.YawAxisLocal);
                var pitchRot = Quaternion.AngleAxis(pitchDeg, b.PitchAxisLocal);

                target.localRotation = yawRot * pitchRot * b.RestRotation;
            }
        }

        /// <summary>
        /// 目線の入力（目ごとの xy と validity。バイアスを掛ける前）の記録先を設定する（HID-580）。<c>null</c> で記録をやめる。
        /// </summary>
        /// <remarks>
        /// 設定したときに、<paramref name="frame"/> の目線のレイアウトをこの provider の目の並び
        /// （channel 順、左目 → 右目。ボーンを解決できなかった目と、別の channel と同じボーンの目は含まない）で決める。
        /// 以後の <see cref="Apply"/> で、目ごとの入力を記録する。
        /// </remarks>
        public void SetSourceOutputCapture(SourceOutputFrame frame)
        {
            _captureFrame = frame;
            if (frame == null)
            {
                return;
            }

            var channelIds = new string[_bindings.Length];
            var isLeftEye = new bool[_bindings.Length];
            for (int i = 0; i < _bindings.Length; i++)
            {
                channelIds[i] = _bindings[i].Channel != null ? _bindings[i].Channel.id : string.Empty;
                isLeftEye[i] = _bindings[i].IsLeftEye;
            }
            frame.SetGazeLayout(channelIds, isLeftEye);
        }

        /// <summary>
        /// 書込中だった bone の <see cref="Transform.localRotation"/> を最初の書込み直前の値に戻す。
        /// </summary>
        public void RestoreInitialRotations()
        {
            // 同じボーンを複数の binding が書く場合、後の binding の snapshot は前の binding の書込み後の値になる。
            // 逆順に戻すことで、最後に最初の binding の snapshot (書込み前の値) が残るようにする。
            for (int i = _bindings.Length - 1; i >= 0; i--)
            {
                ref var b = ref _bindings[i];
                if (!b.HasInitialSnapshot)
                {
                    continue;
                }
                var target = b.Target;
                if (target == null)
                {
                    continue;
                }
                target.localRotation = b.InitialLocalRotation;
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed) return;
            RestoreInitialRotations();
            _disposed = true;
        }

        private struct EyeBinding
        {
            public readonly GazeChannel Channel;
            public readonly IAnalogInputSource Source;
            public readonly Transform Target;
            public readonly Quaternion RestRotation;
            public readonly Vector3 YawAxisLocal;
            public readonly Vector3 PitchAxisLocal;
            public readonly bool IsLeftEye;
            public readonly float OuterYawAngle;
            public readonly float InnerYawAngle;
            public readonly float LookUpAngle;
            public readonly float LookDownAngle;

            public Quaternion InitialLocalRotation;
            public bool HasInitialSnapshot;

            public EyeBinding(
                GazeChannel channel,
                IAnalogInputSource source,
                Transform target,
                Quaternion restRotation,
                Vector3 yawAxisLocal,
                Vector3 pitchAxisLocal,
                bool isLeftEye,
                float outerYawAngle,
                float innerYawAngle,
                float lookUpAngle,
                float lookDownAngle)
            {
                Channel = channel;
                Source = source;
                Target = target;
                RestRotation = restRotation;
                YawAxisLocal = yawAxisLocal;
                PitchAxisLocal = pitchAxisLocal;
                IsLeftEye = isLeftEye;
                OuterYawAngle = Mathf.Max(0f, outerYawAngle);
                InnerYawAngle = Mathf.Max(0f, innerYawAngle);
                LookUpAngle = Mathf.Max(0f, lookUpAngle);
                LookDownAngle = Mathf.Max(0f, lookDownAngle);

                InitialLocalRotation = Quaternion.identity;
                HasInitialSnapshot = false;
            }
        }
    }
}
