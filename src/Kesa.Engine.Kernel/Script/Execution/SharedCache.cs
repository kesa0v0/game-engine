using System.Threading;

namespace Kesa.Engine.Script
{
    /// <summary>
    /// 같은 콘텐츠를 쓰는 여러 월드가 서로 다른 스레드에서 채우는 지연 캐시 칸 (G500). 칸에는 다 만든, 바뀌지 않는 객체만 넣는다.
    /// </summary>
    internal static class SharedCache
    {
        /// <summary>다 만든 객체를 칸에 내놓는다 (다른 스레드가 반쯤 채워진 객체를 보지 않게). 먼저 있던 것은 덮는다.</summary>
        public static void Publish<T>(ref T? slot, T value) where T : class => Volatile.Write(ref slot, value);

        /// <summary>칸이 비었으면 채운다. 다른 스레드가 먼저 채웠으면 그것을 돌려준다(모두 같은 객체를 쓰게).</summary>
        public static T Fill<T>(ref T? slot, T value) where T : class => Interlocked.CompareExchange(ref slot, value, null) ?? value;
    }
}
