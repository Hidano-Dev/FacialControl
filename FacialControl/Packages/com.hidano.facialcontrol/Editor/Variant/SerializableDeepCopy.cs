using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace Hidano.FacialControl.Editor.Variant
{
    /// <summary>
    /// Unity のシリアライズ規則で保存されるフィールドだけを複製する深いコピー (HID-540)。
    /// </summary>
    /// <remarks>
    /// <para>
    /// Profile Variant の合成で、base の値を Variant と共有しないために使う。特に AdapterBinding は実行時の状態を
    /// インスタンスに持つので、共有すると同じ SO を 2 体で使ったときと同じく 2 体目が無言で動かなくなる。
    /// </para>
    /// <para>
    /// 複製するのは public（<see cref="NonSerializedAttribute"/> なし）か <see cref="SerializeField"/> /
    /// <see cref="SerializeReference"/> 付きのインスタンスフィールド。それ以外（実行時の状態）は複製せず、
    /// 新しいインスタンスのフィールド初期化子の値のままにする。
    /// <see cref="UnityEngine.Object"/> の参照は複製せず同じアセットを指す。
    /// </para>
    /// </remarks>
    public static class SerializableDeepCopy
    {
        private const BindingFlags InstanceFields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        /// <summary><paramref name="source"/> の深いコピーを返す。null なら null。</summary>
        public static T Copy<T>(T source)
        {
            return (T)CopyValue(source);
        }

        /// <summary>
        /// 型 <paramref name="type"/> のシリアライズ対象のインスタンスフィールドを、基底型の分も含めて返す。
        /// </summary>
        public static IEnumerable<FieldInfo> GetSerializedFields(Type type)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (Type t = type; t != null && t != typeof(object); t = t.BaseType)
            {
                var fields = t.GetFields(InstanceFields | BindingFlags.DeclaredOnly);
                for (int i = 0; i < fields.Length; i++)
                {
                    var field = fields[i];
                    if (!IsSerialized(field)) continue;
                    // 派生型で同名のフィールドを隠している場合は派生型を優先する。
                    if (!seen.Add(field.Name)) continue;
                    yield return field;
                }
            }
        }

        /// <summary>型 <paramref name="type"/> のシリアライズ対象フィールドを名前で探す。無ければ null。</summary>
        public static FieldInfo FindSerializedField(Type type, string fieldName)
        {
            if (type == null || string.IsNullOrEmpty(fieldName)) return null;
            foreach (var field in GetSerializedFields(type))
            {
                if (string.Equals(field.Name, fieldName, StringComparison.Ordinal))
                {
                    return field;
                }
            }

            return null;
        }

        private static bool IsSerialized(FieldInfo field)
        {
            if (field.IsStatic || field.IsInitOnly || field.IsLiteral) return false;
            if (field.IsDefined(typeof(NonSerializedAttribute), inherit: false)) return false;
            if (field.IsDefined(typeof(SerializeReference), inherit: false)) return true;
            if (field.IsPublic) return true;
            return field.IsDefined(typeof(SerializeField), inherit: false);
        }

        private static object CopyValue(object source)
        {
            if (source == null) return null;

            var type = source.GetType();
            if (source is UnityEngine.Object) return source;
            if (type.IsPrimitive || type.IsEnum || source is string || source is decimal) return source;

            if (source is AnimationCurve curve)
            {
                var copy = new AnimationCurve(curve.keys)
                {
                    preWrapMode = curve.preWrapMode,
                    postWrapMode = curve.postWrapMode,
                };
                return copy;
            }

            if (source is Gradient gradient)
            {
                var copy = new Gradient { mode = gradient.mode };
                copy.SetKeys(gradient.colorKeys, gradient.alphaKeys);
                return copy;
            }

            if (type.IsArray)
            {
                var array = (Array)source;
                var copy = Array.CreateInstance(type.GetElementType(), array.Length);
                for (int i = 0; i < array.Length; i++)
                {
                    copy.SetValue(CopyValue(array.GetValue(i)), i);
                }

                return copy;
            }

            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
            {
                var list = (IList)source;
                var copy = (IList)Activator.CreateInstance(type, list.Count);
                for (int i = 0; i < list.Count; i++)
                {
                    copy.Add(CopyValue(list[i]));
                }

                return copy;
            }

            // 値型（Vector3 / Color などの Unity の構造体を含む）は代入でコピーされる。参照型のフィールドを持つ
            // 構造体だけはフィールドを辿る。
            if (type.IsValueType && !HasReferenceTypeField(type))
            {
                return source;
            }

            object target = CreateInstance(type);
            CopyFields(source, target, type);
            return target;
        }

        /// <summary>
        /// <paramref name="source"/> のシリアライズ対象フィールドを <paramref name="target"/> へ深くコピーする。
        /// </summary>
        public static void CopyFields(object source, object target, Type type)
        {
            foreach (var field in GetSerializedFields(type))
            {
                field.SetValue(target, CopyValue(field.GetValue(source)));
            }
        }

        /// <summary>
        /// <paramref name="source"/> の 1 フィールドを <paramref name="target"/> へ深くコピーする。
        /// 型が違う・フィールドが無いときは何もせず false。
        /// </summary>
        public static bool CopyField(object source, object target, string fieldName)
        {
            if (source == null || target == null) return false;
            if (source.GetType() != target.GetType()) return false;
            var field = FindSerializedField(source.GetType(), fieldName);
            if (field == null) return false;
            field.SetValue(target, CopyValue(field.GetValue(source)));
            return true;
        }

        /// <summary>2 つの値がシリアライズ対象のフィールドの単位で等しいとき true。</summary>
        public static bool ValueEquals(object a, object b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            if (a is UnityEngine.Object || b is UnityEngine.Object) return ReferenceEquals(a, b);

            var type = a.GetType();
            if (type != b.GetType()) return false;
            if (type.IsPrimitive || type.IsEnum || a is string || a is decimal) return a.Equals(b);

            if (a is IList listA)
            {
                var listB = (IList)b;
                if (listA.Count != listB.Count) return false;
                for (int i = 0; i < listA.Count; i++)
                {
                    if (!ValueEquals(listA[i], listB[i])) return false;
                }

                return true;
            }

            if (a is AnimationCurve || a is Gradient || (type.IsValueType && !HasReferenceTypeField(type)))
            {
                return a.Equals(b);
            }

            foreach (var field in GetSerializedFields(type))
            {
                if (!ValueEquals(field.GetValue(a), field.GetValue(b))) return false;
            }

            return true;
        }

        private static bool HasReferenceTypeField(Type valueType)
        {
            var fields = valueType.GetFields(InstanceFields);
            for (int i = 0; i < fields.Length; i++)
            {
                var fieldType = fields[i].FieldType;
                if (!fieldType.IsValueType) return true;
                if (fieldType != valueType && !fieldType.IsPrimitive && !fieldType.IsEnum && HasReferenceTypeField(fieldType)) return true;
            }

            return false;
        }

        private static object CreateInstance(Type type)
        {
            // フィールド初期化子（実行時の状態の既定値など）を通すため、引数なしのコンストラクタを優先する。
            var ctor = type.GetConstructor(InstanceFields, null, Type.EmptyTypes, null);
            if (ctor != null)
            {
                return ctor.Invoke(null);
            }

            return System.Runtime.Serialization.FormatterServices.GetUninitializedObject(type);
        }
    }
}
