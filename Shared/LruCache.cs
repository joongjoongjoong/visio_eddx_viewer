using System;
using System.Collections.Generic;

namespace EddxViewer.Shared
{
    public sealed class LruCache<TKey, TValue>
    {
        private readonly int _capacity;
        private readonly long _maxTotalWeight;
        private readonly Func<TValue, long> _weightSelector;
        private readonly object _syncRoot = new object();
        private readonly Dictionary<TKey, LinkedListNode<CacheEntry>> _map;
        private readonly LinkedList<CacheEntry> _list;
        private long _totalWeight;

        public LruCache(int capacity, IEqualityComparer<TKey> comparer = null)
        {
            if (capacity <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(capacity), "Cache capacity must be greater than zero.");
            }

            _capacity = capacity;
            _maxTotalWeight = 0L;
            _weightSelector = null;
            _map = comparer != null
                ? new Dictionary<TKey, LinkedListNode<CacheEntry>>(comparer)
                : new Dictionary<TKey, LinkedListNode<CacheEntry>>();
            _list = new LinkedList<CacheEntry>();
        }

        public LruCache(
            int capacity,
            long maxTotalWeight,
            Func<TValue, long> weightSelector,
            IEqualityComparer<TKey> comparer = null)
            : this(capacity, comparer)
        {
            if (maxTotalWeight <= 0L)
            {
                throw new ArgumentOutOfRangeException(nameof(maxTotalWeight), "Maximum total weight must be greater than zero.");
            }

            if (weightSelector == null)
            {
                throw new ArgumentNullException(nameof(weightSelector));
            }

            _maxTotalWeight = maxTotalWeight;
            _weightSelector = weightSelector;
        }

        public int Capacity => _capacity;

        public long MaxTotalWeight => _maxTotalWeight;

        public int Count
        {
            get
            {
                lock (_syncRoot)
                {
                    return _map.Count;
                }
            }
        }

        public long TotalWeight
        {
            get
            {
                lock (_syncRoot)
                {
                    return _totalWeight;
                }
            }
        }

        public bool TryGetValue(TKey key, out TValue value)
        {
            if (ReferenceEquals(key, null))
            {
                throw new ArgumentNullException(nameof(key));
            }

            lock (_syncRoot)
            {
                if (_map.TryGetValue(key, out LinkedListNode<CacheEntry> node))
                {
                    if (!ReferenceEquals(node, _list.First))
                    {
                        _list.Remove(node);
                        _list.AddFirst(node);
                    }

                    value = node.Value.Value;
                    return true;
                }
            }

            value = default;
            return false;
        }

        public void Set(TKey key, TValue value)
        {
            if (ReferenceEquals(key, null))
            {
                throw new ArgumentNullException(nameof(key));
            }

            long weight = ComputeWeight(value);
            lock (_syncRoot)
            {
                SetUnderLock(key, value, weight);
            }
        }

        public TValue GetOrAdd(TKey key, Func<TKey, TValue> factory)
        {
            if (ReferenceEquals(key, null))
            {
                throw new ArgumentNullException(nameof(key));
            }

            if (factory == null)
            {
                throw new ArgumentNullException(nameof(factory));
            }

            if (TryGetValue(key, out TValue existing))
            {
                return existing;
            }

            // Execute factory outside lock; if factory throws, nothing is cached.
            TValue created = factory(key);
            long weight = ComputeWeight(created);

            lock (_syncRoot)
            {
                if (_map.TryGetValue(key, out LinkedListNode<CacheEntry> raceWinner))
                {
                    if (!ReferenceEquals(raceWinner, _list.First))
                    {
                        _list.Remove(raceWinner);
                        _list.AddFirst(raceWinner);
                    }

                    return raceWinner.Value.Value;
                }

                SetUnderLock(key, created, weight);
                return created;
            }
        }

        public TValue GetOrAddNonNull(TKey key, Func<TKey, TValue> factory)
        {
            TryGetOrAdd(key, factory, v => !ReferenceEquals(v, null), out TValue result);
            return result;
        }

        public bool TryGetOrAdd(
            TKey key,
            Func<TKey, TValue> factory,
            Func<TValue, bool> shouldCache,
            out TValue value)
        {
            if (ReferenceEquals(key, null))
            {
                throw new ArgumentNullException(nameof(key));
            }

            if (factory == null)
            {
                throw new ArgumentNullException(nameof(factory));
            }

            if (TryGetValue(key, out value))
            {
                return true;
            }

            TValue created = factory(key);
            bool cacheable = shouldCache == null || shouldCache(created);

            if (!cacheable)
            {
                value = created;
                return false;
            }

            long weight = ComputeWeight(created);

            lock (_syncRoot)
            {
                if (_map.TryGetValue(key, out LinkedListNode<CacheEntry> raceWinner))
                {
                    if (!ReferenceEquals(raceWinner, _list.First))
                    {
                        _list.Remove(raceWinner);
                        _list.AddFirst(raceWinner);
                    }

                    value = raceWinner.Value.Value;
                    return true;
                }

                bool inserted = SetUnderLock(key, created, weight);
                value = created;
                return inserted;
            }
        }

        public bool Remove(TKey key)
        {
            if (ReferenceEquals(key, null))
            {
                throw new ArgumentNullException(nameof(key));
            }

            lock (_syncRoot)
            {
                if (_map.TryGetValue(key, out LinkedListNode<CacheEntry> node))
                {
                    _map.Remove(key);
                    _list.Remove(node);
                    _totalWeight -= node.Value.Weight;
                    return true;
                }
            }

            return false;
        }

        public void Clear()
        {
            lock (_syncRoot)
            {
                _map.Clear();
                _list.Clear();
                _totalWeight = 0L;
            }
        }

        private long ComputeWeight(TValue value)
        {
            if (_weightSelector == null)
            {
                return 0L;
            }

            long weight = _weightSelector(value);
            return weight < 0L ? 0L : weight;
        }

        private bool SetUnderLock(TKey key, TValue value, long weight)
        {
            if (_maxTotalWeight > 0L && weight > _maxTotalWeight)
            {
                if (_map.TryGetValue(key, out LinkedListNode<CacheEntry> oversizedExisting))
                {
                    _map.Remove(key);
                    _list.Remove(oversizedExisting);
                    _totalWeight -= oversizedExisting.Value.Weight;
                }

                return false;
            }

            if (_map.TryGetValue(key, out LinkedListNode<CacheEntry> existingNode))
            {
                _totalWeight -= existingNode.Value.Weight;
                if (!ReferenceEquals(existingNode, _list.First))
                {
                    _list.Remove(existingNode);
                    _list.AddFirst(existingNode);
                }

                while (_maxTotalWeight > 0L &&
                       _totalWeight > _maxTotalWeight - weight &&
                       _list.Last != null &&
                       !ReferenceEquals(_list.Last, existingNode))
                {
                    LinkedListNode<CacheEntry> victim = _list.Last;
                    _list.RemoveLast();
                    _map.Remove(victim.Value.Key);
                    _totalWeight -= victim.Value.Weight;
                }

                existingNode.Value = new CacheEntry(key, value, weight);
                _totalWeight += weight;
                return true;
            }

            while ((_map.Count >= _capacity || (_maxTotalWeight > 0L && _totalWeight > _maxTotalWeight - weight)) &&
                   _list.Last != null)
            {
                LinkedListNode<CacheEntry> victim = _list.Last;
                _list.RemoveLast();
                _map.Remove(victim.Value.Key);
                _totalWeight -= victim.Value.Weight;
            }

            LinkedListNode<CacheEntry> added = _list.AddFirst(new CacheEntry(key, value, weight));
            _map[key] = added;
            _totalWeight += weight;
            return true;
        }

        private readonly struct CacheEntry
        {
            public CacheEntry(TKey key, TValue value, long weight)
            {
                Key = key;
                Value = value;
                Weight = weight;
            }

            public TKey Key { get; }

            public TValue Value { get; }

            public long Weight { get; }
        }
    }
}
