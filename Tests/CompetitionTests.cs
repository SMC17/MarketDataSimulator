using System;
using System.IO;
using MarketData.Common.Books;
using MarketData.Common.Matching;
using MarketData.Common.Strategies;
using Xunit;

namespace MarketData.Tests
{
    /// <summary>Tests for the competition sandbox: bots, the event log and determinism.</summary>
    public class CompetitionTests
    {
        private static string RunAndHash(int seed, int ticks)
        {
            var path = Path.Combine(Path.GetTempPath(), $"compete-{Guid.NewGuid():N}.jsonl");
            using var log = new JsonlEventLog(path);

            var book = new LimitOrderBook(-10_000, 10_000);
            var host = new StrategyHost(book, new AnchoredFlow(book), seed);
            host.Register(new MarketMaker());
            host.Register(new MomentumTaker());
            host.Register(new NoiseTrader(seed: seed * 31 + 7));
            host.Sink = log;
            host.RunTicks(ticks);

            return log.HexHash();
        }

        private static StrategyHost RunCompetition(int ticks, int seed,
            out MarketMaker mm, out MomentumTaker momentum, out NoiseTrader noise)
        {
            var book = new LimitOrderBook(-10_000, 10_000);
            var host = new StrategyHost(book, new AnchoredFlow(book), seed);

            mm = new MarketMaker();
            momentum = new MomentumTaker();
            noise = new NoiseTrader(seed: seed * 31 + 7);

            host.Register(mm);
            host.Register(momentum);
            host.Register(noise);
            host.RunTicks(ticks);
            return host;
        }

        [Fact]
        public void Same_seed_same_log_hash()
        {
            Assert.Equal(RunAndHash(17, 2_000), RunAndHash(17, 2_000));
        }

        [Fact]
        public void Different_seed_different_log_hash()
        {
            Assert.NotEqual(RunAndHash(17, 500), RunAndHash(18, 500));
        }

        [Fact]
        public void Log_records_trades_and_line_count_matches()
        {
            var path = Path.Combine(Path.GetTempPath(), $"compete-{Guid.NewGuid():N}.jsonl");
            long events;
            int traded;

            using (var log = new JsonlEventLog(path))
            {
                var book = new LimitOrderBook(-10_000, 10_000);
                var host = new StrategyHost(book, new AnchoredFlow(book), 17);
                host.Register(new MarketMaker());
                host.Sink = log;
                host.RunTicks(1_000);
                events = log.Events;
                traded = log.CountOf(MarketEventType.Traded);
                _ = log.HexHash();
            }

            Assert.True(events > 0);
            Assert.True(traded > 0);
            Assert.Equal(events, File.ReadAllLines(path).Length);
        }

        [Fact]
        public void Taker_bots_cross_the_spread_as_takers()
        {
            var host = RunCompetition(5_000, 17, out var mm, out var momentum, out var noise);

            // The taker bots must trade, and their fills should be aggressive.
            Assert.True(host.StateOf(momentum).TakerFills > 0);
            Assert.True(host.StateOf(noise).TakerFills > 0);

            // The market maker should not be crossing the spread to get filled.
            Assert.True(host.StateOf(mm).TakerFills <= host.StateOf(mm).Fills / 10 + 1);
        }

        [Fact]
        public void Position_caps_hold()
        {
            var host = RunCompetition(5_000, 17, out var mm, out var momentum, out var noise);

            Assert.True(host.StateOf(momentum).MaxAbsPosition <= 300 + 50);
            Assert.True(host.StateOf(noise).MaxAbsPosition <= 500 + 100);
            Assert.True(host.StateOf(mm).MaxAbsPosition <= 500 + 100);
        }
    }
}
