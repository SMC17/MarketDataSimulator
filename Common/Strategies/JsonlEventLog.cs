using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using MarketData.Common.Matching;

namespace MarketData.Common.Strategies
{
    /// <summary>
    /// Writes every engine event as one JSON line and keeps a running SHA-256 over the exact
    /// bytes written, so a run can be fingerprinted and two runs compared by hash alone.
    /// </summary>
    /// <remarks>
    /// Same discipline as the jevy event log: deterministic bytes in, one hash out. Given the
    /// same seed, the same flow and the same strategies, the hash must match; a changed hash
    /// means the run changed. All values are numbers or fixed enum names, so the lines are
    /// built by hand - no serializer, no culture, no surprises.
    /// </remarks>
    public sealed class JsonlEventLog : IEventSink, IDisposable
    {
        private readonly StreamWriter _writer;
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private readonly int[] _counts = new int[8];
        private bool _disposed;

        public JsonlEventLog(string path)
        {
            _writer = new StreamWriter(path, append: false, new UTF8Encoding(false));
        }

        public long Events { get; private set; }

        /// <summary>Events seen per <see cref="MarketEventType"/>.</summary>
        public int CountOf(MarketEventType type) => _counts[(int)type];

        public void Record(long tick, in MarketEvent e)
        {
            var line = string.Concat(
                "{\"tick\":", tick.ToString(CultureInfo.InvariantCulture),
                ",\"type\":\"", e.Type.ToString(),
                "\",\"orderId\":", e.OrderId.ToString(CultureInfo.InvariantCulture),
                ",\"side\":\"", e.Side.ToString(),
                "\",\"price\":", e.Price.ToString(CultureInfo.InvariantCulture),
                ",\"qty\":", e.Quantity.ToString(CultureInfo.InvariantCulture),
                ",\"counterpartyId\":", e.CounterpartyOrderId.ToString(CultureInfo.InvariantCulture),
                "}");
            var bytes = Encoding.UTF8.GetBytes(line + "\n");
            _hash.AppendData(bytes);
            _writer.Write(line);
            _writer.Write('\n');
            _counts[(int)e.Type]++;
            Events++;
        }

        /// <summary>Lowercase hex SHA-256 of every byte written so far.</summary>
        public string HexHash()
        {
            _writer.Flush();
            return Convert.ToHexString(_hash.GetHashAndReset()).ToLowerInvariant();
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _writer.Dispose();
            _hash.Dispose();
            _disposed = true;
        }
    }
}
