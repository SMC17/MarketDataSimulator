using System;
using System.Collections.Generic;
using MarketData.Common.Books;
using MarketData.Common.Matching;

namespace MarketData.Common.Strategies
{
    /// <summary>
    /// A baseline taker that crosses the spread at random: random side, random size, a fixed
    /// probability per tick, position capped both ways.
    /// </summary>
    /// <remarks>
    /// The control group of the sandbox. It has no signal at all, so its expected PnL is the
    /// negative of the spread it pays - any strategy that cannot beat it has no edge. It draws
    /// from its own seeded <see cref="Random"/>, so a competition stays deterministic for a
    /// given seed.
    /// </remarks>
    public sealed class NoiseTrader : IStrategy
    {
        public string Name => "noise-trader";

        private readonly Random _random;
        private readonly double _tradeProbability;
        private readonly uint _maxSize;
        private readonly long _positionLimit;
        private readonly int _slippage;

        public NoiseTrader(int seed = 1, double tradeProbability = 0.02, uint maxSize = 100,
            long positionLimit = 500, int slippage = 16)
        {
            if (maxSize == 0) throw new ArgumentOutOfRangeException(nameof(maxSize));

            _random = new Random(seed);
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

            var side = _random.Next(2) == 0 ? Side.Bid : Side.Ask;
            var opposite = side == Side.Bid ? Side.Ask : Side.Bid;

            if (!book.TryGetBest(opposite, out var price, out _))
                return Array.Empty<Quote>();

            var size = (uint)_random.Next(1, (int)_maxSize);

            if (side == Side.Bid && state.Position + size > _positionLimit)
                return Array.Empty<Quote>();

            if (side == Side.Ask && state.Position - size < -_positionLimit)
                return Array.Empty<Quote>();

            var limit = side == Side.Bid ? price + _slippage : price - _slippage;
            return new List<Quote>(1)
            {
                new Quote(side, limit, size, TimeInForce.ImmediateOrCancel)
            };
        }
    }
}
