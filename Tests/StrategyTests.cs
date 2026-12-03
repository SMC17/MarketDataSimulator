using System;
using System.Collections.Generic;
using System.Linq;
using MarketData.Common.Books;
using MarketData.Common.Matching;
using MarketData.Common.Strategies;
using Xunit;

namespace MarketData.Tests
{
    /// <summary>
    /// Tests for the strategy layer: the market maker's quoting rules, and the host's ledger and
    /// determinism guarantees.
    /// </summary>
    /// <remarks>
    /// The strategies trade through the real <see cref="LimitOrderBook"/>, so the engine's own
    /// differential suite already covers matching; these tests pin the behavior the strategies
    /// and the host add on top.
    /// </remarks>
    public class StrategyTests
    {
        private static (StrategyHost host, MarketMaker mm) NewRun(int seed = 17)
        {
            var book = new LimitOrderBook(-10_000, 10_000);
            var flow = new AnchoredFlow(book);
            var host = new StrategyHost(book, flow, seed);
            var mm = new MarketMaker();
            host.Register(mm);
            return (host, mm);
        }

        [Fact]
        public void MarketMaker_NeverQuotesCrossed()
        {
            var (host, mm) = NewRun();
            host.RunTicks(2_000);

            var events = new List<MarketEvent>();
            var book = host.Book;

            // Every pair the maker wants resting must have bid strictly below ask.
            for (var i = 0; i < 200; i++)
            {
                var quotes = mm.OnTick(events, book, host.StateOf(mm));
                var bid = quotes.Where(q => q.Side == Side.Bid).Select(q => (int?)q.Price).FirstOrDefault();
                var ask = quotes.Where(q => q.Side == Side.Ask).Select(q => (int?)q.Price).FirstOrDefault();

                if (bid.HasValue && ask.HasValue)
                    Assert.True(bid.Value < ask.Value, $"crossed pair: bid {bid} ask {ask}");

                foreach (var q in quotes)
                {
                    Assert.InRange(q.Price, book.MinPrice, book.MaxPrice);
                    Assert.True(q.Quantity > 0);
                }

                host.StepOnce();
            }
        }

        [Fact]
        public void MarketMaker_NeverTradesAgainstItself()
        {
            var (host, mm) = NewRun();
            host.RunTicks(5_000);

            // With requote-before-post each tick, two of the maker's own orders can never meet.
            // So every fill has exactly one side owned by the maker: the fills list must contain
            // no pair of records sharing an engine trade (same tick, price and quantity on
            // opposite sides by the same strategy).
            var own = host.Fills.Where(f => f.StrategyIndex == 0).ToList();
            var dupes = own.GroupBy(f => (f.Tick, f.Price, f.Quantity))
                .Where(g => g.Select(f => f.Side).Distinct().Count() > 1);

            Assert.Empty(dupes);
        }

        [Fact]
        public void MarketMaker_SkewsQuotesAgainstInventory()
        {
            var book = new LimitOrderBook(-10_000, 10_000);
            var host = new StrategyHost(book, null, 17);
            var mm = new MarketMaker();
            host.Register(mm);

            // Seed a tight two-sided book around zero, far from the band edges, so clamping
            // cannot mask the skew.
            var seed = new List<MarketEvent>();
            book.Submit(1, Side.Bid, OrderType.Limit, TimeInForce.GoodTilCancel, 90, 100, seed);
            book.Submit(2, Side.Ask, OrderType.Limit, TimeInForce.GoodTilCancel, 110, 100, seed);

            var events = new List<MarketEvent>();

            // Walk the touch so the maker's rolling volatility estimate is nonzero.
            for (var i = 1; i <= 8; i++)
            {
                book.Submit(100 + (ulong)i, Side.Bid, OrderType.Limit, TimeInForce.GoodTilCancel,
                    90 + (i % 3), 100, events);
                book.Submit(200 + (ulong)i, Side.Ask, OrderType.Limit, TimeInForce.GoodTilCancel,
                    110 - (i % 2), 100, events);
                mm.OnTick(events, book, host.StateOf(mm));
            }

            Assert.True(mm.Sigma2 > 0, "volatility estimate should be live after mid moves");

            var flat = mm.OnTick(events, book, host.StateOf(mm));

            var state = host.StateOf(mm);
            state.Position = 300;   // forced long, below the 500 limit
            var longQuotes = mm.OnTick(events, book, state);

            state.Position = -300;  // forced short
            var shortQuotes = mm.OnTick(events, book, state);

            var flatBid = flat.First(q => q.Side == Side.Bid).Price;
            var longBid = longQuotes.First(q => q.Side == Side.Bid).Price;
            var shortBid = shortQuotes.First(q => q.Side == Side.Bid).Price;

            Assert.True(longBid < flatBid, $"long inventory should lower the bid: {longBid} !< {flatBid}");
            Assert.True(shortBid > flatBid, $"short inventory should raise the bid: {shortBid} !> {flatBid}");
        }

        [Fact]
        public void MarketMaker_TurnsOffSideAtInventoryLimit()
        {
            var book = new LimitOrderBook(-10_000, 10_000);
            var host = new StrategyHost(book, null, 17);
            var mm = new MarketMaker(inventoryLimit: 500);
            host.Register(mm);

            var state = host.StateOf(mm);
            state.Position = 500;

            var events = new List<MarketEvent>();
            // Seed a two-sided book so the maker has a mid to quote around.
            book.Submit(1, Side.Bid, OrderType.Limit, TimeInForce.GoodTilCancel, 90, 100, events);
            book.Submit(2, Side.Ask, OrderType.Limit, TimeInForce.GoodTilCancel, 110, 100, events);

            var quotes = mm.OnTick(events, book, state);

            Assert.DoesNotContain(quotes, q => q.Side == Side.Bid);
            Assert.Contains(quotes, q => q.Side == Side.Ask);
        }

        [Fact]
        public void Host_IsDeterministicForASeed()
        {
            long cash1, pos1, fills1, cash2, pos2, fills2;

            var (host1, mm1) = NewRun(42);
            host1.RunTicks(3_000);
            (cash1, pos1, fills1) = (host1.StateOf(mm1).Cash, host1.StateOf(mm1).Position, host1.StateOf(mm1).Fills);

            var (host2, mm2) = NewRun(42);
            host2.RunTicks(3_000);
            (cash2, pos2, fills2) = (host2.StateOf(mm2).Cash, host2.StateOf(mm2).Position, host2.StateOf(mm2).Fills);

            Assert.Equal(cash1, cash2);
            Assert.Equal(pos1, pos2);
            Assert.Equal(fills1, fills2);
        }

        [Fact]
        public void Host_LedgerMatchesEngineEvents()
        {
            var (host, mm) = NewRun(7);
            host.RunTicks(3_000);

            var state = host.StateOf(mm);

            // Recompute cash and position independently from the fill records.
            long cash = 0, pos = 0;

            foreach (var f in host.Fills)
            {
                Assert.Equal(0, f.StrategyIndex);

                if (f.Side == Side.Bid)
                {
                    cash -= (long)f.Price * f.Quantity;
                    pos += f.Quantity;
                }
                else
                {
                    cash += (long)f.Price * f.Quantity;
                    pos -= f.Quantity;
                }
            }

            Assert.Equal(cash, state.Cash);
            Assert.Equal(pos, state.Position);
            Assert.Equal(host.Fills.Count, state.Fills);
        }

        [Fact]
        public void Host_PnLIsCashPlusPositionAtMid()
        {
            var (host, mm) = NewRun(99);
            host.RunTicks(2_000);

            var state = host.StateOf(mm);
            var expected = state.Cash + state.Position * host.CurrentMid();

            Assert.Equal(expected, host.PnL(mm), 6);
        }

        [Fact]
        public void MarketMaker_TradesAndStaysBounded()
        {
            var (host, mm) = NewRun(17);
            host.RunTicks(10_000);

            var state = host.StateOf(mm);

            // Ten thousand ticks of real flow must produce fills, and the inventory limit must hold.
            Assert.True(state.Fills > 0, "the maker never traded in 10k ticks of flow");
            Assert.True(state.MaxAbsPosition <= 500 + 100,
                $"inventory escaped its limit plus one quote size: {state.MaxAbsPosition}");
        }
    }
}
