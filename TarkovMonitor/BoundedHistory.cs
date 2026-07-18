namespace TarkovMonitor
{
    internal sealed class BoundedHistory<T>
    {
        private readonly object sync = new();
        private readonly T?[] items;
        private readonly int maximumWeight;
        private readonly Func<T, int> getWeight;
        private readonly Action<T>? itemEvicted;
        private T[]? snapshot;
        private int start;
        private int count;
        private int totalWeight;

        public BoundedHistory(
            int capacity,
            int maximumWeight = int.MaxValue,
            Func<T, int>? getWeight = null,
            Action<T>? itemEvicted = null)
        {
            if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
            if (maximumWeight <= 0) throw new ArgumentOutOfRangeException(nameof(maximumWeight));

            items = new T[capacity];
            this.maximumWeight = maximumWeight;
            this.getWeight = getWeight ?? (_ => 1);
            this.itemEvicted = itemEvicted;
        }

        public IReadOnlyList<T> Snapshot
        {
            get
            {
                lock (sync)
                {
                    if (snapshot != null) return snapshot;

                    snapshot = new T[count];
                    for (var i = 0; i < count; i++)
                    {
                        snapshot[i] = items[(start + i) % items.Length]!;
                    }
                    return snapshot;
                }
            }
        }

        public void Add(T item)
        {
            lock (sync)
            {
                var itemWeight = Math.Min(maximumWeight, Math.Max(0, getWeight(item)));
                while (count > 0 &&
                    (count == items.Length || totalWeight + itemWeight > maximumWeight))
                {
                    EvictOldest();
                }

                var index = (start + count) % items.Length;
                items[index] = item;
                count++;
                totalWeight += itemWeight;
                snapshot = null;
            }
        }

        public void ItemChanged()
        {
            lock (sync)
            {
                totalWeight = 0;
                for (var i = 0; i < count; i++)
                    totalWeight += Math.Min(maximumWeight,
                        Math.Max(0, getWeight(items[(start + i) % items.Length]!)));
                while (count > 1 && totalWeight > maximumWeight) EvictOldest();
                snapshot = null;
            }
        }

        public void Clear()
        {
            lock (sync)
            {
                while (count > 0) EvictOldest();
                snapshot = Array.Empty<T>();
            }
        }

        private void EvictOldest()
        {
            var item = items[start]!;
            items[start] = default;
            start = (start + 1) % items.Length;
            count--;
            totalWeight -= Math.Min(maximumWeight, Math.Max(0, getWeight(item)));
            itemEvicted?.Invoke(item);
            snapshot = null;
        }
    }
}
