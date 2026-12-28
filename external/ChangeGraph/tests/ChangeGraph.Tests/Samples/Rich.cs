using System;
using System.Collections.Generic;

namespace Shop.Billing
{
    /// <summary>Things with { braces } in comments; and "strings".</summary>
    [Serializable]
    public sealed partial class Invoice<T> : IComparable<Invoice<T>> where T : class, new()
    {
        private readonly List<T> _lines = new();
        private const string Template = "{0} ; { not a block";
        private static readonly string Raw = @"C:\path\""quoted"" { ; }";
        public event EventHandler? Changed;

        #region Construction
        public Invoice(int capacity) : this()
        {
            _lines = new List<T>(capacity);
        }

        public Invoice() { }
        #endregion

        // A property with accessors
        public int Count { get { return _lines.Count; } }

        public decimal Rate { get; set; } = 0.05m;

        public string Label => $"Invoice {{ {Count} }}";

        public T this[int index] => _lines[index];

        [Obsolete("use Add2")]
        public void Add(T item)
        {
            if (item == null) { throw new ArgumentNullException(nameof(item)); }
            _lines.Add(item);
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public async System.Threading.Tasks.Task<List<TOut>> MapAsync<TOut>(Func<T, TOut> map)
            where TOut : notnull
        {
            await System.Threading.Tasks.Task.Yield();
            var result = new List<TOut>();
            foreach (var l in _lines) { result.Add(map(l)); }
            return result;
        }

        public (int Total, int Count) Summary() => (0, _lines.Count);

        public int CompareTo(Invoice<T>? other) => Count.CompareTo(other?.Count ?? 0);

        public static Invoice<T> operator +(Invoice<T> a, Invoice<T> b) => a;

        private Func<int, int> _square = x =>
        {
            return x * x;
        };

        public enum State { Open, Paid }

        private interface IRule
        {
            bool Applies(T item);
            string Name { get; }
        }

        public record Line(string Sku, int Qty);
    }

    public delegate void Notify(string message);

    public struct Money
    {
        public decimal Amount;
        public override string ToString() => Amount.ToString();
    }
}
