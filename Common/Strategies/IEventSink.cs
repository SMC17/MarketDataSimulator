using MarketData.Common.Matching;

namespace MarketData.Common.Strategies
{
    /// <summary>
    /// Receives every engine event with its tick. Implemented by the JSONL competition log;
    /// a sink must be cheap, because it sits on the matching path.
    /// </summary>
    public interface IEventSink
    {
        void Record(long tick, in MarketEvent e);
    }
}
