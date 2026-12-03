using System;
using System.Collections.Generic;
using MarketData.Common.Books;
using MarketData.Common.Matching;
using MarketData.Common.Strategies;

namespace MarketData.Bench
{
    /// <summary>
    /// The counterparty-inference sandbox: run the classifier against each counterparty bot in
    /// turn, behind a curtain of otherwise-identical anchored flow, and check whether it names
    /// the right one.
    /// </summary>
    /// <remarks>
    /// The background flow generates no takers of its own in these runs (takeProbability 0), so
    /// every aggressive trade on the tape comes from the counterparty bot. The classifier sees
    /// only engine events and the book - never which bot was registered. Usage: `infer [ticks]`.
    /// Simulated flow, not a market.
    /// </remarks>
    public static class InferenceBenchmark
    {
        public static int Run(string[] args)
        {
            var ticks = args.Length > 0 && int.TryParse(args[0], out var t) ? t : 20_000;
            var seeds = new[] { 7, 17, 42, 99, 123, 2024 };

            Console.WriteLine($"Host: {Environment.OSVersion}; .NET {Environment.Version}; " +
                              $"{Environment.ProcessorCount} logical CPUs");
            Console.WriteLine($"Inference: {ticks:N0} ticks per run, seeds [{string.Join(", ", seeds)}], " +
                              $"anchored flow with no flow takers (simulated flow, not a market)");
            Console.WriteLine();
            Console.WriteLine("  counterparty   | correct | median trades | median pre-drift | median post-drift");
            Console.WriteLine("  ---------------+---------+---------------+------------------+-------------------");

            var totalCorrect = 0;
            var scenarios = new (string Label, CounterpartyKind Truth, Func<AnchoredFlow, int, IStrategy> Make)[]
            {
                ("noise", CounterpartyKind.Noise, (_, seed) => new NoiseTrader(seed: seed * 31 + 7, tradeProbability: 0.05, slippage: 2)),
                ("momentum", CounterpartyKind.Momentum, (_, _) => new MomentumTaker(slippage: 2)),
                ("informed", CounterpartyKind.Informed, (f, seed) => new InformedTaker(f, seed: seed, slippage: 4)),
            };

            foreach (var (label, truth, make) in scenarios)
            {
                var correct = 0;
                var trades = new List<double>();
                var pres = new List<double>();
                var posts = new List<double>();

                foreach (var seed in seeds)
                {
                    var book = new LimitOrderBook(-10_000, 10_000);
                    var flow = new AnchoredFlow(book, takeProbability: 0.0);
                    var host = new StrategyHost(book, flow, seed);

                    var mm = new MarketMaker();
                    var counterparty = make(flow, seed);
                    var classifier = new CounterpartyClassifier();

                    host.Register(mm);
                    host.Register(counterparty);
                    host.Register(classifier);
                    host.RunTicks(ticks);

                    if (classifier.Call == truth)
                        correct++;

                    trades.Add(classifier.TradesSeen);
                    pres.Add(classifier.PreTradeDrift);
                    posts.Add(classifier.PostTradeDrift);
                }

                totalCorrect += correct;
                Console.WriteLine($"  {label,-14} | {correct,7}/{seeds.Length} | {Median(trades),13:N0} | " +
                                  $"{Median(pres),16:F3} | {Median(posts),17:F3}");
            }

            // The payoff: does the classification pay when a market maker acts on it? Fixed
            // maker vs adaptive maker, per counterparty, in both regimes: anchored flow
            // (fair mean-reverts) and a random-walk fair (theta 0, informed flow never trades
            // back). The maker acts before the counterparty each tick, so the counterparty
            // faces fresh quotes and the classifier's call reaches the maker one tick late.
            Console.WriteLine();
            Console.WriteLine("Adaptive payoff (median market-maker PnL over seeds; maker quotes before the counterparty acts):");
            Console.WriteLine("  regime    | counterparty | fixed: PnL | adaptive: PnL | adaptive: max pos | adaptive: fills");
            Console.WriteLine("  ----------+--------------+------------+---------------+-------------------+----------------");

            foreach (var (regime, theta) in new[] { ("anchored", 0.05), ("walk", 0.0) })
            foreach (var (label, _, make) in scenarios)
            {
                if (label == "momentum")
                    continue;

                var fixedPnls = new List<double>();
                var adaptivePnls = new List<double>();
                var adaptivePos = new List<double>();
                var adaptiveFills = new List<double>();

                foreach (var seed in seeds)
                {
                    // Fixed-spread maker; the classifier runs but nothing reads it, so the two
                    // runs differ only in the spread policy.
                    var book = new LimitOrderBook(-10_000, 10_000);
                    var flow = new AnchoredFlow(book, takeProbability: 0.0, theta: theta);
                    var host = new StrategyHost(book, flow, seed);
                    var mm = new MarketMaker();
                    host.Register(mm);
                    host.Register(make(flow, seed));
                    host.Register(new CounterpartyClassifier());
                    host.RunTicks(ticks);
                    fixedPnls.Add(host.PnL(mm));

                    // Adaptive maker: the classifier reads the tape at end of tick, the maker
                    // acts on the call next tick.
                    var book2 = new LimitOrderBook(-10_000, 10_000);
                    var flow2 = new AnchoredFlow(book2, takeProbability: 0.0, theta: theta);
                    var host2 = new StrategyHost(book2, flow2, seed);
                    var classifier2 = new CounterpartyClassifier();
                    var adaptive = new AdaptiveMarketMaker(new MarketMaker(), classifier2);
                    host2.Register(adaptive);
                    host2.Register(make(flow2, seed));
                    host2.Register(classifier2);
                    host2.RunTicks(ticks);
                    adaptivePnls.Add(host2.PnL(adaptive));
                    adaptivePos.Add(host2.StateOf(adaptive).MaxAbsPosition);
                    adaptiveFills.Add(host2.StateOf(adaptive).Fills);
                }

                Console.WriteLine($"  {regime,-9} | {label,-12} | {Median(fixedPnls),10:N0} | {Median(adaptivePnls),13:N0} | {Median(adaptivePos),17:N0} | {Median(adaptiveFills),14:N0}");
            }

            var total = scenarios.Length * seeds.Length;
            Console.WriteLine();
            Console.WriteLine($"Accuracy: {totalCorrect}/{total}");

            return totalCorrect == total ? 0 : 1;
        }

        private static double Median(List<double> values)
        {
            values.Sort();
            return values.Count % 2 == 1
                ? values[values.Count / 2]
                : (values[values.Count / 2 - 1] + values[values.Count / 2]) / 2.0;
        }
    }
}
