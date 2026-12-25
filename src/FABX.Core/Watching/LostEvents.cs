using System;

namespace Fabx.Core.Watching
{
    /// <summary>
    /// What to say about the notices of opened files that Windows dropped because nobody could read them in time. The count of a session only
    /// grows: this gives what has not been told yet, once an hour at most, so that a PC that is always busy does not fill the history.
    /// </summary>
    internal sealed class LostEvents
    {
        internal static readonly TimeSpan Interval = TimeSpan.FromHours(1);

        private int _seen;
        private long _untold;
        private DateTime _toldUtc = DateTime.MinValue;

        /// <param name="total">The count of the session now. A lower one than before is another session's: it started again at 0.</param>
        /// <returns>How many to tell now; 0: nothing to say.</returns>
        public long Take(int total, DateTime nowUtc)
        {
            _untold += total >= _seen ? total - _seen : total;
            _seen = total;
            if (_untold == 0) return 0;
            if (nowUtc >= _toldUtc && nowUtc - _toldUtc < Interval) return 0;   // a clock that went back does not silence it
            var told = _untold;
            (_untold, _toldUtc) = (0, nowUtc);
            return told;
        }
    }
}
