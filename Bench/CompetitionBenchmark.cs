using System;
using System.Collections.Generic;
using MarketData.Common.Books;
using MarketData.Common.Matching;
using MarketData.Common.Strategies;

namespace MarketData.Bench
{
    /// <summary>
    /// The competition sandbox: several strategies on one book against the same anchored flow,
    /// every engine event logged to JSONL, and a comparison table at the end.
    /// </summary>
    /// <remarks>
    /// Usage: `compete [ticks] [logPath]`. The log is the point of the exercise - same seed,
    /// same strategies, same SHA-256. The table is simulated flow, not a trading result.
    /// </remarks>
    public static class CompetitionBenchmark
    {
        public static int Run(string[] args)
        {
            var ticks = args.Length > 0 && int.TryParse(args[0], out var t) ? t : 20_000;
            var logPath = args.Length > 1 ? args[1] : null;
            const int seed = 17;

            var book = new LimitOrderBook(-10_000, 10_000);
            var host = new StrategyHost(book, new AnchoredFlow(book), seed);

            var mm = new MarketMaker();
            var momentum = new MomentumTaker();
            var noise = new NoiseTrader(seed: seed * 31 + 7);

            host.Register(mm);
            host.Register(momentum);
            host.Register(noise);

            var log = logPath is null ? null : new JsonlEventLog(logPath);
            host.Sink = log;

            host.RunTicks(ticks);

            Console.WriteLine($"Host: {Environment.OSVersion}; .NET {Environment.Version}; " +
                              $"{Environment.ProcessorCount} logical CPUs");
            Console.WriteLine($"Competition: {ticks:N0} ticks, seed {seed}, anchored flow " +
                              $"(simulated flow, not a trading result)");
            Console.WriteLine();
            Console.WriteLine("  strategy       |     PnL | fills | taker fills | markout +50t | max |pos|");
            Console.WriteLine("  ---------------+---------+-------+-------------+--------------+-----------");

            foreach (var bot in new IStrategy[] { mm, momentum, noise })
            {
                var state = host.StateOf(bot);
                Console.WriteLine($"  {bot.Name,-14} | {host.PnL(bot),7:N0} | {state.Fills,5:N0} | " +
                                  $"{state.TakerFills,11:N0} | {host.AverageMarkout(bot, 50),12:F3} | " +
                                  $"{state.MaxAbsPosition,9:N0}");
            }

            if (log is not null)
            {
                Console.WriteLine();
                Console.WriteLine($"Event log: {log.Events:N0} events " +
                                  $"({log.CountOf(MarketEventType.Added):N0} added, " +
                                  $"{log.CountOf(MarketEventType.Traded):N0} traded, " +
                                  $"{log.CountOf(MarketEventType.Cancelled):N0} cancelled) -> {logPath}");
                Console.WriteLine($"Log SHA-256: {log.HexHash()}");
                log.Dispose();
            }

            return 0;
        }
    }
}
