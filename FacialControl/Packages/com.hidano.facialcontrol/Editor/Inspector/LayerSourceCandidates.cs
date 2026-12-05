using System;
using System.Collections.Generic;
using Hidano.FacialControl.Domain.Adapters;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Editor.Windows.Routing.Logic;

namespace Hidano.FacialControl.Editor.Inspector
{
    /// <summary>
    /// レイヤーのソース欄（<c>inputSources</c>）で選べる候補を求める（HID-536）。
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item>Adapter Binding が公開するソース（ルーティングエディタのソースポートと同じ列挙）を binding の並び順で出す</item>
    /// <item><see cref="IAdapterBindingTargetLayerInputs"/> が起動時に自動で宣言するソースは出さない（選ぶ必要がない）</item>
    /// <item>目線のソース（<see cref="IGazeSourceProvider"/>）はレイヤーに値を出さないので出さない</item>
    /// <item>core が予約音素 slot（a/i/u/e/o）ごとに登録する <c>overlay:&lt;slot&gt;</c> を、Profile の Slots に宣言済みのものだけ足す</item>
    /// <item>無効化された binding・null は無視し、同じ id は 1 回だけ出す</item>
    /// </list>
    /// </remarks>
    public static class LayerSourceCandidates
    {
        /// <summary>候補の id を並び順で返す。</summary>
        /// <param name="bindings">Profile の Adapter Binding 一覧。null 可。</param>
        /// <param name="layerNames">Profile のレイヤー名（宣言順）。null 可。</param>
        /// <param name="slots">Profile の Slots。null 可。</param>
        public static IReadOnlyList<string> Build(
            IReadOnlyList<AdapterBindingBase> bindings,
            IReadOnlyList<string> layerNames,
            IReadOnlyList<string> slots)
        {
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            List<AdapterBindingBase> enabled = EnabledBindings(bindings);
            if (enabled.Count > 0)
            {
                HashSet<string> excluded = CollectExcludedIds(enabled);
                IReadOnlyList<SourcePort> ports = new SourcePortEnumerator().Enumerate(
                    enabled,
                    layerNames ?? Array.Empty<string>());
                for (int i = 0; i < ports.Count; i++)
                {
                    string id = ports[i].CanonicalId;
                    if (!excluded.Contains(id) && seen.Add(id))
                    {
                        result.Add(id);
                    }
                }
            }

            if (slots != null)
            {
                for (int i = 0; i < slots.Count; i++)
                {
                    string slot = slots[i];
                    if (!PhonemeOverlaySlots.IsReserved(slot))
                    {
                        continue;
                    }

                    string id = OverlaySlotSourcePrefix + slot;
                    if (seen.Add(id))
                    {
                        result.Add(id);
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// id が起動時に自動で宣言されるソース（<see cref="IAdapterBindingTargetLayerInputs"/>）か。
        /// </summary>
        public static bool IsAutoDeclared(IReadOnlyList<AdapterBindingBase> bindings, string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return false;
            }

            List<AdapterBindingBase> enabled = EnabledBindings(bindings);
            for (int b = 0; b < enabled.Count; b++)
            {
                if (!(enabled[b] is IAdapterBindingTargetLayerInputs multiTarget))
                {
                    continue;
                }

                IReadOnlyList<TargetLayerInput> inputs = multiTarget.GetTargetLayerInputs(configured: true);
                if (inputs == null)
                {
                    continue;
                }

                for (int i = 0; i < inputs.Count; i++)
                {
                    if (string.Equals(inputs[i].InputSourceId, id, StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        // core の OverlayInputSource.ReservedIdPrefix ("overlay") と同じ。Editor asmdef から Adapters の定数を参照しない。
        private const string OverlaySlotSourcePrefix = "overlay:";

        private static List<AdapterBindingBase> EnabledBindings(IReadOnlyList<AdapterBindingBase> bindings)
        {
            var enabled = new List<AdapterBindingBase>();
            if (bindings == null)
            {
                return enabled;
            }

            for (int i = 0; i < bindings.Count; i++)
            {
                if (bindings[i] != null && !bindings[i].Disabled)
                {
                    enabled.Add(bindings[i]);
                }
            }

            return enabled;
        }

        private static HashSet<string> CollectExcludedIds(List<AdapterBindingBase> bindings)
        {
            var excluded = new HashSet<string>(StringComparer.Ordinal);
            for (int b = 0; b < bindings.Count; b++)
            {
                AdapterBindingBase binding = bindings[b];
                if (binding is IAdapterBindingTargetLayerInputs multiTarget)
                {
                    IReadOnlyList<TargetLayerInput> inputs = multiTarget.GetTargetLayerInputs(configured: true);
                    if (inputs != null)
                    {
                        for (int i = 0; i < inputs.Count; i++)
                        {
                            if (!string.IsNullOrEmpty(inputs[i].InputSourceId))
                            {
                                excluded.Add(inputs[i].InputSourceId);
                            }
                        }
                    }
                }

                if (binding is IGazeSourceProvider gazeProvider && !string.IsNullOrEmpty(binding.Slug))
                {
                    IEnumerable<GazeSourceDeclaration> declarations = gazeProvider.GetGazeSourceDeclarations();
                    if (declarations == null)
                    {
                        continue;
                    }

                    foreach (GazeSourceDeclaration declaration in declarations)
                    {
                        if (!GazeSourceIdConvention.IsValidChannelId(declaration.ChannelId))
                        {
                            continue;
                        }

                        excluded.Add(binding.Slug + ":" + GazeSourceIdConvention.ComposeSub(declaration.ChannelId, GazeSide.Shared));
                        excluded.Add(binding.Slug + ":" + GazeSourceIdConvention.ComposeSub(declaration.ChannelId, GazeSide.Left));
                        excluded.Add(binding.Slug + ":" + GazeSourceIdConvention.ComposeSub(declaration.ChannelId, GazeSide.Right));
                    }
                }
            }

            return excluded;
        }
    }
}
