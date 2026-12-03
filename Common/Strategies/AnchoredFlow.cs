using System;
using System.Collections.Generic;
using MarketData.Common.Books;
using MarketData.Common.Matching;

namespace MarketData.Common.Strategies
{
    /// <summary>
    /// Background order flow around a mean-reverting fair value.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The engine's <see cref="OrderFlowSimulator"/> centers new orders on the current touch,
    /// which lets the mid random-walk to the edge of the price band. That is fine for testing the
    /// book, but useless for judging a strategy: against an unanchored walk, every market maker
    /// gets run over and the only lesson is "do not make markets in a one-way world".
    /// </para>
    /// <para>
    /// Here a latent fair value follows an Ornstein-Uhlenbeck pull toward a fixed anchor,
    /// fair += theta * (anchor - fair) + shock. Passive orders rest a few ticks away from fair
    /// (never closer than a minimum offset, so the natural touch stays a few ticks wide), levels
    /// are thin enough to be consumed, and market orders occasionally take the best price. The
    /// book therefore behaves the way a quiet real instrument does: the spread is several ticks,
    /// the inside moves around, but the mid comes back. That is the environment spread-capture
    /// results mean anything in - and it is still simulated flow, not a market.
    /// </para>
    /// <para>
    /// Order ids are drawn from a low range that cannot collide with the host's strategy ids.
    /// Deterministic given the caller's <see cref="Random"/>.
    /// </para>
    /// </remarks>
    public sealed class AnchoredFlow : IFlowSource
    {
        private readonly LimitOrderBook _book;
        private readonly double _anchor;
        private readonly double _theta;
        private readonly double _shock;
        private readonly int _halfSpread;
        private readonly double _takeProbability;
        private readonly double _informedFraction;
        private readonly uint _maxPassiveSize;
        private readonly uint _maxTakeSize;
        private readonly int _minOffset;
        private readonly List<ulong> _live = new();
        private ulong _nextId = 1;
        private double _fair;
        private double _lastShock;

        /// <param name="informedFraction">
        /// Share of takers that trade in the direction of this tick's fair-value shock. The rest
        /// are noise and trade at random. A market maker can only earn a spread when some flow is
        /// noise; against purely informed takers every fill is adversely selected.
        /// </param>
        /// <param name="minOffset">
        /// Closest distance in ticks that a passive order may rest from fair. Without it the
        /// accumulated book converges to a one-tick spread and no quoting strategy has room to
        /// improve the touch.
        /// </param>
        public AnchoredFlow(LimitOrderBook book, double anchor = 0, double halfSpread = 10,
            double theta = 0.05, double shock = 1.0, double takeProbability = 0.10,
            double informedFraction = 0.25, uint maxPassiveSize = 150, uint maxTakeSize = 300,
            int minOffset = 2)
        {
            _book = book ?? throw new ArgumentNullException(nameof(book));
            _anchor = anchor;
            _halfSpread = Math.Max(1, (int)Math.Round(halfSpread));
            _theta = theta;
            _shock = shock;
            _takeProbability = takeProbability;
            _informedFraction = Math.Clamp(informedFraction, 0, 1);
            _maxPassiveSize = maxPassiveSize;
            _maxTakeSize = maxTakeSize;
            _minOffset = Math.Max(1, minOffset);
            _fair = anchor;
        }

        /// <summary>The current latent fair value.</summary>
        public double Fair => _fair;

        public void Step(Random random, ICollection<MarketEvent> events)
        {
            // Box-Muller shock on the OU pull keeps the path continuous-looking rather than
            // a coin-flip walk.
            var u1 = 1.0 - random.NextDouble();
            var u2 = 1.0 - random.NextDouble();
            var normal = Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
            _lastShock = _shock * normal;
            _fair += _theta * (_anchor - _fair) + _lastShock;

            var roll = random.NextDouble();

            if (roll < _takeProbability)
            {
                Take(random, events);
                return;
            }

            if (_live.Count > 0 && roll < _takeProbability + 0.30)
            {
                Cancel(random, events);
                return;
            }

            if (roll < _takeProbability + 0.30 + 0.45)
                Add(random, events);
        }

        private void Add(Random random, ICollection<MarketEvent> events)
        {
            var side = random.Next(2) == 0 ? Side.Bid : Side.Ask;
            var offset = _minOffset + random.Next(0, _halfSpread);
            var price = side == Side.Bid
                ? (int)Math.Round(_fair) - _halfSpread + offset
                : (int)Math.Round(_fair) + _halfSpread - offset;

            if (price < _book.MinPrice || price > _book.MaxPrice)
                return;

            var id = _nextId++;
            var size = (uint)random.Next(1, (int)_maxPassiveSize);
            var result = _book.Submit(id, side, OrderType.Limit, TimeInForce.GoodTilCancel,
                price, size, events);

            if (!result.Rejected && result.RestingQuantity > 0)
                _live.Add(id);
        }

        private void Cancel(Random random, ICollection<MarketEvent> events)
        {
            var index = random.Next(_live.Count);
            var id = _live[index];
            _live[index] = _live[_live.Count - 1];
            _live.RemoveAt(_live.Count - 1);

            if (!_book.Cancel(id, events))
            {
                // Already traded out; nothing to do.
            }
        }

        private void Take(Random random, ICollection<MarketEvent> events)
        {
            // Informed takers trade with this tick's shock: a positive shock means a buy. Noise
            // takers pick a side at random. Both take the best opposite price they can see.
            Side side;
            if (Math.Abs(_lastShock) > 0.5 && random.NextDouble() < _informedFraction)
                side = _lastShock > 0 ? Side.Bid : Side.Ask;
            else
                side = random.Next(2) == 0 ? Side.Bid : Side.Ask;

            var opposite = side == Side.Bid ? Side.Ask : Side.Bid;

            if (!_book.TryGetBest(opposite, out var price, out var available) || available == 0)
                return;

            var quantity = (uint)Math.Max(1, random.Next(1, (int)Math.Min(available, _maxTakeSize)));
            _book.Submit(_nextId++, side, OrderType.Limit, TimeInForce.ImmediateOrCancel,
                side == Side.Bid ? price + _halfSpread : price - _halfSpread, quantity, events);
        }
    }
}
