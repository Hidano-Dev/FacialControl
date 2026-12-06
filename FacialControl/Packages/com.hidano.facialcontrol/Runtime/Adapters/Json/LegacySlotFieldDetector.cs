using System;
using System.Collections.Generic;
using System.Text;

namespace Hidano.FacialControl.Adapters.Json
{
    /// <summary>
    /// 廃止した overlay slot の仕組み（HID-533）のフィールドが、中身を持ったまま profile JSON に残っているかを調べる。
    /// </summary>
    /// <remarks>
    /// 対象は <c>slots</c> / <c>defaultOverlays</c> / <c>expressions[].snapshot.overlays</c>。JsonUtility は知らないキーを
    /// 黙って読み捨てるため、設定が消えたことに気づけるよう、要素が 1 つ以上あるものだけを報告する（空配列は報告しない）。
    /// </remarks>
    internal static class LegacySlotFieldDetector
    {
        /// <summary>
        /// 要素を持つ廃止フィールドのパス（例: <c>slots</c>、<c>expressions[2].snapshot.overlays</c>）を出現順に返す。
        /// 無ければ空。
        /// </summary>
        public static List<string> FindNonEmptyLegacyFields(string json)
        {
            if (json == null)
                throw new ArgumentNullException(nameof(json));

            var found = new List<string>();
            var stack = new List<Context>(16);
            int i = 0;

            while (i < json.Length)
            {
                char c = json[i];
                if (char.IsWhiteSpace(c) || c == ',')
                {
                    i++;
                    continue;
                }

                switch (c)
                {
                    case '{':
                        NoteValueStart(stack, found);
                        PushContext(stack, ContextKind.Object);
                        i++;
                        break;
                    case '[':
                        NoteValueStart(stack, found);
                        PushContext(stack, ContextKind.Array);
                        i++;
                        break;
                    case '}':
                    case ']':
                        if (stack.Count > 0)
                        {
                            stack.RemoveAt(stack.Count - 1);
                            MarkValueCompleted(stack);
                        }
                        i++;
                        break;
                    case '"':
                        string value = ReadString(json, ref i);
                        if (IsObjectKey(json, i, stack))
                        {
                            var context = stack[stack.Count - 1];
                            context.PendingProperty = value;
                            stack[stack.Count - 1] = context;
                            i = SkipColon(json, i);
                        }
                        else
                        {
                            NoteValueStart(stack, found);
                            MarkValueCompleted(stack);
                        }
                        break;
                    case ':':
                        i++;
                        break;
                    default:
                        int before = i;
                        SkipPrimitive(json, ref i);
                        if (!IsNullLiteral(json, before, i))
                        {
                            NoteValueStart(stack, found);
                        }
                        MarkValueCompleted(stack);
                        if (i == before)
                        {
                            i++;
                        }
                        break;
                }
            }

            return found;
        }

        // 値が配列の要素として始まるとき、その配列が廃止フィールドなら記録する（同じ配列は 1 回だけ）。
        private static void NoteValueStart(List<Context> stack, List<string> found)
        {
            if (stack.Count == 0)
                return;

            var parent = stack[stack.Count - 1];
            if (parent.Kind != ContextKind.Array || !IsLegacyArrayPath(parent.Path))
                return;

            if (!found.Contains(parent.Path))
            {
                found.Add(parent.Path);
            }
        }

        private static bool IsNullLiteral(string json, int start, int end)
        {
            return end - start == 4 && string.CompareOrdinal(json, start, "null", 0, 4) == 0;
        }

        private static bool IsLegacyArrayPath(string path)
        {
            if (string.IsNullOrEmpty(path))
                return false;

            if (path == "slots" || path == "defaultOverlays")
                return true;

            return path.StartsWith("expressions[", StringComparison.Ordinal)
                && path.EndsWith("].snapshot.overlays", StringComparison.Ordinal);
        }

        private static void PushContext(List<Context> stack, ContextKind kind)
        {
            string path = string.Empty;
            if (stack.Count > 0)
            {
                var parent = stack[stack.Count - 1];
                if (parent.Kind == ContextKind.Array)
                {
                    path = AppendIndex(parent.Path, parent.NextIndex);
                }
                else if (!string.IsNullOrEmpty(parent.PendingProperty))
                {
                    path = AppendProperty(parent.Path, parent.PendingProperty);
                    parent.PendingProperty = null;
                    stack[stack.Count - 1] = parent;
                }
            }

            stack.Add(new Context(kind, path));
        }

        private static void MarkValueCompleted(List<Context> stack)
        {
            if (stack.Count == 0)
                return;

            var parent = stack[stack.Count - 1];
            if (parent.Kind == ContextKind.Array)
            {
                parent.NextIndex++;
                stack[stack.Count - 1] = parent;
            }
            else
            {
                parent.PendingProperty = null;
                stack[stack.Count - 1] = parent;
            }
        }

        private static bool IsObjectKey(string json, int index, List<Context> stack)
        {
            if (stack.Count == 0 || stack[stack.Count - 1].Kind != ContextKind.Object)
                return false;

            int i = index;
            while (i < json.Length && char.IsWhiteSpace(json[i]))
            {
                i++;
            }

            return i < json.Length && json[i] == ':';
        }

        private static int SkipColon(string json, int index)
        {
            int i = index;
            while (i < json.Length && char.IsWhiteSpace(json[i]))
            {
                i++;
            }

            return i < json.Length && json[i] == ':' ? i + 1 : index;
        }

        private static string ReadString(string json, ref int index)
        {
            var sb = new StringBuilder();
            index++;

            while (index < json.Length)
            {
                char c = json[index++];
                if (c == '\\')
                {
                    if (index >= json.Length)
                        break;

                    char escaped = json[index++];
                    sb.Append(escaped);
                    continue;
                }

                if (c == '"')
                    break;

                sb.Append(c);
            }

            return sb.ToString();
        }

        private static void SkipPrimitive(string json, ref int index)
        {
            while (index < json.Length)
            {
                char c = json[index];
                if (c == ',' || c == '}' || c == ']' || char.IsWhiteSpace(c))
                    break;
                index++;
            }
        }

        private static string AppendProperty(string basePath, string property)
        {
            return string.IsNullOrEmpty(basePath) ? property : basePath + "." + property;
        }

        private static string AppendIndex(string basePath, int index)
        {
            return basePath + "[" + index + "]";
        }

        private enum ContextKind
        {
            Object,
            Array,
        }

        private struct Context
        {
            public Context(ContextKind kind, string path)
            {
                Kind = kind;
                Path = path;
                NextIndex = 0;
                PendingProperty = null;
            }

            public ContextKind Kind;
            public string Path;
            public int NextIndex;
            public string PendingProperty;
        }
    }
}
