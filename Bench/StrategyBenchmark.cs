using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using MarketData.Common.Books;
using MarketData.Common.Matching;
using MarketData.Common.Strategies;

namespace MarketData.Bench
{
    /// <summary>
    /// A scenario runner and micro-benchmark for the strategy layer.
    /// </summary>
    /// <remarks>
    /// The headline table is a quote-width sweep: the same market maker at several minimum
    /// half-spreads, each over the same set of seeds. It exists because the naive tight
    /// configuration loses - one tick of spread does not pay for the adverse selection of an
    /// informed taker - and the sweep shows where that flips. Every number is simulated flow from
    /// <see cref="AnchoredFlow"/>, not a market, and the host machine is printed with the table.
    /// </remarks>
    public static class StrategyBenchmark
    {
        public static int Run(string[] args)
        {
            var ticks = args.Length > 0 && int.TryParse(args[0], out var t) ? t : 20_000;
            var seeds = new[] { 7, 17, 42, 99, 123, 2024 };
            var halfSpreads = new[] { 1.0, 2.0, 3.0, 4.0, 6.0, 8.0 };

            Console.WriteLine($"Host: {Environment.OSVersion}; .NET {Environment.Version}; " +
                              $"{Environment.ProcessorCount} logical CPUs");
            Console.WriteLine($"Scenario: Avellaneda-Stoikov market maker vs anchored order flow, " +
                              $"{ticks:N0} ticks per run, seeds [{string.Join(", ", seeds)}]");
            Console.WriteLine();
            Console.WriteLine("Quote-width sweep (median over seeds; simulated flow, not a trading result):");
            Console.WriteLine("  min half-spread |   fills | taker fills | med PnL | med markout +50t | med max |pos|");
            Console.WriteLine("  ----------------+---------+-------------+---------+------------------+---------------");

            foreach (var hs in halfSpreads)
            {
                var fills = new List<double>();
                var takers = new List<double>();
                var pnls = new List<double>();
                var markouts = new List<double>();
                var maxPos = new List<double>();

                foreach (var seed in seeds)
                {
                    var book = new LimitOrderBook(-10_000, 10_000);
                    var host = new StrategyHost(book, new AnchoredFlow(book), seed);
                    var mm = new MarketMaker(minHalfSpread: hs);
                    host.Register(mm);
                    host.RunTicks(ticks);

                    fills.Add(host.StateOf(mm).Fills);
                    takers.Add(host.StateOf(mm).TakerFills);
                    pnls.Add(host.PnL(mm));
                    markouts.Add(host.AverageMarkout(mm, 50));
                    maxPos.Add(host.StateOf(mm).MaxAbsPosition);
                }

                Console.WriteLine($"  {hs,15:F0} | {Median(fills),7:N0} | {Median(takers),11:N0} | {Median(pnls),7:N0} | " +
                                  $"{Median(markouts),16:F3} | {Median(maxPos),13:N0}");
            }

            // Quote-decision latency: the maker's OnTick against a resting book, no engine work.
            var latBook = new LimitOrderBook(-10_000, 10_000);
            var latHost = new StrategyHost(latBook, new AnchoredFlow(latBook), 17);
            var latMm = new MarketMaker();
            latHost.Register(latMm);
            latHost.RunTicks(2_000);

            var events = new List<MarketEvent>();
            var samples = new List<double>();
            var timer = new Stopwatch();

            for (var trial = 0; trial < 2_000; trial++)
            {
                latHost.StepOnce();
                timer.Restart();
                latMm.OnTick(events, latBook, latHost.StateOf(latMm));
                timer.Stop();
                samples.Add(timer.Elapsed.TotalNanoseconds);
            }

            samples.Sort();
            Console.WriteLine();
            Console.WriteLine($"Quote decision (OnTick only): median {samples[samples.Count / 2]:F0} ns, " +
                              $"p90 {samples[(int)(samples.Count * 0.9)]:F0} ns over {samples.Count:N0} trials");

            return 0;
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
