using System;
using System.Collections.Generic;
using MarketData.Common.Books;
using MarketData.Common.Matching;

namespace MarketData.Common.Strategies
{
    /// <summary>
    /// A counterparty that knows the simulator's fair value and trades toward it: buys when the
    /// ask sits below fair minus an edge, sells when the bid sits above fair plus an edge.
    /// </summary>
    /// <remarks>
    /// This is the informed trader of the inference sandbox. It reads fair value straight from
    /// the <see cref="AnchoredFlow"/> it is constructed with - that is the point: in the model
    /// world someone really does know more than the tape. Its signature on the tape is that
    /// its trades predict the mid: after it buys, the mid tends to rise. A classifier watching
    /// only order flow can learn to recognize it, and a market maker that recognizes it should
    /// widen. It paces itself with a probability per opportunity so its signature is statistical,
    /// not a trade every tick.
    /// </remarks>
    public sealed class InformedTaker : IStrategy
    {
        public string Name => "informed-taker";

        private readonly AnchoredFlow _flow;
        private readonly Random _random;
        private readonly double _edge;
        private readonly double _tradeProbability;
        private readonly uint _maxSize;
        private readonly long _positionLimit;
        private readonly int _slippage;

        public InformedTaker(AnchoredFlow flow, int seed = 5, double edge = 1.0,
            double tradeProbability = 0.5, uint maxSize = 100, long positionLimit = 500,
            int slippage = 16)
        {
            _flow = flow ?? throw new ArgumentNullException(nameof(flow));
            if (maxSize == 0) throw new ArgumentOutOfRangeException(nameof(maxSize));

            _random = new Random(seed);
            _edge = edge;
            _tradeProbability = tradeProbability;
            _maxSize = maxSize;
            _positionLimit = positionLimit;
            _slippage = slippage;
        }

        public IReadOnlyList<Quote> OnTick(IReadOnlyList<MarketEvent> events, LimitOrderBook book,
            StrategyState state)
        {
            if (_random.NextDouble() >= _tradeProbability)
                return Array.Empty<Quote>();

            var fair = _flow.Fair;
            var orders = new List<Quote>(1);

            // Cheap ask relative to fair: buy. Rich bid relative to fair: sell.
            if (book.TryGetBest(Side.Ask, out var ask, out _) && ask < fair - _edge &&
                state.Position < _positionLimit)
            {
                var size = (uint)_random.Next(1, (int)_maxSize);
                orders.Add(new Quote(Side.Bid, ask + _slippage, size, TimeInForce.ImmediateOrCancel));
            }
            else if (book.TryGetBest(Side.Bid, out var bid, out _) && bid > fair + _edge &&
                     state.Position > -_positionLimit)
            {
                var size = (uint)_random.Next(1, (int)_maxSize);
                orders.Add(new Quote(Side.Ask, bid - _slippage, size, TimeInForce.ImmediateOrCancel));
            }

            return orders;
        }
    }
}
