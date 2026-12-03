using System.Collections.Generic;
using MarketData.Common.Books;
using MarketData.Common.Matching;

namespace MarketData.Common.Strategies
{
    /// <summary>
    /// A market maker whose spread answers the classifier: tight against noise, wider against
    /// momentum, widest against informed flow.
    /// </summary>
    /// <remarks>
    /// The point of the inference sandbox, made executable. Guessing the counterparty is only
    /// worth something if the guess changes a decision. Here the decision is the one a market
    /// maker actually has: how much edge to demand - and whether to quote at all. The width
    /// sweep showed a moderately wide quote does no better than a tight one against toxic flow,
    /// because it only gets filled on the biggest gaps. So when the tape looks informed, this
    /// wrapper stops quoting entirely: no fills, no new inventory, the loss curve freezes.
    /// Against momentum it demands a little more edge; against noise it stays tight. The inner
    /// bot is the same <see cref="MarketMaker"/>; only the floor moves, and the decision to
    /// stand down is the wrapper's.
    /// </remarks>
    public sealed class AdaptiveMarketMaker : IStrategy
    {
        public string Name => "adaptive-market-maker";

        private readonly MarketMaker _inner;
        private readonly CounterpartyClassifier _classifier;
        private readonly double _noiseSpread;
        private readonly double _momentumSpread;

        public AdaptiveMarketMaker(MarketMaker inner, CounterpartyClassifier classifier,
            double noiseSpread = 1.0, double momentumSpread = 2.0)
        {
            _inner = inner ?? throw new System.ArgumentNullException(nameof(inner));
            _classifier = classifier ?? throw new System.ArgumentNullException(nameof(classifier));
            _noiseSpread = noiseSpread;
            _momentumSpread = momentumSpread;
        }

        /// <summary>The spread floor currently in force - what the last classification set.</summary>
        public double CurrentSpread { get; private set; }

        /// <summary>True while the maker is standing down on an informed call.</summary>
        public bool StandingDown { get; private set; }

        public IReadOnlyList<Quote> OnTick(IReadOnlyList<MarketEvent> events, LimitOrderBook book,
            StrategyState state)
        {
            var call = _classifier.Call;

            if (call == CounterpartyKind.Informed)
            {
                // No quote survives contact with an informed taker; the only winning move is
                // not to play until the tape looks different.
                StandingDown = true;
                return System.Array.Empty<Quote>();
            }

            StandingDown = false;
            _inner.MinHalfSpread = call == CounterpartyKind.Momentum ? _momentumSpread : _noiseSpread;
            CurrentSpread = _inner.MinHalfSpread;
            return _inner.OnTick(events, book, state);
        }
    }
}
