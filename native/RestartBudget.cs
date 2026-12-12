using System;
using System.Collections.Generic;

namespace DshWebDesk
{
    internal sealed class RestartBudget
    {
        private readonly Queue<DateTime> _attempts = new Queue<DateTime>();
        private static readonly int[] Delays = { 2, 5, 15 };

        public int NextDelay(DateTime now)
        {
            while (_attempts.Count > 0 && now - _attempts.Peek() >= TimeSpan.FromMinutes(5))
                _attempts.Dequeue();
            if (_attempts.Count >= Delays.Length) return 0;
            var delay = Delays[_attempts.Count];
            _attempts.Enqueue(now);
            return delay;
        }

        public void Reset() { _attempts.Clear(); }
    }
}
