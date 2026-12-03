using System;
using System.Collections.Generic;
using MarketData.Common.Matching;

namespace MarketData.Common.Strategies
{
    /// <summary>
    /// Anything that produces background order flow for the host to run strategies against.
    /// </summary>
    public interface IFlowSource
    {
        /// <summary>Performs one flow action and appends whatever the engine did to <paramref name="events"/>.</summary>
        void Step(Random random, ICollection<MarketEvent> events);
    }

    /// <summary>Adapts the engine's order-flow simulator to <see cref="IFlowSource"/>.</summary>
    public sealed class OrderFlowSimulatorSource : IFlowSource
    {
        private readonly OrderFlowSimulator _simulator;

        public OrderFlowSimulatorSource(OrderFlowSimulator simulator)
        {
            _simulator = simulator ?? throw new ArgumentNullException(nameof(simulator));
        }

        public void Step(Random random, ICollection<MarketEvent> events) => _simulator.Step(random, events);
    }
}
