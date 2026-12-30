using System;
using System.Linq;
using Hidano.FacialControl.Testing;
using Hidano.FacialControl.Tests.Small.Harness.PublicApi;
using NUnit.Framework;
using Fixtures = Hidano.FacialControl.Tests.Small.HarnessTests.PublicApiFixtures;

namespace Hidano.FacialControl.Tests.Small.HarnessTests
{
    /// <summary>
    /// 公開 API の一覧（<see cref="PublicApiSnapshot"/>）と比較（<see cref="PublicApiDiff"/>）が、
    /// API の変化を見逃さず、関係のない違いでは失敗しないことを確かめる。
    /// </summary>
    [SmallTest]
    public sealed class PublicApiSnapshotTests : SizedTestFixture
    {
        /// <summary>版ごとの名前空間（.Base. / .Added. 等）をそろえて、同じ型の別版として比べられるようにする。</summary>
        private static string Snapshot(params Type[] types)
        {
            var text = PublicApiSnapshot.Generate(types);
            foreach (var version in new[] { "Base", "Added", "Removed", "Retyped", "Renamed", "Order" })
            {
                text = text.Replace(".PublicApiFixtures." + version + ".", ".PublicApiFixtures.V.");
            }

            return text;
        }

        [Test]
        public void Compare_SameSource_IsEmpty()
        {
            var diff = PublicApiDiff.Compare(Snapshot(typeof(Fixtures.Base.Sample)), Snapshot(typeof(Fixtures.Base.Sample)));

            Assert.That(diff.IsEmpty, Is.True, diff.Describe());
        }

        [Test]
        public void Compare_MemberAdded_ReportsAddedLine()
        {
            var diff = PublicApiDiff.Compare(Snapshot(typeof(Fixtures.Base.Sample)), Snapshot(typeof(Fixtures.Added.Sample)));

            Assert.That(diff.IsEmpty, Is.False);
            Assert.That(diff.Removed, Is.Empty);
            Assert.That(diff.Added, Has.Count.EqualTo(1));
            StringAssert.Contains("public method void Reset()", diff.Added[0]);
        }

        [Test]
        public void Compare_MemberRemoved_ReportsRemovedLine()
        {
            var diff = PublicApiDiff.Compare(Snapshot(typeof(Fixtures.Base.Sample)), Snapshot(typeof(Fixtures.Removed.Sample)));

            Assert.That(diff.Added, Is.Empty);
            Assert.That(diff.Removed, Has.Count.EqualTo(1));
            StringAssert.Contains("public method int Scale(int factor)", diff.Removed[0]);
        }

        [Test]
        public void Compare_MemberTypeChanged_ReportsBothLines()
        {
            var diff = PublicApiDiff.Compare(Snapshot(typeof(Fixtures.Base.Sample)), Snapshot(typeof(Fixtures.Retyped.Sample)));

            Assert.That(diff.Removed, Has.Count.EqualTo(1));
            Assert.That(diff.Added, Has.Count.EqualTo(1));
            StringAssert.Contains("property int Value", diff.Removed[0]);
            StringAssert.Contains("property long Value", diff.Added[0]);
        }

        [Test]
        public void Compare_ParameterRenamed_ReportsChange()
        {
            // 引数名は名前付き引数で呼び出し側が使うので、API の一部として扱う。
            var diff = PublicApiDiff.Compare(Snapshot(typeof(Fixtures.Base.Sample)), Snapshot(typeof(Fixtures.Renamed.Sample)));

            Assert.That(diff.IsEmpty, Is.False);
            StringAssert.Contains("Scale(int factor)", diff.Removed.Single());
            StringAssert.Contains("Scale(int multiplier)", diff.Added.Single());
        }

        [Test]
        public void Compare_TypeRemoved_ReportsTypeAndMembers()
        {
            var expected = Snapshot(typeof(Fixtures.Base.Sample), typeof(Fixtures.Base.Mode));
            var actual = Snapshot(typeof(Fixtures.Base.Sample));

            var diff = PublicApiDiff.Compare(expected, actual);

            Assert.That(diff.Added, Is.Empty);
            Assert.That(diff.Removed, Has.Some.EqualTo("public enum Hidano.FacialControl.Tests.Small.HarnessTests.PublicApiFixtures.V.Mode"));
            Assert.That(diff.Removed, Has.Some.EndsWith(":: Fast = 2"));
        }

        [Test]
        public void Compare_SameMemberUnderAnotherType_IsReported()
        {
            // メンバー行が同じでも、別の型に移ったら差分にする。
            const string expected = "public class A\n    method public void Run()\npublic class B\n";
            const string actual = "public class A\npublic class B\n    method public void Run()\n";

            var diff = PublicApiDiff.Compare(expected, actual);

            Assert.That(diff.Removed, Is.EqualTo(new[] { "public class A :: method public void Run()" }));
            Assert.That(diff.Added, Is.EqualTo(new[] { "public class B :: method public void Run()" }));
        }

        [Test]
        public void Compare_CrLfAndTrailingBlankLines_AreIgnored()
        {
            var lf = Snapshot(typeof(Fixtures.Base.Sample));
            var crlf = lf.Replace("\n", "\r\n") + "\r\n";

            Assert.That(PublicApiDiff.Compare(lf, crlf).IsEmpty, Is.True);
        }

        [Test]
        public void Generate_InputOrder_DoesNotChangeOutput()
        {
            var forward = PublicApiSnapshot.Generate(new[] { typeof(Fixtures.Order.Zeta), typeof(Fixtures.Order.Alpha) });
            var backward = PublicApiSnapshot.Generate(new[] { typeof(Fixtures.Order.Alpha), typeof(Fixtures.Order.Zeta) });

            Assert.That(forward, Is.EqualTo(backward));
        }

        [Test]
        public void Generate_Types_AreSortedByFullNameNotByModifiers()
        {
            // Zeta は sealed、Alpha は修飾子なし。宣言行で並べると "public class" < "public sealed class" で逆になる。
            var text = PublicApiSnapshot.Generate(new[] { typeof(Fixtures.Order.Zeta), typeof(Fixtures.Order.Alpha) });

            Assert.That(text.IndexOf(".Order.Alpha", StringComparison.Ordinal),
                Is.LessThan(text.IndexOf(".Order.Zeta", StringComparison.Ordinal)));
            Assert.That(text, Does.Contain("    public method void A()\n    public method void B()\n"));
        }

        [Test]
        public void Generate_Finalizer_IsNotListed()
        {
            var text = PublicApiSnapshot.Generate(new[] { typeof(Fixtures.Shapes.WithFinalizer) });

            Assert.That(text, Does.Not.Contain("Finalize()"));
            Assert.That(text, Does.Contain("    public ctor()\n"));
        }

        [Test]
        public void Generate_ControlCharactersInLiterals_AreEscapedOnOneLine()
        {
            var text = PublicApiSnapshot.Generate(new[] { typeof(Fixtures.Shapes.Literals) });

            Assert.That(text, Is.EqualTo(
                "public static class Hidano.FacialControl.Tests.Small.HarnessTests.PublicApiFixtures.Shapes.Literals\n" +
                "    public const char Quote = '\\''\n" +
                "    public const char Tab = '\\t'\n" +
                "    public const string Separator = \"\\n\"\n" +
                "    public static method void Join(string separator = \"a\\\"b\\\\c\\r\\n\\0\\u0001\")\n"));
        }

        [Test]
        public void Generate_UsesLfOnlyAndEndsWithNewline()
        {
            var text = PublicApiSnapshot.Generate(new[] { typeof(Fixtures.Base.Sample) });

            Assert.That(text, Does.Not.Contain("\r"));
            Assert.That(text, Does.EndWith("\n"));
        }

        [Test]
        public void Generate_Sample_ListsPublicAndProtectedMembersOnly()
        {
            var text = Snapshot(typeof(Fixtures.Base.Sample));

            Assert.That(text, Is.EqualTo(
                "public class Hidano.FacialControl.Tests.Small.HarnessTests.PublicApiFixtures.V.Sample\n" +
                "    protected method void OnChanged(string reason = \"edit\")\n" +
                "    protected virtual method bool TryGet(out int value, ref float scale, in double offset)\n" +
                "    public const int Max = 10\n" +
                "    public ctor()\n" +
                "    public ctor(int value, float weight = 0.25f, params string[] tags)\n" +
                "    public event System.Action<int> Changed\n" +
                "    public method int Scale(int factor)\n" +
                "    public method string Name<T>(T item) where T : class, System.IComparable<T>, new()\n" +
                "    public method void Apply(Hidano.FacialControl.Tests.Small.HarnessTests.PublicApiFixtures.V.Mode mode = Hidano.FacialControl.Tests.Small.HarnessTests.PublicApiFixtures.V.Mode.Fast)\n" +
                "    public override method string ToString()\n" +
                "    public property int Value { get; protected set; }\n" +
                "    public property string this[int index] { get; }\n" +
                "    public static readonly field System.Collections.Generic.IReadOnlyList<int?> Defaults\n"));
        }

        [Test]
        public void Generate_TypeShapes_DescribesKindsAndNesting()
        {
            var text = PublicApiSnapshot.Generate(new[]
            {
                typeof(Fixtures.Shapes.Box<>),
                typeof(Fixtures.Shapes.Box<>).GetNestedType("Slot", System.Reflection.BindingFlags.NonPublic),
                typeof(Fixtures.Shapes.Point),
                typeof(Fixtures.Shapes.Handler),
                typeof(Fixtures.Shapes.Utility),
                typeof(Fixtures.Shapes.Flags),
                typeof(Fixtures.Shapes.Hidden),
            });

            const string ns = "Hidano.FacialControl.Tests.Small.HarnessTests.PublicApiFixtures.Shapes";
            Assert.That(text, Does.Contain("public abstract class " + ns + ".Box<T> : System.IDisposable where T : struct\n"));
            Assert.That(text, Does.Contain("    protected abstract method T Read()\n"));
            Assert.That(text, Does.Contain("    public method void Dispose()\n"));
            Assert.That(text, Does.Contain("protected sealed class " + ns + ".Box<T>.Slot\n"));
            Assert.That(text, Does.Contain("public readonly struct " + ns + ".Point : System.IEquatable<" + ns + ".Point>\n"));
            Assert.That(text, Does.Contain("    public static operator bool op_Equality(" + ns + ".Point left, " + ns + ".Point right)\n"));
            Assert.That(text, Does.Contain("    public property float X { get; }\n"));
            Assert.That(text, Does.Contain("public delegate void " + ns + ".Handler(object sender, int code)\n"));
            Assert.That(text, Does.Contain("public static class " + ns + ".Utility\n"));
            Assert.That(text, Does.Contain("public enum " + ns + ".Flags : byte\n    None = 0\n    One = 1\n"));
            Assert.That(text, Does.Not.Contain("Hidden"));
            Assert.That(text, Does.Not.Contain("Secret"));
        }
    }
}

// 比較の対象にする型。版ごとに名前空間を分け、テストの中で名前空間をそろえて比べる。
// 一覧の対象（Hidano.FacialControl.Domain / Application）には入らない名前空間に置く。
namespace Hidano.FacialControl.Tests.Small.HarnessTests.PublicApiFixtures.Base
{
    public enum Mode
    {
        Slow = 1,
        Fast = 2,
    }

    public class Sample
    {
        public const int Max = 10;
        public static readonly System.Collections.Generic.IReadOnlyList<int?> Defaults = new int?[0];
#pragma warning disable CS0414
        private int _secret = 0;
#pragma warning restore CS0414

        public Sample() { }
        public Sample(int value, float weight = 0.25f, params string[] tags) { Value = value; }

        public event Action<int> Changed { add { } remove { } }

        public int Value { get; protected set; }
        public string this[int index] => string.Empty;

        public int Scale(int factor) => Value * factor;
        public void Apply(Mode mode = Mode.Fast) { }
        public string Name<T>(T item) where T : class, IComparable<T>, new() => string.Empty;
        public override string ToString() => string.Empty;
        protected void OnChanged(string reason = "edit") { }
        protected virtual bool TryGet(out int value, ref float scale, in double offset) { value = 0; return false; }
        internal void InternalOnly() { }
        private void PrivateOnly() { }
    }
}

namespace Hidano.FacialControl.Tests.Small.HarnessTests.PublicApiFixtures.Added
{
    public enum Mode { Slow = 1, Fast = 2 }

    public class Sample
    {
        public const int Max = 10;
        public static readonly System.Collections.Generic.IReadOnlyList<int?> Defaults = new int?[0];

        public Sample() { }
        public Sample(int value, float weight = 0.25f, params string[] tags) { Value = value; }

        public event Action<int> Changed { add { } remove { } }

        public int Value { get; protected set; }
        public string this[int index] => string.Empty;

        public int Scale(int factor) => Value * factor;
        public void Apply(Mode mode = Mode.Fast) { }
        public string Name<T>(T item) where T : class, IComparable<T>, new() => string.Empty;
        public override string ToString() => string.Empty;
        protected void OnChanged(string reason = "edit") { }
        protected virtual bool TryGet(out int value, ref float scale, in double offset) { value = 0; return false; }

        public void Reset() { }
    }
}

namespace Hidano.FacialControl.Tests.Small.HarnessTests.PublicApiFixtures.Removed
{
    public enum Mode { Slow = 1, Fast = 2 }

    public class Sample
    {
        public const int Max = 10;
        public static readonly System.Collections.Generic.IReadOnlyList<int?> Defaults = new int?[0];

        public Sample() { }
        public Sample(int value, float weight = 0.25f, params string[] tags) { Value = value; }

        public event Action<int> Changed { add { } remove { } }

        public int Value { get; protected set; }
        public string this[int index] => string.Empty;

        public void Apply(Mode mode = Mode.Fast) { }
        public string Name<T>(T item) where T : class, IComparable<T>, new() => string.Empty;
        public override string ToString() => string.Empty;
        protected void OnChanged(string reason = "edit") { }
        protected virtual bool TryGet(out int value, ref float scale, in double offset) { value = 0; return false; }
    }
}

namespace Hidano.FacialControl.Tests.Small.HarnessTests.PublicApiFixtures.Retyped
{
    public enum Mode { Slow = 1, Fast = 2 }

    public class Sample
    {
        public const int Max = 10;
        public static readonly System.Collections.Generic.IReadOnlyList<int?> Defaults = new int?[0];

        public Sample() { }
        public Sample(int value, float weight = 0.25f, params string[] tags) { Value = value; }

        public event Action<int> Changed { add { } remove { } }

        public long Value { get; protected set; }
        public string this[int index] => string.Empty;

        public int Scale(int factor) => (int)Value * factor;
        public void Apply(Mode mode = Mode.Fast) { }
        public string Name<T>(T item) where T : class, IComparable<T>, new() => string.Empty;
        public override string ToString() => string.Empty;
        protected void OnChanged(string reason = "edit") { }
        protected virtual bool TryGet(out int value, ref float scale, in double offset) { value = 0; return false; }
    }
}

namespace Hidano.FacialControl.Tests.Small.HarnessTests.PublicApiFixtures.Renamed
{
    public enum Mode { Slow = 1, Fast = 2 }

    public class Sample
    {
        public const int Max = 10;
        public static readonly System.Collections.Generic.IReadOnlyList<int?> Defaults = new int?[0];

        public Sample() { }
        public Sample(int value, float weight = 0.25f, params string[] tags) { Value = value; }

        public event Action<int> Changed { add { } remove { } }

        public int Value { get; protected set; }
        public string this[int index] => string.Empty;

        public int Scale(int multiplier) => Value * multiplier;
        public void Apply(Mode mode = Mode.Fast) { }
        public string Name<T>(T item) where T : class, IComparable<T>, new() => string.Empty;
        public override string ToString() => string.Empty;
        protected void OnChanged(string reason = "edit") { }
        protected virtual bool TryGet(out int value, ref float scale, in double offset) { value = 0; return false; }
    }
}

namespace Hidano.FacialControl.Tests.Small.HarnessTests.PublicApiFixtures.Order
{
    public class Alpha
    {
        public void B() { }
        public void A() { }
    }

    public sealed class Zeta
    {
        public int Z;
        public int Y;
    }
}

namespace Hidano.FacialControl.Tests.Small.HarnessTests.PublicApiFixtures.Shapes
{
    public abstract class Box<T> : IDisposable where T : struct
    {
        protected abstract T Read();
        public void Dispose() { }

        protected sealed class Slot
        {
        }
    }

    public readonly struct Point : IEquatable<Point>
    {
        public Point(float x) { X = x; }
        public float X { get; }
        public bool Equals(Point other) => X == other.X;
        public override bool Equals(object obj) => obj is Point p && Equals(p);
        public override int GetHashCode() => X.GetHashCode();
        public static bool operator ==(Point left, Point right) => left.Equals(right);
        public static bool operator !=(Point left, Point right) => !left.Equals(right);
    }

    public delegate void Handler(object sender, int code);

    public static class Utility
    {
        public static int Twice(int value) => value * 2;
    }

    public enum Flags : byte
    {
        None = 0,
        One = 1,
    }

    public static class Literals
    {
        public const string Separator = "\n";
        public const char Tab = '\t';
        public const char Quote = '\'';

        public static void Join(string separator = "a\"b\\c\r\n\0\u0001") { }
    }

    public class WithFinalizer
    {
        ~WithFinalizer() { }
    }

    internal class Hidden
    {
        public void Secret() { }
    }
}
