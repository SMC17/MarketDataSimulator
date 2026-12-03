# Strategy layer: a market maker on the exchange core

The exchange core matches orders and raises events. This layer is the first thing that
trades against it: a strategy interface, a host that runs strategies tick by tick next to
background order flow, and an Avellaneda-Stoikov style market maker as the first bot.

Everything below is simulated flow from a generator, not a market. The PnL numbers say
something about the strategy and the simulator. They are not trading results.

## Pieces

- `IStrategy` (`Common/Strategies/IStrategy.cs`): one method, `OnTick(events, book, state)`,
  returns the quotes it wants resting. State is position, cash, fills, and taker fills.
- `MarketMaker`: reservation price is the mid shifted against inventory,
  `r = mid - q * gamma * sigma2`. Half-spread pays for volatility and adverse selection,
  `max(minHalfSpread, gamma * sigma2 / 2 + ln(1 + gamma/kappa) / gamma)`. Volatility is
  estimated online from mid changes over a rolling window. Quotes are post-only and a hard
  inventory limit turns off the side that would add to the position.
- `StrategyHost`: each tick the flow steps first, then strategies requote (cancel all,
  submit new). Ledgers come only from the engine's own `Traded` events. The host records
  the mid series so every fill gets a markout some ticks later.
- `AnchoredFlow`: background flow around a fair value that mean-reverts to an anchor
  (`fair += theta * (anchor - fair) + shock`). Passive orders rest a few ticks from fair,
  levels are thin enough to get consumed, and takers occasionally lift the best price.
  A quarter of takers are informed and trade with the tick's shock; the rest are noise.
  The engine's own `OrderFlowSimulator` centers orders on the touch, so the mid random-walks
  to the band edge - fine for testing a book, useless for judging a strategy.

## What the benchmark shows

`dotnet run --project Bench -c Release -- strategies` runs the market maker against the
anchored flow, 20,000 ticks per run, six seeds, at several minimum half-spreads. Medians
over the seeds, on one Linux box, .NET 10:

| min half-spread | fills | taker fills | median PnL | median markout +50t | median max position |
| --------------- | ----- | ----------- | ---------- | ------------------- | ------------------- |
| 1 | 980 | 0 | +9,955 | +0.277 | 322 |
| 2 | 164 | 0 | +911 | +0.036 | 157 |
| 3 | 38 | 0 | -4,363 | -2.311 | 118 |
| 4 | 14 | 0 | -10,675 | -10.419 | 111 |
| 6 | 14 | 0 | -7,708 | -6.353 | 102 |
| 8 | 6 | 0 | -4,320 | -8.594 | 96 |

Quote decision (`OnTick` only, no engine work): median 100 ns, p90 100 ns over 2,000 trials.

## Three findings, all from watching it lose first

**Post-only or bleed.** The first version of the market maker lost at every width, even
against pure noise flow. The ledgers showed why: most of its fills were taker fills. The
inventory skew (`q * gamma * sigma2`) was large enough to shove quotes through the opposite
touch, so the bot kept crossing the spread to unwind - paying the spread it exists to earn.
The fix is one rule: never cross. A quote that would take liquidity joins the touch instead.
Taker fills went to zero and the loss shrank by roughly 10x.

**The profitable region is the inside quote.** At a one-tick minimum half-spread the maker
improves the touch, trades ~1,000 times in 20,000 ticks, and earns the spread: fills age
slightly well (markout +0.28 ticks) and PnL is positive across seeds. At two ticks it
barely breaks even.

**Wide quotes only fill when you're wrong.** Past three ticks the maker sits behind the
flow's own resting orders and almost never trades - except right after a shock clears the
book, when its quote is suddenly the touch on the wrong side. Those few fills have markouts
of -2 to -10 ticks and lose steadily. That is adverse selection in its purest form: a wide
quote is only the best price when nobody else wants to be.

## Limits

- Simulated flow with chosen parameters (25% informed takers, shock 1.0 ticks, OU pull
  0.05). Change them and the numbers move. The qualitative findings above held across the
  parameter scans I ran.
- One host, one run of 20,000 ticks per seed. The latency number is this machine only.
- The inventory limit is a wall, not a model of risk.

## Run it

```
dotnet test                                    # 400 tests
dotnet run --project Bench -c Release -- strategies [ticks]
```
