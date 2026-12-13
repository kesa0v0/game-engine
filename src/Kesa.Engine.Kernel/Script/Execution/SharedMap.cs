using System;
using System.Collections.Generic;
using System.Threading;

namespace Kesa.Engine.Script
{
    /// <summary>
    /// 객체로 찾는 지연 캐시 표 (G500). 같은 콘텐츠를 쓰는 여러 월드가 서로 다른 스레드에서 나눠 쓴다: 내놓은 사전은 바꾸지 않으므로 읽기는
    /// 잠그지 않고, 넣을 때만 잠그고 새 사전으로 바꾼다. 키는 같음을 덮어쓰지 않는 객체(AST 노드·목록)라 객체 그대로 찾는다.
    /// </summary>
    internal sealed class SharedMap<TValue> where TValue : class
    {
        // 넣은 차례: 새 사전을 만들 때 사전을 돌지 않으려고 따로 든다(잠근 채로만 쓴다)
        private readonly List<KeyValuePair<object, TValue>> _entries = new List<KeyValuePair<object, TValue>>();
        private Dictionary<object, TValue>? _map;

        public bool TryGet(object key, out TValue value)
        {
            var map = Volatile.Read(ref _map);
            if (map != null && map.TryGetValue(key, out value!)) return true;
            value = null!;
            return false;
        }

        /// <summary>키의 값. 없으면 만들어 넣는다. 다른 스레드가 먼저 넣었으면 그것을 돌려준다(모두 같은 객체를 쓰게).</summary>
        public TValue GetOrAdd(object key, Func<TValue> make)
        {
            if (TryGet(key, out var known)) return known;
            lock (_entries)
            {
                if (TryGet(key, out known)) return known;
                var value = make();
                _entries.Add(new KeyValuePair<object, TValue>(key, value));
                var next = new Dictionary<object, TValue>(_entries.Count);
                foreach (var entry in _entries) next.Add(entry.Key, entry.Value);
                Volatile.Write(ref _map, next);
                return value;
            }
        }
    }
}
