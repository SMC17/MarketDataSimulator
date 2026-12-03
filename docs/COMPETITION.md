# Competition sandbox: several bots, one book, one log

The sandbox runs any set of strategies against each other on one matching engine with the
same anchored flow, logs every engine event to JSONL with a SHA-256 fingerprint, and prints
a comparison table. Strategies plug in through the same `IStrategy` interface as the market
maker - write the class, register it, run.

Everything here is simulated flow from `AnchoredFlow`, not a market. PnL numbers are about
the bots and the simulator, not trading results.

## The bots

- `as-market-maker`: quotes both sides, post-only, earns the spread. From the strategy layer.
- `momentum-taker`: crosses the spread when recent prints drift from their window average.
  Pays the spread and buys after up-moves, just in time for the pull back.
- `noise-trader`: random side, random size, fixed probability per tick. The control group:
  it has no signal, so its expected PnL is the negative of the spread it pays.

## What a run shows

`dotnet run --project Bench -c Release -- compete 20000 log.jsonl` - 20,000 ticks, seed 17:

| strategy | PnL | fills | taker fills | markout +50t | max position |
| -------- | --- | ----- | ----------- | ------------ | ------------ |
| as-market-maker | +36,059 | 1,627 | 0 | +0.372 | 449 |
| momentum-taker | -57,457 | 1,088 | 1,088 | -1.370 | 300 |
| noise-trader | -19,446 | 530 | 530 | -1.029 | 499 |

The table reads exactly as it should. The market maker earns what the takers pay: its fills
age well (+0.37 ticks) and it never crosses the spread. The momentum taker loses the most -
in mean-reverting flow, buying after up-moves is a donation, and its markout (-1.37) shows
every fill aging badly. The noise trader loses roughly the spread it pays, no more.

## The log

Every engine event - adds, cancels, trades - lands in the JSONL log with its tick, and the
run prints the SHA-256 over the exact bytes. Same seed, same bots, same hash; a changed hash
means the run changed. Two tests pin that down (`Same_seed_same_log_hash`,
`Different_seed_different_log_hash`). Same discipline as the jevy event log.

## A bug worth mentioning

The first momentum bot never traded at all: its cooldown counter started at `int.MaxValue`
and a plain `++` overflowed to `int.MinValue`, so the "wait between trades" gate never
opened. The comparison table made it obvious - a bot with zero fills is a bug, not a
strategy. Fixed with a saturating increment.

## Run it

```
dotnet test                                                     # 405 tests
dotnet run --project Bench -c Release -- compete [ticks] [logPath]
```
