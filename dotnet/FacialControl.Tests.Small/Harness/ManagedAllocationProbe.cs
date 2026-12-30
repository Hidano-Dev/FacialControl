using System;

namespace Hidano.FacialControl.Tests.Shared
{
    /// <summary>
    /// Tests/Shared/ManagedAllocationProbe.cs の代わり（dotnet ビルド専用）。
    /// Unity 版は Unity.Profiling のカウンタを使うが、.NET では
    /// <see cref="GC.GetAllocatedBytesForCurrentThread"/> が正しい値を返すのでこれで測る。
    /// 計測するのは呼び出したスレッドの確保だけ。
    /// </summary>
    public static class ManagedAllocationProbe
    {
        /// <summary>
        /// <paramref name="body"/> を <paramref name="warmupIterations"/> 回ウォームアップした後、
        /// <paramref name="iterations"/> 回実行した間に確保された byte 数を返す。
        /// </summary>
        public static long MeasureAllocatedBytes(Action body, int iterations = 100, int warmupIterations = 1)
        {
            if (body == null) throw new ArgumentNullException(nameof(body));
            for (int i = 0; i < warmupIterations; i++) body();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < iterations; i++) body();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }
}
