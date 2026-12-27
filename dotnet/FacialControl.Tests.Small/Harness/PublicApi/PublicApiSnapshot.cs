using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;

namespace Hidano.FacialControl.Tests.Small.Harness.PublicApi
{
    /// <summary>
    /// アセンブリの公開 API（public な型と、その public / protected なメンバーの宣言）をテキストの一覧にする。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 書式: 型ごとに宣言を 1 行（インデントなし）、その下にメンバーを 1 行ずつ（空白 4 つでインデント）書く。
    /// 型は完全名、メンバーは行の文字列で序数順に並べる。改行は LF だけで、最後の行も LF で終わる。
    /// </para>
    /// <para>
    /// OS で結果が変わらないように、型名はリフレクションの <c>ToString</c> に頼らず自前で組み立て、
    /// 数値の既定値は <see cref="CultureInfo.InvariantCulture"/> で書く。
    /// </para>
    /// </remarks>
    public static class PublicApiSnapshot
    {
        /// <summary>メンバー行の字下げ。</summary>
        public const string MemberIndent = "    ";

        private const BindingFlags DeclaredMembers =
            BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Instance | BindingFlags.Static;

        /// <summary>
        /// アセンブリのうち、名前空間が <paramref name="namespacePrefix"/> で始まる公開型の一覧を作る。
        /// </summary>
        public static string Generate(Assembly assembly, string namespacePrefix)
        {
            if (assembly == null) throw new ArgumentNullException(nameof(assembly));
            if (namespacePrefix == null) throw new ArgumentNullException(nameof(namespacePrefix));

            var types = assembly.GetTypes().Where(t => IsInNamespace(t, namespacePrefix));
            return Generate(types);
        }

        /// <summary>
        /// 与えた型のうち、アセンブリの外から見えるものの一覧を作る。
        /// </summary>
        public static string Generate(IEnumerable<Type> types)
        {
            if (types == null) throw new ArgumentNullException(nameof(types));

            var entries = new List<Entry>();
            foreach (var type in types.Distinct())
            {
                if (!IsVisible(type) || IsUnspeakable(type.Name))
                {
                    continue;
                }

                var members = DescribeMembers(type);
                members.Sort(StringComparer.Ordinal);
                entries.Add(new Entry(TypeName(type), DescribeType(type), members));
            }

            // 型は完全名の序数順。修飾子（abstract 等）が変わっても並びが動かないようにする。
            // 完全名が同じ型（型引数の数だけが違う Foo と Foo<T> 等は名前が違うので起きない）に備えて宣言行でも比べる。
            entries.Sort((a, b) =>
            {
                var byName = string.CompareOrdinal(a.Name, b.Name);
                return byName != 0 ? byName : string.CompareOrdinal(a.Declaration, b.Declaration);
            });

            var builder = new StringBuilder();
            foreach (var entry in entries)
            {
                builder.Append(entry.Declaration).Append('\n');
                foreach (var member in entry.Members)
                {
                    builder.Append(MemberIndent).Append(member).Append('\n');
                }
            }

            return builder.ToString();
        }

        private sealed class Entry
        {
            public Entry(string name, string declaration, List<string> members)
            {
                Name = name;
                Declaration = declaration;
                Members = members;
            }

            public string Name { get; }
            public string Declaration { get; }
            public List<string> Members { get; }
        }

        private static bool IsInNamespace(Type type, string prefix)
        {
            var ns = type.Namespace ?? string.Empty;
            return ns == prefix || ns.StartsWith(prefix + ".", StringComparison.Ordinal);
        }

        /// <summary>アセンブリの外から見える型か（入れ子なら外側の型も見えること）。</summary>
        private static bool IsVisible(Type type)
        {
            if (type.IsNested)
            {
                var nestedVisible = type.IsNestedPublic || type.IsNestedFamily || type.IsNestedFamORAssem;
                return nestedVisible && IsVisible(type.DeclaringType);
            }

            return type.IsPublic;
        }

        private static bool IsUnspeakable(string name)
        {
            return name.IndexOf('<') >= 0 || name.IndexOf('$') >= 0;
        }

        // ---- 型の宣言 ----

        private static string DescribeType(Type type)
        {
            var parts = new List<string> { TypeAccess(type) };

            if (IsDelegate(type))
            {
                var invoke = type.GetMethod("Invoke");
                parts.Add("delegate");
                parts.Add(TypeName(invoke.ReturnType));
                return string.Join(" ", parts) + " " + DeclarationName(type) +
                    "(" + Parameters(invoke) + ")" + Constraints(type.GetGenericArguments());
            }

            if (type.IsEnum)
            {
                parts.Add("enum");
                var declaration = string.Join(" ", parts) + " " + DeclarationName(type);
                var underlying = Enum.GetUnderlyingType(type);
                return underlying == typeof(int) ? declaration : declaration + " : " + TypeName(underlying);
            }

            if (type.IsInterface)
            {
                parts.Add("interface");
            }
            else if (type.IsValueType)
            {
                if (HasAttribute(type, "System.Runtime.CompilerServices.IsReadOnlyAttribute")) parts.Add("readonly");
                if (HasAttribute(type, "System.Runtime.CompilerServices.IsByRefLikeAttribute")) parts.Add("ref");
                parts.Add("struct");
            }
            else
            {
                if (type.IsAbstract && type.IsSealed) parts.Add("static");
                else if (type.IsAbstract) parts.Add("abstract");
                else if (type.IsSealed) parts.Add("sealed");
                parts.Add(IsRecord(type) ? "record" : "class");
            }

            var bases = new List<string>();
            var baseType = type.BaseType;
            if (baseType != null && baseType != typeof(object) && baseType != typeof(ValueType))
            {
                bases.Add(TypeName(baseType));
            }

            var interfaces = type.GetInterfaces()
                .Where(IsVisible)
                .Select(TypeName)
                .OrderBy(n => n, StringComparer.Ordinal);
            bases.AddRange(interfaces);

            var text = string.Join(" ", parts) + " " + DeclarationName(type);
            if (bases.Count > 0)
            {
                text += " : " + string.Join(", ", bases);
            }

            return text + Constraints(type.GetGenericArguments());
        }

        private static string TypeAccess(Type type)
        {
            if (type.IsNested && (type.IsNestedFamily || type.IsNestedFamORAssem))
            {
                return "protected";
            }

            return "public";
        }

        /// <summary>宣言行に書く名前。名前空間・外側の型・自分の型引数を含める。</summary>
        private static string DeclarationName(Type type)
        {
            return TypeName(type);
        }

        private static bool IsDelegate(Type type)
        {
            return type.BaseType == typeof(MulticastDelegate);
        }

        private static bool IsRecord(Type type)
        {
            return type.GetMethod("<Clone>$", BindingFlags.Public | BindingFlags.Instance) != null;
        }

        // ---- メンバー ----

        private static List<string> DescribeMembers(Type type)
        {
            var lines = new List<string>();

            if (IsDelegate(type))
            {
                return lines;
            }

            if (type.IsEnum)
            {
                foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Static))
                {
                    var value = Convert.ToString(
                        Convert.ChangeType(field.GetRawConstantValue(), Enum.GetUnderlyingType(type), CultureInfo.InvariantCulture),
                        CultureInfo.InvariantCulture);
                    lines.Add(field.Name + " = " + value);
                }

                return lines;
            }

            foreach (var ctor in type.GetConstructors(DeclaredMembers))
            {
                if (ctor.IsStatic || !IsVisibleMember(ctor))
                {
                    continue;
                }

                lines.Add(MemberAccess(ctor) + " ctor(" + Parameters(ctor) + ")");
            }

            foreach (var field in type.GetFields(DeclaredMembers))
            {
                if (!IsVisibleMember(field) || IsUnspeakable(field.Name))
                {
                    continue;
                }

                lines.Add(DescribeField(field));
            }

            foreach (var property in type.GetProperties(DeclaredMembers))
            {
                var line = DescribeProperty(type, property);
                if (line != null)
                {
                    lines.Add(line);
                }
            }

            foreach (var evt in type.GetEvents(DeclaredMembers))
            {
                var adder = evt.GetAddMethod(true);
                if (adder == null || !IsVisibleMember(adder))
                {
                    continue;
                }

                lines.Add(MemberAccess(adder) + Modifiers(type, adder) + " event " +
                    TypeName(evt.EventHandlerType) + " " + evt.Name);
            }

            foreach (var method in type.GetMethods(DeclaredMembers))
            {
                if (!IsVisibleMember(method) || IsUnspeakable(method.Name))
                {
                    continue;
                }

                if (IsFinalizer(method))
                {
                    // デストラクタ（~T）は呼び出せないので API に数えない。
                    continue;
                }

                var isOperator = method.IsSpecialName && method.Name.StartsWith("op_", StringComparison.Ordinal);
                if (method.IsSpecialName && !isOperator)
                {
                    // プロパティとイベントのアクセサーは、それぞれの行で表す。
                    continue;
                }

                var kind = isOperator ? " operator " : " method ";
                lines.Add(MemberAccess(method) + Modifiers(type, method) + kind +
                    TypeName(method.ReturnType) + " " + method.Name + GenericParameterList(method) +
                    "(" + Parameters(method) + ")" + Constraints(method.GetGenericArguments()));
            }

            return lines;
        }

        private static bool IsFinalizer(MethodInfo method)
        {
            return method.Name == "Finalize" && !method.IsStatic && method.GetParameters().Length == 0 &&
                method.ReturnType == typeof(void) && method.GetBaseDefinition().DeclaringType == typeof(object);
        }

        private static bool IsVisibleMember(MethodBase method)
        {
            return method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly;
        }

        private static bool IsVisibleMember(FieldInfo field)
        {
            return field.IsPublic || field.IsFamily || field.IsFamilyOrAssembly;
        }

        private static string MemberAccess(MethodBase method)
        {
            return method.IsPublic ? "public" : "protected";
        }

        private static string DescribeField(FieldInfo field)
        {
            var access = field.IsPublic ? "public" : "protected";
            var name = TypeName(field.FieldType) + " " + field.Name;

            if (field.IsLiteral)
            {
                return access + " const " + name + " = " + Literal(field.GetRawConstantValue(), field.FieldType);
            }

            var modifiers = new StringBuilder(access);
            if (field.IsStatic) modifiers.Append(" static");
            if (field.IsInitOnly) modifiers.Append(" readonly");
            return modifiers + " field " + name;
        }

        private static string DescribeProperty(Type owner, PropertyInfo property)
        {
            var getter = property.GetGetMethod(true);
            var setter = property.GetSetMethod(true);
            var visibleGetter = getter != null && IsVisibleMember(getter) ? getter : null;
            var visibleSetter = setter != null && IsVisibleMember(setter) ? setter : null;
            if (visibleGetter == null && visibleSetter == null)
            {
                return null;
            }

            if (IsUnspeakable(property.Name) || (IsRecord(owner) && property.Name == "EqualityContract"))
            {
                return null;
            }

            // プロパティ全体の見え方は、広い方のアクセサーで決まる。
            var widest = visibleGetter != null && visibleGetter.IsPublic ? visibleGetter
                : visibleSetter != null && visibleSetter.IsPublic ? visibleSetter
                : visibleGetter ?? visibleSetter;
            var access = MemberAccess(widest);

            var accessors = new List<string>();
            if (visibleGetter != null)
            {
                accessors.Add(AccessorPrefix(access, visibleGetter) + "get;");
            }

            if (visibleSetter != null)
            {
                var keyword = IsInitOnly(visibleSetter) ? "init;" : "set;";
                accessors.Add(AccessorPrefix(access, visibleSetter) + keyword);
            }

            var indexParameters = property.GetIndexParameters();
            var name = indexParameters.Length > 0
                ? "this[" + Parameters(indexParameters) + "]"
                : property.Name;

            return access + Modifiers(owner, widest) + " property " + TypeName(property.PropertyType) + " " + name +
                " { " + string.Join(" ", accessors) + " }";
        }

        private static string AccessorPrefix(string propertyAccess, MethodInfo accessor)
        {
            var accessorAccess = MemberAccess(accessor);
            return accessorAccess == propertyAccess ? string.Empty : accessorAccess + " ";
        }

        private static bool IsInitOnly(MethodInfo setter)
        {
            return setter.ReturnParameter.GetRequiredCustomModifiers()
                .Any(m => m.FullName == "System.Runtime.CompilerServices.IsExternalInit");
        }

        /// <summary>static / abstract / virtual / override / sealed override。インターフェースのメンバーには付けない。</summary>
        private static string Modifiers(Type owner, MethodInfo method)
        {
            if (method.IsStatic)
            {
                return " static";
            }

            if (owner.IsInterface)
            {
                return string.Empty;
            }

            var isOverride = method.GetBaseDefinition().DeclaringType != method.DeclaringType;
            if (method.IsAbstract)
            {
                return isOverride ? " abstract override" : " abstract";
            }

            if (!method.IsVirtual)
            {
                return string.Empty;
            }

            if (isOverride)
            {
                return method.IsFinal ? " sealed override" : " override";
            }

            // インターフェースの実装だけの非 virtual メソッドは、IL では virtual final になる。
            return method.IsFinal ? string.Empty : " virtual";
        }

        // ---- 引数 ----

        private static string Parameters(MethodBase method)
        {
            return Parameters(method.GetParameters());
        }

        private static string Parameters(ParameterInfo[] parameters)
        {
            return string.Join(", ", parameters.Select(DescribeParameter));
        }

        private static string DescribeParameter(ParameterInfo parameter)
        {
            var type = parameter.ParameterType;
            var prefix = string.Empty;

            if (type.IsByRef)
            {
                type = type.GetElementType();
                if (parameter.IsOut && !parameter.IsIn) prefix = "out ";
                else if (parameter.IsIn || HasAttribute(parameter, "System.Runtime.CompilerServices.IsReadOnlyAttribute")) prefix = "in ";
                else prefix = "ref ";
            }
            else if (parameter.IsDefined(typeof(ParamArrayAttribute), false))
            {
                prefix = "params ";
            }

            var text = prefix + TypeName(type) + " " + parameter.Name;
            if (parameter.HasDefaultValue)
            {
                text += " = " + Literal(parameter.RawDefaultValue, type);
            }

            return text;
        }

        // ---- 型名 ----

        private static readonly Dictionary<Type, string> Aliases = new Dictionary<Type, string>
        {
            { typeof(void), "void" },
            { typeof(object), "object" },
            { typeof(string), "string" },
            { typeof(bool), "bool" },
            { typeof(char), "char" },
            { typeof(byte), "byte" },
            { typeof(sbyte), "sbyte" },
            { typeof(short), "short" },
            { typeof(ushort), "ushort" },
            { typeof(int), "int" },
            { typeof(uint), "uint" },
            { typeof(long), "long" },
            { typeof(ulong), "ulong" },
            { typeof(float), "float" },
            { typeof(double), "double" },
            { typeof(decimal), "decimal" },
        };

        /// <summary>C# に近い書き方の型名。名前空間を含める（エイリアスのある型と型引数は除く）。</summary>
        public static string TypeName(Type type)
        {
            if (type.IsByRef)
            {
                return "ref " + TypeName(type.GetElementType());
            }

            if (type.IsPointer)
            {
                return TypeName(type.GetElementType()) + "*";
            }

            if (type.IsArray)
            {
                var rank = type.GetArrayRank();
                return TypeName(type.GetElementType()) + "[" + new string(',', rank - 1) + "]";
            }

            if (type.IsGenericParameter)
            {
                return type.Name;
            }

            if (Aliases.TryGetValue(type, out var alias))
            {
                return alias;
            }

            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Nullable<>))
            {
                return TypeName(type.GetGenericArguments()[0]) + "?";
            }

            // 入れ子の型は「外側.内側」。型引数は、それぞれの階層で自分が足した分だけを付ける。
            var arguments = type.GetGenericArguments();
            var chain = new List<Type>();
            for (var current = type; current != null; current = current.IsNested ? current.DeclaringType : null)
            {
                chain.Insert(0, current);
            }

            var builder = new StringBuilder();
            if (!string.IsNullOrEmpty(type.Namespace))
            {
                builder.Append(type.Namespace).Append('.');
            }

            var used = 0;
            for (var i = 0; i < chain.Count; i++)
            {
                if (i > 0) builder.Append('.');
                var level = chain[i];
                builder.Append(StripArity(level.Name));

                var total = level.IsGenericType ? level.GetGenericArguments().Length : 0;
                var own = total - used;
                if (own > 0)
                {
                    builder.Append('<')
                        .Append(string.Join(", ", arguments.Skip(used).Take(own).Select(TypeName)))
                        .Append('>');
                    used = total;
                }
            }

            return builder.ToString();
        }

        private static string StripArity(string name)
        {
            var tick = name.IndexOf('`');
            return tick < 0 ? name : name.Substring(0, tick);
        }

        private static string GenericParameterList(MethodInfo method)
        {
            if (!method.IsGenericMethodDefinition)
            {
                return string.Empty;
            }

            return "<" + string.Join(", ", method.GetGenericArguments().Select(a => a.Name)) + ">";
        }

        /// <summary>型引数の制約（where 句）。制約が無ければ空文字。</summary>
        private static string Constraints(Type[] arguments)
        {
            var clauses = new List<string>();
            foreach (var argument in arguments)
            {
                if (!argument.IsGenericParameter)
                {
                    continue;
                }

                // 入れ子の型は外側の型引数も持つ。外側で宣言された分は外側の宣言行に書く。
                if (argument.DeclaringMethod == null && argument.DeclaringType != null &&
                    arguments.Length > 0 && IsInheritedTypeParameter(argument))
                {
                    continue;
                }

                var items = new List<string>();
                var attributes = argument.GenericParameterAttributes;
                var isStruct = (attributes & GenericParameterAttributes.NotNullableValueTypeConstraint) != 0;
                if (isStruct) items.Add("struct");
                else if ((attributes & GenericParameterAttributes.ReferenceTypeConstraint) != 0) items.Add("class");

                items.AddRange(argument.GetGenericParameterConstraints()
                    .Where(c => !(isStruct && c == typeof(ValueType)))
                    .Select(TypeName)
                    .OrderBy(n => n, StringComparer.Ordinal));

                if (!isStruct && (attributes & GenericParameterAttributes.DefaultConstructorConstraint) != 0)
                {
                    items.Add("new()");
                }

                if (items.Count > 0)
                {
                    clauses.Add(" where " + argument.Name + " : " + string.Join(", ", items));
                }
            }

            return string.Concat(clauses);
        }

        private static bool IsInheritedTypeParameter(Type argument)
        {
            var owner = argument.DeclaringType;
            if (owner == null || !owner.IsNested)
            {
                return false;
            }

            var outer = owner.DeclaringType;
            var outerCount = outer.IsGenericType ? outer.GetGenericArguments().Length : 0;
            return argument.GenericParameterPosition < outerCount;
        }

        // ---- 値 ----

        private static string Literal(object value, Type type)
        {
            if (value == null || value is DBNull || value is Missing)
            {
                return type.IsValueType && Nullable.GetUnderlyingType(type) == null ? "default" : "null";
            }

            var enumType = type.IsEnum ? type : Nullable.GetUnderlyingType(type);
            if (enumType != null && enumType.IsEnum)
            {
                var name = Enum.GetName(enumType, value);
                return name != null
                    ? TypeName(enumType) + "." + name
                    : "(" + TypeName(enumType) + ")" + Convert.ToString(value, CultureInfo.InvariantCulture);
            }

            switch (value)
            {
                case string s:
                    return "\"" + Escape(s, '"') + "\"";
                case char c:
                    return "'" + Escape(c.ToString(), '\'') + "'";
                case bool b:
                    return b ? "true" : "false";
                case float f:
                    return f.ToString("R", CultureInfo.InvariantCulture) + "f";
                case double d:
                    return d.ToString("R", CultureInfo.InvariantCulture);
                case IFormattable formattable:
                    return formattable.ToString(null, CultureInfo.InvariantCulture);
                default:
                    return value.ToString();
            }
        }

        /// <summary>
        /// 文字列・文字の既定値を C# のリテラルとして書く。改行などの制御文字をそのまま書くと 1 行 1 メンバーの形が崩れるので、
        /// すべてエスケープする。
        /// </summary>
        private static string Escape(string value, char quote)
        {
            var builder = new StringBuilder(value.Length);
            foreach (var c in value)
            {
                switch (c)
                {
                    case '\\': builder.Append("\\\\"); break;
                    case '\n': builder.Append("\\n"); break;
                    case '\r': builder.Append("\\r"); break;
                    case '\t': builder.Append("\\t"); break;
                    case '\0': builder.Append("\\0"); break;
                    default:
                        if (c == quote)
                        {
                            builder.Append('\\').Append(c);
                        }
                        else if (char.IsControl(c) || char.IsSurrogate(c) || c == '\u2028' || c == '\u2029' || c == '\u0085')
                        {
                            builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            builder.Append(c);
                        }

                        break;
                }
            }

            return builder.ToString();
        }

        private static bool HasAttribute(MemberInfo member, string fullName)
        {
            return member.GetCustomAttributesData().Any(a => a.AttributeType.FullName == fullName);
        }

        private static bool HasAttribute(ParameterInfo parameter, string fullName)
        {
            return parameter.GetCustomAttributesData().Any(a => a.AttributeType.FullName == fullName);
        }
    }
}
