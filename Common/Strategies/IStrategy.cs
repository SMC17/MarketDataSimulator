using System.Collections.Generic;
using MarketData.Common.Books;
using MarketData.Common.Matching;

namespace MarketData.Common.Strategies
{
    /// <summary>
    /// One order a strategy wants on the book after a tick. Resting quotes use the default
    /// GoodTilCancel; a taking strategy passes ImmediateOrCancel with a limit through the book.
    /// </summary>
    public readonly record struct Quote(Side Side, int Price, uint Quantity,
        TimeInForce Tif = TimeInForce.GoodTilCancel);

    /// <summary>
    /// A trading strategy that acts once per tick against the real matching engine.
    /// </summary>
    /// <remarks>
    /// The contract is deliberately small: the strategy sees the engine's own event stream and
    /// the live book, and answers with the set of orders it wants resting. The host owns all
    /// order ids, performs the cancels and submits, and keeps the strategy's ledger. A strategy
    /// therefore cannot cheat - it trades through the same <see cref="LimitOrderBook.Submit"/>
    /// path and the same price-time priority as the background flow.
    /// </remarks>
    public interface IStrategy
    {
        string Name { get; }

        /// <summary>
        /// Called once per tick with the events the engine just produced and the current book.
        /// Returns the orders the strategy wants resting after this tick.
        /// </summary>
        IReadOnlyList<Quote> OnTick(IReadOnlyList<MarketEvent> events, LimitOrderBook book,
            StrategyState state);
    }

    /// <summary>
    /// A strategy's own trading record, maintained by the host from the engine's events -
    /// never by the strategy itself. The setters are public only so tests can place a strategy
    /// into a position directly; in a run, the host is the only writer.
    /// </summary>
    public sealed class StrategyState
    {
        /// <summary>Net position in contracts: positive is long.</summary>
        public long Position { get; set; }

        /// <summary>Signed cash flow. A buy reduces it, a sell increases it.</summary>
        public long Cash { get; set; }

        /// <summary>Number of fills (each Traded event touching one of the strategy's orders).</summary>
        public long Fills { get; set; }

        /// <summary>Largest absolute position held at any tick boundary.</summary>
        public long MaxAbsPosition { get; set; }

        /// <summary>
        /// Fills where the strategy's order was the aggressor, not resting. A market maker that
        /// scores taker fills is crossing the spread it is supposed to earn, so the count should
        /// stay at or near zero.
        /// </summary>
        public long TakerFills { get; set; }
    }
}
