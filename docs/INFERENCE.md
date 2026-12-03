# Counterparty inference

Can a market maker figure out *who* is on the other side of its fills from the order flow
alone, and does knowing that make it money?

The answer, in this simulator: classification works well. The payoff from acting on it
depends entirely on the regime.

## The counterparties

Three bots with distinct, identifiable behavior (details in [COMPETITION.md](COMPETITION.md)
plus one addition):

- **Noise trader** — random marketable orders, no information.
- **Momentum taker** — chases recent print drift: buys after up-drift, sells after down-drift.
- **Informed taker** — knows the fair price that the anchored flow mean-reverts to, and only
  trades when the price is wrong vs. fair. Buys below fair minus an edge, sells above fair plus an edge.

## The classifier

`CounterpartyClassifier` watches strategy-side trades only (strategy order ids start at
1,000,000,000, so background flow trades never pollute the stats). For each trade it records
two things:

- **Pre-trade drift**: the signed drift of mid price *into* the trade (trade price minus
  recent mid, sign-adjusted so "traded with the recent move" is positive).
- **Post-trade drift**: how the mid moved in the *next* few ticks after the trade,
  sign-adjusted the same way.

Then a simple rule after a warmup of 40 trades:

- **Informed** if post-trade drift > 0.4 — the price keeps moving in the trader's favor
  after the fill. That's adverse selection: they knew something.
- **Momentum** if not informed and pre-trade drift > 0.4 — they trade *with* the recent
  move, but the price doesn't keep going their way.
- **Noise** otherwise.

The separation is real: momentum and informed bots both trade with recent drift (both have
high pre-trade drift). Only informed flow keeps paying after the fill, because the move it
predicts hasn't finished yet. Checking post-trade drift first is what splits them.

## Results

`dotnet run --project Bench -- infer [ticks]`. Seeds 7, 17, 42, 99, 123, 2024. All numbers
are simulation-only, on this simulator's flow model.

**Classification, 20,000 ticks per seed: 18/18 correct.**

| Counterparty | pre-trade drift | post-trade drift | call rate |
|---|---|---|---|
| Noise | 0.114 | -0.018 | 6/6 Noise |
| Momentum | 0.604 | 0.099 | 6/6 Momentum |
| Informed | 0.525 | 0.772 | 6/6 Informed |

**Payoff, adaptive maker vs. fixed-width maker, median PnL over the seeds:**

| Regime | Counterparty | Fixed maker | Adaptive maker |
|---|---|---|---|
| Anchored (θ>0) | Noise | -11,582 | -11,889 |
| Anchored (θ>0) | Informed | -17,370 | -22,199 |
| Walk (θ=0) | Noise | -300,556 | -276,620 |
| Walk (θ=0) | Informed | -263,685 | -25,923 |

The adaptive maker widens to width 2 vs. momentum, stands down entirely vs. informed, and
runs width 1 vs. noise.

## What it actually shows

1. **In anchored flow vs. noise, adapting doesn't help.** Fixed and adaptive lose about the
   same. There is no information to dodge; the maker just earns less than it bleeds in these
   settings (see the honest numbers in COMPETITION.md — at these widths the maker is not
   profitable against noise takers in this flow).

2. **In anchored flow vs. an informed bot, standing down makes it *worse*.** Surprising but
   explainable: the flow mean-reverts, so the informed bot trades toward fair and the fixed
   maker's fills recover when price snaps back. The adaptive maker stands down and stops
   earning the spread on the *good* trades too, and ends up behind. Detection is right; the
   response is wrong for this regime.

3. **In a random walk, both makers get destroyed — but standing down pays 10x.** Against an
   informed bot in one-way flow, the fixed maker loses -263,685: every fill is permanently
   adverse, inventory bleeds against the trend. The adaptive maker stops quoting after
   detection and loses -25,923, with max position 106 vs. 593. When flow is one-way, the
   only winning move is not to quote.

4. **The regime decides whether inference pays.** Same classifier, same responses, opposite
   conclusion in anchored vs. walk flow. That's the finding: counterparty inference is only
   worth acting on when prices can actually run away from you. In mean-reverting flow, the
   maker's edge *is* trading against informed flow on the way back to fair.

## Honest limits

- The classifier knows the exact id range of strategy orders. A real tape doesn't label who
  traded; you'd infer counterparties from size/timing/venue patterns, which is much noisier.
- 40 trades of warmup is cheap here because the bots are stereotyped. Real adversaries adapt
  once they detect detection.
- The maker loses money to noise takers outright in the counterparty-first, walk regime —
  no quoting fix, just staleness. Latency is a bigger problem than classification: by the
  time a taker picks your quote, the quote is stale. This simulator gives the maker no speed
  edge, which is realistic for retail and optimistic for nobody.
- All bots are deterministic stereotypes; the 18/18 is a floor on difficulty, not a ceiling
  on classifier quality.
