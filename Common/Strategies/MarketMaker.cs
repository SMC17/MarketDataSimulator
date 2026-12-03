using System;
using System.Collections.Generic;
using MarketData.Common.Books;
using MarketData.Common.Matching;

namespace MarketData.Common.Strategies
{
    /// <summary>
    /// An Avellaneda-Stoikov style market maker quoting against the live book.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Two numbers drive the quotes. The reservation price is the mid shifted against inventory,
    /// r = mid - q * gamma * sigma2, so a long position moves both quotes down and makes selling
    /// more likely than buying. The half-spread pays for two things: per-tick volatility of the
    /// mid (gamma * sigma2 / 2) and adverse selection through the fill-intensity term
    /// ln(1 + gamma/kappa) / gamma, where kappa is the assumed order-book depth in the intensity
    /// model lambda(d) = A * exp(-kappa * d).
    /// </para>
    /// <para>
    /// Sigma2 is estimated online from the variance of mid changes over a rolling window, so the
    /// quotes widen in fast markets and tighten in quiet ones. Nothing here is calibrated to a
    /// real market; the parameters are chosen so the behavior is visible on the simulated book.
    /// </para>
    /// <para>
    /// Prices are integer ticks. The bid is floored and the ask is ceilinged, so the pair can
    /// never cross, and quotes are clipped into the book's price band. Quotes are post-only:
    /// a strong inventory skew can push a quote through the opposite touch, and a market maker
    /// that lifts or hits pays the spread it exists to earn, so the quote joins the touch
    /// instead. A hard inventory limit simply turns off the side that would add to the position.
    /// </para>
    /// </remarks>
    public sealed class MarketMaker : IStrategy
    {
        public string Name => "as-market-maker";

        private readonly double _gamma;
        private readonly double _kappa;
        private readonly uint _quoteSize;
        private readonly long _inventoryLimit;

        private readonly Queue<double> _midChanges;
        private readonly int _volWindow;
        private double _sum;
        private double _sumSq;
        private bool _haveMid;
        private int _bestBid;
        private int _bestAsk;
        private bool _haveBid;
        private bool _haveAsk;

        public MarketMaker(double gamma = 0.1, double kappa = 1.5, uint quoteSize = 100,
            long inventoryLimit = 500, double minHalfSpread = 1.0, int volWindow = 64)
        {
            if (gamma <= 0) throw new ArgumentOutOfRangeException(nameof(gamma));
            if (kappa <= 0) throw new ArgumentOutOfRangeException(nameof(kappa));
            if (quoteSize == 0) throw new ArgumentOutOfRangeException(nameof(quoteSize));
            if (volWindow < 2) throw new ArgumentOutOfRangeException(nameof(volWindow));

            _gamma = gamma;
            _kappa = kappa;
            _quoteSize = quoteSize;
            _inventoryLimit = inventoryLimit;
            MinHalfSpread = minHalfSpread;
            _volWindow = volWindow;
            _midChanges = new Queue<double>(volWindow);
        }

        /// <summary>Current mid estimate: touch midpoint, or the last seen mid when a side is empty.</summary>
        public double Mid { get; private set; }

        /// <summary>Per-tick variance of the mid over the rolling window.</summary>
        public double Sigma2 { get; private set; }

        /// <summary>
        /// Floor on the half-spread. Mutable so an outer policy (like the counterparty-aware
        /// wrapper) can widen the quotes when the tape looks informed without rebuilding the bot.
        /// </summary>
        public double MinHalfSpread { get; set; }

        public IReadOnlyList<Quote> OnTick(IReadOnlyList<MarketEvent> events, LimitOrderBook book,
            StrategyState state)
        {
            UpdateMid(book);

            var sigma2 = Sigma2;
            var reservation = Mid - state.Position * _gamma * sigma2;
            var halfSpread = Math.Max(MinHalfSpread,
                _gamma * sigma2 / 2.0 + Math.Log(1.0 + _gamma / _kappa) / _gamma);

            var bid = (int)Math.Floor(reservation - halfSpread);
            var ask = (int)Math.Ceiling(reservation + halfSpread);

            bid = Math.Clamp(bid, book.MinPrice, book.MaxPrice);
            ask = Math.Clamp(ask, book.MinPrice, book.MaxPrice);

            // Post-only: never cross the opposite touch. A strong inventory skew can push a
            // quote through the book, and a market maker that lifts or hits pays the spread it
            // exists to earn. When the skew says "get out", the quote joins the touch instead.
            if (_haveAsk)
                bid = Math.Min(bid, _bestAsk - 1);
            if (_haveBid)
                ask = Math.Max(ask, _bestBid + 1);

            // Rounding against each other can collapse the pair onto one tick; never let it.
            if (ask <= bid)
                ask = bid + 1 <= book.MaxPrice ? bid + 1 : book.MaxPrice;

            var quotes = new List<Quote>(2);

            if (state.Position < _inventoryLimit)
                quotes.Add(new Quote(Side.Bid, bid, _quoteSize));

            if (state.Position > -_inventoryLimit)
                quotes.Add(new Quote(Side.Ask, ask, _quoteSize));

            return quotes;
        }

        private void UpdateMid(LimitOrderBook book)
        {
            var haveBid = book.TryGetBest(Side.Bid, out var bid, out _);
            var haveAsk = book.TryGetBest(Side.Ask, out var ask, out _);

            _haveBid = haveBid;
            _haveAsk = haveAsk;
            if (haveBid) _bestBid = bid;
            if (haveAsk) _bestAsk = ask;

            double mid;
            if (haveBid && haveAsk)
                mid = (bid + ask) / 2.0;
            else if (haveBid)
                mid = bid;
            else if (haveAsk)
                mid = ask;
            else if (_haveMid)
                mid = Mid;
            else
                mid = 0;

            if (_haveMid)
            {
                var change = mid - Mid;
                _midChanges.Enqueue(change);
                _sum += change;
                _sumSq += change * change;

                if (_midChanges.Count > _volWindow)
                {
                    var oldest = _midChanges.Dequeue();
                    _sum -= oldest;
                    _sumSq -= oldest * oldest;
                }

                var n = _midChanges.Count;
                var mean = _sum / n;
                Sigma2 = Math.Max(0, _sumSq / n - mean * mean);
            }

            Mid = mid;
            _haveMid = true;
        }
    }
}
