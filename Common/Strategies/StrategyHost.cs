using System;
using System.Collections.Generic;
using MarketData.Common.Books;
using MarketData.Common.Matching;

namespace MarketData.Common.Strategies
{
    /// <summary>
    /// Runs registered strategies against the matching engine alongside background order flow.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Each tick has three phases, always in the same order: the background flow takes one step,
    /// every strategy answers with the quotes it wants resting, and the host performs the cancels
    /// and submits through the engine. Because strategies requote rather than amend in place,
    /// every strategy order on the book is cancelled and replaced each tick - simple, and honest
    /// about its message cost.
    /// </para>
    /// <para>
    /// Ledgers come from the engine's own events, not from anything a strategy reports. A fill is
    /// any Traded event whose resting or aggressor id belongs to the strategy; cash and position
    /// follow from the fill side and price. The host also records a mid series so markouts can be
    /// computed against the book a fixed horizon after each fill.
    /// </para>
    /// <para>
    /// Deterministic for a fixed seed: the flow generator, the tick order and the id sequence are
    /// all driven by one <see cref="Random"/>.
    /// </para>
    /// </remarks>
    public sealed class StrategyHost
    {
        private readonly LimitOrderBook _book;
        private readonly IFlowSource _flow;
        private readonly Random _random;
        private readonly List<IStrategy> _strategies = new();
        private readonly List<StrategyState> _states = new();
        private readonly List<HashSet<ulong>> _resting = new();
        private readonly Dictionary<ulong, int> _owner = new();
        private readonly List<double> _midSeries = new();
        private readonly List<FillRecord> _fills = new();
        private readonly List<MarketEvent> _events = new(64);
        private ulong _nextId = 1_000_000_000;
        private long _tick = -1;

        public StrategyHost(LimitOrderBook book, IFlowSource flow = null, int seed = 17)
        {
            _book = book ?? throw new ArgumentNullException(nameof(book));
            _flow = flow;
            _random = new Random(seed);
        }

        public LimitOrderBook Book => _book;

        public long Tick => _tick;

        public IReadOnlyList<FillRecord> Fills => _fills;

        /// <summary>
        /// Optional sink that sees every engine event with its tick, flow and strategy events
        /// alike. The competition sandbox uses it for the deterministic JSONL log; strategies
        /// never see it.
        /// </summary>
        public IEventSink Sink { get; set; }

        public void Register(IStrategy strategy)
        {
            _strategies.Add(strategy);
            _states.Add(new StrategyState());
            _resting.Add(new HashSet<ulong>());
        }

        public StrategyState StateOf(IStrategy strategy) => _states[_strategies.IndexOf(strategy)];

        public void RunTicks(int ticks)
        {
            for (var i = 0; i < ticks; i++)
                StepOnce();
        }

        public void StepOnce()
        {
            _tick++;
            _events.Clear();

            if (_flow is not null)
                _flow.Step(_random, _events);

            // Strategies see the tick's flow events and, acting in registration order, the events
            // of every strategy that acted before them - the same information a fast participant
            // would have after the fact.
            var visible = new List<MarketEvent>(_events);
            AccountEvents();

            for (var s = 0; s < _strategies.Count; s++)
            {
                // Requote: cancel everything the strategy still has resting, then post the new set.
                foreach (var id in _resting[s])
                {
                    _book.Cancel(id, _events);
                    _owner.Remove(id);
                }

                _resting[s].Clear();

                var desired = _strategies[s].OnTick(visible, _book, _states[s]);

                if (desired is not null)
                {
                    foreach (var quote in desired)
                    {
                        if (quote.Quantity == 0)
                            continue;

                        var id = _nextId++;
                        var result = _book.Submit(id, quote.Side, OrderType.Limit,
                            quote.Tif, quote.Price, quote.Quantity, _events);

                        if (result.Rejected)
                            continue;

                        _owner[id] = s;

                        if (result.RestingQuantity > 0)
                            _resting[s].Add(id);
                    }
                }

                visible.AddRange(_events);
                AccountEvents();
            }

            _midSeries.Add(CurrentMid());

            for (var s = 0; s < _states.Count; s++)
            {
                var abs = Math.Abs(_states[s].Position);
                if (abs > _states[s].MaxAbsPosition)
                    _states[s].MaxAbsPosition = abs;
            }
        }

        /// <summary>Folds every new engine event into the ledgers, then clears the pending list.</summary>
        private void AccountEvents()
        {
            foreach (var e in _events)
            {
                Sink?.Record(_tick, e);

                if (e.Type != MarketEventType.Traded)
                    continue;

                if (_owner.TryGetValue(e.OrderId, out var passive))
                    ApplyFill(passive, e.OrderId, e.Side, e.Price, e.Quantity);

                if (_owner.TryGetValue(e.CounterpartyOrderId, out var aggressive))
                {
                    var aggressorSide = e.Side == Side.Bid ? Side.Ask : Side.Bid;
                    ApplyFill(aggressive, e.CounterpartyOrderId, aggressorSide, e.Price, e.Quantity);
                    _states[aggressive].TakerFills++;
                }
            }

            // Flow events are consumed once; strategy phases append their own events afterwards.
            _events.Clear();
        }

        private void ApplyFill(int s, ulong orderId, Side side, int price, uint quantity)
        {
            var state = _states[s];

            if (side == Side.Bid)
            {
                state.Cash -= (long)price * quantity;
                state.Position += quantity;
            }
            else
            {
                state.Cash += (long)price * quantity;
                state.Position -= quantity;
            }

            state.Fills++;
            _fills.Add(new FillRecord(_tick, s, orderId, side, price, quantity));
        }

        public double CurrentMid()
        {
            var haveBid = _book.TryGetBest(Side.Bid, out var bid, out _);
            var haveAsk = _book.TryGetBest(Side.Ask, out var ask, out _);

            if (haveBid && haveAsk)
                return (bid + ask) / 2.0;

            if (_midSeries.Count > 0)
                return _midSeries[_midSeries.Count - 1];

            return haveBid ? bid : haveAsk ? ask : 0;
        }

        /// <summary>Mark-to-market PnL of a strategy at the current mid.</summary>
        public double PnL(IStrategy strategy)
        {
            var state = StateOf(strategy);
            return state.Cash + state.Position * CurrentMid();
        }

        /// <summary>
        /// Average signed markout of a strategy's fills: mid <paramref name="horizon"/> ticks after
        /// the fill minus the fill price, signed so a positive number means the fill aged well.
        /// </summary>
        public double AverageMarkout(IStrategy strategy, int horizon)
        {
            var index = _strategies.IndexOf(strategy);
            var sum = 0.0;
            var count = 0;

            foreach (var fill in _fills)
            {
                if (fill.StrategyIndex != index || fill.Tick + horizon >= _midSeries.Count)
                    continue;

                var later = _midSeries[(int)fill.Tick + horizon];
                sum += fill.Side == Side.Bid ? later - fill.Price : fill.Price - later;
                count++;
            }

            return count == 0 ? 0 : sum / count;
        }
    }

    /// <summary>One fill as recorded by the host from the engine's Traded events.</summary>
    public readonly record struct FillRecord(long Tick, int StrategyIndex, ulong OrderId, Side Side,
        int Price, uint Quantity);
}
