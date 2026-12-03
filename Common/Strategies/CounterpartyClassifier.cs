using System;
using System.Collections.Generic;
using MarketData.Common.Books;
using MarketData.Common.Matching;

namespace MarketData.Common.Strategies
{
    /// <summary>What the classifier thinks the counterparty is.</summary>
    public enum CounterpartyKind
    {
        Unknown = 0,
        Noise = 1,
        Momentum = 2,
        Informed = 3,
    }

    /// <summary>
    /// Watches the tape and infers which kind of counterparty is on the other side, from order
    /// flow alone. It never trades.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Two statistics do the work, both updated online from the mid series and the trades of
    /// strategy-side aggressors (order ids above the host's base, which the background flow
    /// never uses):
    /// </para>
    /// <para>
    /// PreTradeDrift: signed correlation between a trade's direction and where the mid was
    /// already moving before the trade. A momentum taker buys into up-moves, so this is clearly
    /// positive for momentum and near zero for anyone else.
    /// </para>
    /// <para>
    /// PostTradeDrift: signed mid change over the ticks after the trade. An informed taker's
    /// trades predict the mid - after it buys, the mid rises - so this is clearly positive for
    /// informed flow. Noise sits near zero, and momentum goes negative because the move it
    /// chased reverts.
    /// </para>
    /// <para>
    /// The call is informed when PostTradeDrift clears its bar, momentum when PreTradeDrift
    /// clears its bar but PostTradeDrift does not, and noise when enough trades have been seen
    /// and neither clears. Informed is checked first because both bots trade in the direction
    /// the mid was already moving - what separates a chaser from someone who knows something is
    /// what happens after the trade: the chaser's move reverts, the informed trade keeps paying.
    /// </para>
    /// </remarks>
    public sealed class CounterpartyClassifier : IStrategy
    {
        public string Name => "counterparty-classifier";

        private readonly ulong _strategyIdBase;
        private readonly int _horizon;
        private readonly int _minTrades;
        private readonly double _bar;

        private readonly List<(long Tick, double Mid)> _midHistory = new();
        private readonly List<(long Tick, int Sign, double Mid)> _pending = new();
        private long _tick = -1;

        private double _preSum;
        private int _preCount;
        private double _postSum;
        private int _postCount;

        /// <param name="strategyIdBase">First order id the host hands to strategies. Aggressor
        /// ids at or above it come from strategy bots, not the background flow.</param>
        public CounterpartyClassifier(ulong strategyIdBase = 1_000_000_000, int horizon = 25,
            int minTrades = 40, double bar = 0.4)
        {
            _strategyIdBase = strategyIdBase;
            _horizon = horizon;
            _minTrades = minTrades;
            _bar = bar;
        }

        /// <summary>Signed mean pre-trade mid drift per counterparty trade, in ticks.</summary>
        public double PreTradeDrift => _preCount == 0 ? 0 : _preSum / _preCount;

        /// <summary>Signed mean post-trade mid drift per counterparty trade, in ticks.</summary>
        public double PostTradeDrift => _postCount == 0 ? 0 : _postSum / _postCount;

        /// <summary>Counterparty trades attributed so far.</summary>
        public int TradesSeen { get; private set; }

        /// <summary>The current classification.</summary>
        public CounterpartyKind Call
        {
            get
            {
                if (TradesSeen < _minTrades)
                    return CounterpartyKind.Unknown;

                if (PostTradeDrift > _bar)
                    return CounterpartyKind.Informed;

                if (PreTradeDrift > _bar)
                    return CounterpartyKind.Momentum;

                return CounterpartyKind.Noise;
            }
        }

        public IReadOnlyList<Quote> OnTick(IReadOnlyList<MarketEvent> events, LimitOrderBook book,
            StrategyState state)
        {
            _tick++;

            double mid;
            if (book.TryGetBest(Side.Bid, out var bid, out _) &&
                book.TryGetBest(Side.Ask, out var ask, out _))
            {
                mid = (bid + ask) / 2.0;
            }
            else if (_midHistory.Count > 0)
            {
                mid = _midHistory[_midHistory.Count - 1].Mid;
            }
            else
            {
                return Array.Empty<Quote>();
            }

            _midHistory.Add((_tick, mid));

            // Settle pending trades whose post-trade horizon has passed.
            for (var i = _pending.Count - 1; i >= 0; i--)
            {
                var (tick, sign, atMid) = _pending[i];
                if (_tick - tick < _horizon)
                    continue;

                _postSum += sign * (mid - atMid);
                _postCount++;
                _pending.RemoveAt(i);
            }

            foreach (var e in events)
            {
                if (e.Type != MarketEventType.Traded || e.CounterpartyOrderId < _strategyIdBase)
                    continue;

                // Aggressor side is the opposite of the resting side recorded on the event.
                var sign = e.Side == Side.Bid ? -1 : 1;
                TradesSeen++;

                // Pre-trade drift: mid now minus mid one horizon ago, signed by trade direction.
                var back = BackMid(_horizon);
                if (!double.IsNaN(back))
                {
                    _preSum += sign * (mid - back);
                    _preCount++;
                }

                _pending.Add((_tick, sign, mid));
            }

            return Array.Empty<Quote>();
        }

        private double BackMid(int ticks)
        {
            var target = _tick - ticks;
            if (target < 0 || _midHistory.Count == 0)
                return double.NaN;

            // The history is append-only and dense (one entry per tick), so indexing works.
            var first = _midHistory[0].Tick;
            var index = (int)(target - first);
            if (index < 0)
                return double.NaN;

            return _midHistory[index].Mid;
        }
    }
}
