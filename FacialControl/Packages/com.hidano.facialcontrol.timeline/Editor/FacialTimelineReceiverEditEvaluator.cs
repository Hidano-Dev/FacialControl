using System;
using System.Collections.Generic;
using Hidano.FacialControl.Adapters;
using Hidano.FacialControl.Adapters.Playable;
using Hidano.FacialControl.Adapters.ScriptableObject.Serializable;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Timeline.Adapters;
using Hidano.FacialControl.Timeline.Adapters.Scanning;
using Hidano.FacialControl.Timeline.Adapters.Session;
using Hidano.FacialControl.Timeline.Domain.Diagnostics;
using UnityEditor;
using UnityEngine.Playables;
using UnityEngine.Timeline;

namespace Hidano.FacialControl.Timeline.Editor
{
    /// <summary>Receiver Inspector の Edit 評価の結果（表示とボタン判定に使う。診断そのものは Receiver の Diagnostics にある）。</summary>
    internal readonly struct ReceiverEditEvaluation
    {
        public ReceiverEditEvaluation(
            PlayableDirector director,
            TimelineAsset timeline,
            FacialCharacterProfileSO profileAsset,
            bool hasDirector,
            bool hasTimeline,
            bool timelineSaved,
            bool hasLegacyStateDeclarations,
            bool autoRebakePending)
        {
            Director = director;
            Timeline = timeline;
            ProfileAsset = profileAsset;
            HasDirector = hasDirector;
            HasTimeline = hasTimeline;
            TimelineSaved = timelineSaved;
            HasLegacyStateDeclarations = hasLegacyStateDeclarations;
            AutoRebakePending = autoRebakePending;
        }

        /// <summary>解決した Director（無ければ null）。</summary>
        public PlayableDirector Director { get; }

        /// <summary>Director にバインドされた TimelineAsset（無ければ null）。</summary>
        public TimelineAsset Timeline { get; }

        /// <summary>評価に使った Profile SO（無ければ null）。</summary>
        public FacialCharacterProfileSO ProfileAsset { get; }

        public bool HasDirector { get; }

        public bool HasTimeline { get; }

        /// <summary>Timeline がアセットとして保存済みか（未保存なら自動ベイク・再ベイクの対象外）。</summary>
        public bool TimelineSaved { get; }

        /// <summary>Profile に旧 <c>{slug}:*:state</c> 宣言が残っているか。</summary>
        public bool HasLegacyStateDeclarations { get; }

        /// <summary>Watcher に再ベイクが予約されているか（「自動再ベイク中」の併記に使う）。</summary>
        public bool AutoRebakePending { get; }
    }

    /// <summary>
    /// 自動再ベイク要求を (Timeline, 理由) ごとに 1 回へ絞るゲート。その理由の診断が消えたら再び通す。
    /// </summary>
    internal sealed class AutoRebakeRequestGate
    {
        private readonly HashSet<(long timelineId, TimelineDirtyReason reason)> _requested =
            new HashSet<(long timelineId, TimelineDirtyReason reason)>();

        public bool TryRequest(TimelineAsset timeline, TimelineDirtyReason reason)
        {
            return timeline != null && _requested.Add((UnityObjectId.Of(timeline), reason));
        }

        /// <summary>現在の評価で出ている理由（無ければ hasReason=false）以外の記録を消す。</summary>
        public void RetainOnly(bool hasReason, TimelineDirtyReason reason)
        {
            _requested.RemoveWhere(key => !hasReason || key.reason != reason);
        }

        public void Reset()
        {
            _requested.Clear();
        }
    }

    /// <summary>
    /// Receiver Inspector の Edit 評価（UI に依存しない）。Profile を <see cref="TimelineProfileSource"/> で解決して Receiver の静的診断を評価し、
    /// Profile SO の旧宣言（<see cref="LegacyTimelineDeclarationCleaner.Scan"/>）を LayerConnection 領域に写し、
    /// 自動修復できる診断（Bake 参照の不整合 / 旧形式 / Profile 不一致）を Watcher へ MarkDirty する。
    /// </summary>
    /// <remarks>
    /// デバウンスや再ベイクは持たない（Watcher の役割）。トラックの binding は書かない（自動 Bind は廃止。HID-408）。
    /// </remarks>
    internal static class FacialTimelineReceiverEditEvaluator
    {
        private const string LegacyStateDetailFormat =
            "Layer.inputSources から '{0}' を削除してください。Receiver Inspector の『旧 timeline 宣言を削除』で除去できます。";
        private const string DeclaredValueSinkDetail =
            "Layer.inputSources の宣言（値 sink）で接続されるため、自動接続は行いません。";
        private const string UnsavedTimelineDetail =
            "TimelineAsset が保存されていないため自動ベイクの対象外です。TimelineAsset を保存すると自動ベイクが有効になります。";

        /// <param name="receiver">評価対象。</param>
        /// <param name="watcher">自動再ベイクの予約先（null なら予約しない）。</param>
        /// <param name="requestAutoRebake">
        /// false なら MarkDirty しない（再ベイク完了通知による再評価で、解消しない不一致が再ベイクを繰り返さないようにする）。
        /// </param>
        /// <param name="gate">
        /// 同じ (Timeline, 理由) の自動再ベイク要求を、その診断が解消するまで 1 回に絞る（null なら毎回要求する）。
        /// 再ベイクで解消しない不一致（Profile を解決できない等）で「再ベイク完了 → 再評価 → 再要求」が回り続けないようにする。
        /// </param>
        public static ReceiverEditEvaluation Evaluate(
            FacialTimelineReceiver receiver,
            TimelineEditChangeWatcher watcher,
            bool requestAutoRebake,
            AutoRebakeRequestGate gate = null,
            PlayableDirector director = null)
        {
            if (receiver == null)
            {
                throw new ArgumentNullException(nameof(receiver));
            }

            // 呼び出し側が評価中の Director を渡せば（Facial Character トラック Inspector）それを使い、Receiver には保存しない。
            if (director == null)
            {
                director = TimelineTrackBindingResolver.ResolveDirector(receiver, receiver.DirectorOverride, out _);
            }

            TimelineAsset timeline = director != null ? director.playableAsset as TimelineAsset : null;
            FacialController controller = receiver.Controller;
            FacialCharacterProfileSO profileAsset = controller != null ? controller.CharacterSO : null;
            if (profileAsset == null && timeline != null)
            {
                TimelineProfileSource.TryResolveProfileAssetForTimeline(timeline, out profileAsset);
            }

            bool hasProfile = TryResolveProfile(profileAsset, out FacialProfile profile);
            receiver.EvaluateStaticDiagnostics(profile, hasProfile, director);

            FacialTimelineDiagnostics diagnostics = receiver.Diagnostics;
            bool hasLegacy = WriteDeclarationArea(diagnostics, profileAsset);

            bool saved = timeline != null && !string.IsNullOrEmpty(AssetDatabase.GetAssetPath(timeline));
            if (watcher != null && timeline != null && profileAsset != null && saved)
            {
                watcher.TrackProfile(timeline, profileAsset);
            }

            bool hasAutoRebakeReason = TryGetAutoRebakeReason(diagnostics, out TimelineDirtyReason reason);
            gate?.RetainOnly(hasAutoRebakeReason, reason);

            if (timeline != null && hasAutoRebakeReason)
            {
                bool unsaved = !saved;
                if (requestAutoRebake && watcher != null && (gate == null || gate.TryRequest(timeline, reason)))
                {
                    unsaved = watcher.MarkDirty(timeline, reason) == MarkDirtyResult.UnsavedTimeline;
                }

                if (unsaved)
                {
                    AppendToArea(diagnostics, new TimelineDiagnosticItem(
                        TimelineDiagnosticArea.Bake,
                        TimelineDiagnosticCode.UnsavedTimeline,
                        TimelineDiagnosticSeverity.Info,
                        timeline.name,
                        UnsavedTimelineDetail));
                }
            }

            bool pending = watcher != null && timeline != null && watcher.IsPending(timeline);
            return new ReceiverEditEvaluation(
                director,
                timeline,
                profileAsset,
                director != null,
                timeline != null,
                saved,
                hasLegacy,
                pending);
        }

        private static bool TryResolveProfile(FacialCharacterProfileSO profileAsset, out FacialProfile profile)
        {
            profile = default;
            if (profileAsset == null)
            {
                return false;
            }

            try
            {
                profile = TimelineProfileSource.Resolve(profileAsset);
                return true;
            }
            catch (Exception)
            {
                // 読込不能な Profile は「Profile 無し」として評価する（Profile 領域が空になり、ProfileBinding 等の他領域は評価される）。
                return false;
            }
        }

        /// <summary>Profile SO の Timeline 宣言を LayerConnection 領域に写す。旧 state 宣言があれば true。</summary>
        private static bool WriteDeclarationArea(FacialTimelineDiagnostics diagnostics, FacialCharacterProfileSO profileAsset)
        {
            var items = new List<TimelineDiagnosticItem>();
            bool hasLegacy = false;
            if (profileAsset != null)
            {
                IReadOnlyList<LegacyTimelineDeclaration> declarations =
                    LegacyTimelineDeclarationCleaner.Scan(profileAsset, LegacyTimelineDeclarationCleaner.ResolveSlug(profileAsset));
                for (int i = 0; i < declarations.Count; i++)
                {
                    LegacyTimelineDeclaration declaration = declarations[i];
                    if (declaration.IsStateDeclaration)
                    {
                        hasLegacy = true;
                        items.Add(new TimelineDiagnosticItem(
                            TimelineDiagnosticArea.LayerConnection,
                            TimelineDiagnosticCode.LegacyStateDeclaration,
                            TimelineDiagnosticSeverity.Error,
                            declaration.LayerName + " / " + declaration.DeclaredId,
                            string.Format(LegacyStateDetailFormat, declaration.DeclaredId)));
                    }
                    else
                    {
                        items.Add(new TimelineDiagnosticItem(
                            TimelineDiagnosticArea.LayerConnection,
                            TimelineDiagnosticCode.LayerConnectionSkippedDeclared,
                            TimelineDiagnosticSeverity.Info,
                            declaration.LayerName,
                            DeclaredValueSinkDetail));
                    }
                }
            }

            diagnostics.ReplaceArea(TimelineDiagnosticArea.LayerConnection, items.ToArray());
            return hasLegacy;
        }

        private static bool TryGetAutoRebakeReason(FacialTimelineDiagnostics diagnostics, out TimelineDirtyReason reason)
        {
            if (diagnostics.Contains(TimelineDiagnosticCode.BakeReferenceConflict)
                || diagnostics.Contains(TimelineDiagnosticCode.BakeLegacyExport))
            {
                reason = TimelineDirtyReason.BakeReferenceInconsistent;
                return true;
            }

            if (diagnostics.Contains(TimelineDiagnosticCode.ProfileMismatch))
            {
                reason = TimelineDirtyReason.ProfileMismatch;
                return true;
            }

            reason = default;
            return false;
        }

        private static void AppendToArea(FacialTimelineDiagnostics diagnostics, TimelineDiagnosticItem item)
        {
            var items = new List<TimelineDiagnosticItem>();
            IReadOnlyList<TimelineDiagnosticItem> current = diagnostics.Items;
            for (int i = 0; i < current.Count; i++)
            {
                if (current[i].Area == item.Area)
                {
                    items.Add(current[i]);
                }
            }

            items.Add(item);
            diagnostics.ReplaceArea(item.Area, items.ToArray());
        }
    }
}
