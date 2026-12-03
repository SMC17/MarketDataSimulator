using System.Linq;
using MarketData.Common.Books;
using MarketData.Common.Matching;
using MarketData.Common.Strategies;
using Xunit;

namespace MarketData.Tests
{
    /// <summary>Tests for counterparty inference: the informed bot, the classifier, the payoff.</summary>
    public class InferenceTests
    {
        private static (StrategyHost Host, CounterpartyClassifier Classifier, MarketMaker Mm)
            RunScenario(IStrategy counterparty, AnchoredFlow flow, LimitOrderBook book, int ticks, int seed)
        {
            var host = new StrategyHost(book, flow, seed);
            var mm = new MarketMaker();
            var classifier = new CounterpartyClassifier();
            host.Register(mm);
            host.Register(counterparty);
            host.Register(classifier);
            host.RunTicks(ticks);
            return (host, classifier, mm);
        }

        private static LimitOrderBook NewBook(out AnchoredFlow flow)
        {
            var book = new LimitOrderBook(-10_000, 10_000);
            flow = new AnchoredFlow(book, takeProbability: 0.0);
            return book;
        }

        [Fact]
        public void Classifier_names_noise()
        {
            var book = NewBook(out var flow);
            var noise = new NoiseTrader(seed: 91, tradeProbability: 0.05, slippage: 2);
            var (_, classifier, _) = RunScenario(noise, flow, book, 5_000, 17);
            Assert.Equal(CounterpartyKind.Noise, classifier.Call);
        }

        [Fact]
        public void Classifier_names_momentum()
        {
            var book = NewBook(out var flow);
            var (_, classifier, _) = RunScenario(new MomentumTaker(slippage: 2), flow, book, 5_000, 17);
            Assert.Equal(CounterpartyKind.Momentum, classifier.Call);
        }

        [Fact]
        public void Classifier_names_informed()
        {
            var book = NewBook(out var flow);
            var (_, classifier, _) = RunScenario(new InformedTaker(flow, slippage: 4), flow, book, 5_000, 17);
            Assert.Equal(CounterpartyKind.Informed, classifier.Call);
        }

        [Fact]
        public void Informed_taker_buys_below_fair_and_sells_above()
        {
            var book = new LimitOrderBook(-10_000, 10_000);
            var flow = new AnchoredFlow(book, takeProbability: 0.0);
            var events = new System.Collections.Generic.List<MarketEvent>();

            // Pin the book away from fair in both directions: fair starts at the anchor (0).
            // Ask at -5 (below fair - edge): the bot should buy.
            book.Submit(1, Side.Ask, OrderType.Limit, TimeInForce.GoodTilCancel, -5, 100, events);
            var taker = new InformedTaker(flow, edge: 1.0, tradeProbability: 1.0);
            var quotes = taker.OnTick(events, book, new StrategyState());
            Assert.Single(quotes);
            Assert.Equal(Side.Bid, quotes[0].Side);
            Assert.Equal(TimeInForce.ImmediateOrCancel, quotes[0].Tif);

            // Bid at +5 (above fair + edge): the bot should sell.
            var book2 = new LimitOrderBook(-10_000, 10_000);
            book2.Submit(1, Side.Bid, OrderType.Limit, TimeInForce.GoodTilCancel, 5, 100, events);
            var quotes2 = taker.OnTick(events, book2, new StrategyState());
            Assert.Single(quotes2);
            Assert.Equal(Side.Ask, quotes2[0].Side);

            // Prices at fair: nothing to do.
            var book3 = new LimitOrderBook(-10_000, 10_000);
            book3.Submit(1, Side.Bid, OrderType.Limit, TimeInForce.GoodTilCancel, -1, 100, events);
            book3.Submit(2, Side.Ask, OrderType.Limit, TimeInForce.GoodTilCancel, 1, 100, events);
            Assert.Empty(taker.OnTick(events, book3, new StrategyState()));
        }

        [Fact]
        public void Adaptive_maker_stands_down_against_informed_flow()
        {
            // Fixed maker for comparison.
            var book = NewBook(out var flow);
            var fixedHost = new StrategyHost(book, flow, 17);
            var fixedMm = new MarketMaker();
            fixedHost.Register(fixedMm);
            fixedHost.Register(new InformedTaker(flow, seed: 17, slippage: 4));
            fixedHost.Register(new CounterpartyClassifier());
            fixedHost.RunTicks(10_000);

            // Adaptive maker, same seed and counterparty.
            var book2 = NewBook(out var flow2);
            var adaptiveHost = new StrategyHost(book2, flow2, 17);
            var classifier = new CounterpartyClassifier();
            var adaptive = new AdaptiveMarketMaker(new MarketMaker(), classifier);
            adaptiveHost.Register(adaptive);
            adaptiveHost.Register(new InformedTaker(flow2, seed: 17, slippage: 4));
            adaptiveHost.Register(classifier);
            adaptiveHost.RunTicks(10_000);

            var fixedState = fixedHost.StateOf(fixedMm);
            var adaptiveState = adaptiveHost.StateOf(adaptive);

            // After detection the adaptive maker stops quoting: far fewer fills, capped inventory.
            Assert.True(adaptiveState.Fills < fixedState.Fills / 5);
            Assert.True(adaptiveState.MaxAbsPosition < fixedState.MaxAbsPosition / 2);
            Assert.True(adaptive.StandingDown);
        }

        [Fact]
        public void Classifier_ignores_background_flow_trades()
        {
            // With flow takers on and no counterparty bot, the classifier must see nothing:
            // flow orders use low ids, below the strategy id base.
            var book = new LimitOrderBook(-10_000, 10_000);
            var flow = new AnchoredFlow(book); // default flow includes its own takers
            var host = new StrategyHost(book, flow, 17);
            var classifier = new CounterpartyClassifier();
            host.Register(new MarketMaker());
            host.Register(classifier);
            host.RunTicks(2_000);
            Assert.Equal(0, classifier.TradesSeen);
        }
    }
}
