using System;
using System.Collections.Generic;
using MarketData.Common.Books;
using MarketData.Common.Matching;

namespace MarketData.Common.Strategies
{
    /// <summary>
    /// A taker that trades short-horizon momentum off the prints: when recent trade prices have
    /// drifted far enough from their window average, it crosses the spread in that direction
    /// with an ImmediateOrCancel order.
    /// </summary>
    /// <remarks>
    /// This bot exists so the sandbox has a strategy that pays the spread instead of earning
    /// it. Against anchored mean-reverting flow it should lose on average - it buys after the
    /// move up, just in time for the pull back - and the comparison table exists to show that
    /// honestly. It watches trade prices rather than the mid, because a market maker at the
    /// touch pins the mid in place while prints still move. A cooldown and a position cap keep
    /// it from firing every tick.
    /// </remarks>
    public sealed class MomentumTaker : IStrategy
    {
        public string Name => "momentum-taker";

        private readonly int _lookback;
        private readonly double _threshold;
        private readonly uint _size;
        private readonly int _cooldown;
        private readonly long _positionLimit;
        private readonly int _slippage;
        private readonly Queue<double> _prints;
        private double _printSum;
        private int _ticksSinceTrade = int.MaxValue;

        public MomentumTaker(int lookback = 24, double threshold = 0.75, uint size = 50,
            int cooldown = 20, long positionLimit = 300, int slippage = 16)
        {
            if (lookback < 2) throw new ArgumentOutOfRangeException(nameof(lookback));
            if (threshold <= 0) throw new ArgumentOutOfRangeException(nameof(threshold));
            if (size == 0) throw new ArgumentOutOfRangeException(nameof(size));

            _lookback = lookback;
            _threshold = threshold;
            _size = size;
            _cooldown = cooldown;
            _positionLimit = positionLimit;
            _slippage = slippage;
            _prints = new Queue<double>(lookback + 1);
        }

        public IReadOnlyList<Quote> OnTick(IReadOnlyList<MarketEvent> events, LimitOrderBook book,
            StrategyState state)
        {
            // Saturating increment: a plain ++ would overflow the int.MaxValue initializer to
            // int.MinValue and the cooldown gate would never open again.
            if (_ticksSinceTrade < _cooldown)
                _ticksSinceTrade++;

            var lastPrint = double.NaN;

            foreach (var e in events)
            {
                if (e.Type != MarketEventType.Traded)
                    continue;

                _prints.Enqueue(e.Price);
                _printSum += e.Price;
                lastPrint = e.Price;

                if (_prints.Count > _lookback)
                    _printSum -= _prints.Dequeue();
            }

            if (_prints.Count < _lookback || _ticksSinceTrade < _cooldown)
                return Array.Empty<Quote>();

            var drift = lastPrint - _printSum / _prints.Count;
            var orders = new List<Quote>(1);

            if (drift > _threshold && state.Position + _size <= _positionLimit &&
                book.TryGetBest(Side.Ask, out var ask, out _))
            {
                // Pay up through the book for an immediate fill; the IOC cancels the rest.
                orders.Add(new Quote(Side.Bid, ask + _slippage, _size, TimeInForce.ImmediateOrCancel));
                _ticksSinceTrade = 0;
            }
            else if (drift < -_threshold && state.Position - _size >= -_positionLimit &&
                     book.TryGetBest(Side.Bid, out var bid, out _))
            {
                orders.Add(new Quote(Side.Ask, bid - _slippage, _size, TimeInForce.ImmediateOrCancel));
                _ticksSinceTrade = 0;
            }

            return orders;
        }
    }
}
