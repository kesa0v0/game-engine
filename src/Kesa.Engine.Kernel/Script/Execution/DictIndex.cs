using System;
using System.Collections.Generic;
using System.Threading;
using Kesa.Engine.Numerics;

namespace Kesa.Engine.Script
{
    /// <summary>
    /// 큰 사전의 정수·글자 키 색인: 찾기가 항목 수에 비례하지 않게 해 단계 예산이 시간을 막게 한다 (G467).
    /// 순서와 같음의 뜻은 그대로 <see cref="DictValue.Items"/>와 <see cref="PureOps.ValuesEqual"/>이다.
    /// </summary>
    internal sealed class DictIndex
    {
        /// <summary>이보다 작은 사전은 차례로 본다.</summary>
        private const int IndexFrom = 8;

        private readonly Dictionary<Key, int> _positions;
        private readonly int _count;

        private DictIndex(IReadOnlyList<DictItem> items)
        {
            _count = items.Count;
            _positions = new Dictionary<Key, int>(items.Count);
            for (int i = 0; i < items.Count; i++)
                if (Key.TryOf(items[i].Key, out var key) && !_positions.ContainsKey(key)) _positions.Add(key, i);
        }

        /// <summary>그 키의 자리, 없으면 -1.</summary>
        public static int Find(DictValue dict, Value key)
        {
            var items = dict.Items;
            if (items.Count < IndexFrom || !Key.TryOf(key, out var k)) return Linear(items, key, items.Count);
            // 여러 스레드가 같은 사전을 읽어도 된다: 다 만든 색인만 내놓고, 둘이 함께 만들면 하나가 남는다
            var index = Volatile.Read(ref dict.Index);
            if (index == null || index._count != items.Count)
            {
                index = new DictIndex(items);
                Volatile.Write(ref dict.Index, index);
            }
            return index._positions.TryGetValue(k, out int at) ? at : -1;
        }

        /// <summary>앞의 <paramref name="count"/>개 가운데 그 키의 자리, 없으면 -1.</summary>
        public static int Linear(IReadOnlyList<DictItem> items, Value key, int count)
        {
            for (int i = 0; i < count; i++)
                if (PureOps.ValuesEqual(items[i].Key, key)) return i;
            return -1;
        }

        /// <summary>
        /// 만드는 중인 사전의 키 자리 (컴프리헨션·사전 리터럴): 색인할 수 없는 키는 차례로 본다.
        /// </summary>
        public sealed class Builder
        {
            private readonly List<DictItem> _items;
            private readonly Dictionary<Key, int> _positions = new Dictionary<Key, int>();
            private bool _unindexed;

            public Builder(List<DictItem> items) => _items = items;

            public int Find(Value key)
            {
                if (Key.TryOf(key, out var k)) return _positions.TryGetValue(k, out int at) ? at : -1;
                return _unindexed ? Linear(_items, key, _items.Count) : -1;
            }

            public void Add(DictItem item)
            {
                if (Key.TryOf(item.Key, out var k)) _positions[k] = _items.Count;
                else _unindexed = true;
                _items.Add(item);
            }
        }

        /// <summary>
        /// 같은 값이면 같은 키: 정수와 정수인 고정소수점(2와 2.0)은 같은 수, 글자는 서수 비교. 그 밖의 값은 색인하지 않는다
        /// (정수·글자와 같을 수 없으므로 정수·글자를 찾을 때 빠뜨리지 않는다).
        /// </summary>
        private readonly struct Key : IEquatable<Key>
        {
            private readonly string? _text;
            private readonly long _number;

            private Key(string? text, long number)
            {
                _text = text;
                _number = number;
            }

            public static bool TryOf(Value value, out Key key)
            {
                switch (value)
                {
                    case IntValue i:
                        key = new Key(null, i.Value);
                        return true;
                    case FixedValue f when f.Value.Raw % Fixed.Scale == 0:
                        key = new Key(null, f.Value.Raw / Fixed.Scale);
                        return true;
                    case StrValue s:
                        key = new Key(s.Value, 0);
                        return true;
                    default:
                        key = default;
                        return false;
                }
            }

            public bool Equals(Key other) => _number == other._number && string.Equals(_text, other._text, StringComparison.Ordinal);
            public override bool Equals(object? obj) => obj is Key other && Equals(other);
            public override int GetHashCode() => _text == null ? _number.GetHashCode() : StringComparer.Ordinal.GetHashCode(_text);
        }
    }
}
