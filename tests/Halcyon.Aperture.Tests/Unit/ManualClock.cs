using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Halcyon.Aperture.Tests.Unit {
	/// <summary>A clock that only moves when a test moves it, including the timers behind Task.Delay.</summary>
	internal sealed class ManualClock : TimeProvider {
		private readonly object _lock = new object();
		private readonly List<ManualTimer> _timers = new List<ManualTimer>();
		private long _ticks;

		public override long TimestampFrequency => TimeSpan.TicksPerSecond;

		public override long GetTimestamp() {
			lock (_lock) {
				return _ticks;
			}
		}

		public TimeSpan Elapsed => TimeSpan.FromTicks(GetTimestamp());

		/// <summary>How many delays are waiting for the clock to move.</summary>
		public int PendingTimers {
			get {
				lock (_lock) {
					return _timers.Count;
				}
			}
		}

		public override ITimer CreateTimer(TimerCallback callback, object state, TimeSpan dueTime, TimeSpan period) {
			var timer = new ManualTimer(this, callback, state);
			timer.Change(dueTime, period);
			return timer;
		}

		/// <summary>Moves the clock to the moment the first waiting timer is due, and fires it; does nothing if none is waiting.</summary>
		public void AdvanceToNextTimer() {
			long due;

			lock (_lock) {
				if (_timers.Count == 0) {
					return;
				}

				due = Math.Max(_timers.Min(timer => timer.DueTicks), _ticks);
			}

			Advance(TimeSpan.FromTicks(due - GetTimestamp()));
		}

		public void Advance(TimeSpan span) {
			List<ManualTimer> due;

			lock (_lock) {
				_ticks += span.Ticks;
				due = _timers.Where(timer => timer.DueTicks <= _ticks).ToList();
				foreach (var timer in due) {
					_timers.Remove(timer);
				}
			}

			foreach (var timer in due) {
				timer.Fire();
			}
		}

		private sealed class ManualTimer : ITimer {
			private readonly ManualClock _clock;
			private readonly TimerCallback _callback;
			private readonly object _state;

			public long DueTicks { get; private set; }

			public ManualTimer(ManualClock clock, TimerCallback callback, object state) {
				_clock = clock;
				_callback = callback;
				_state = state;
			}

			public bool Change(TimeSpan dueTime, TimeSpan period) { // One-shot only: all Task.Delay needs.
				lock (_clock._lock) {
					_clock._timers.Remove(this);

					if (dueTime == Timeout.InfiniteTimeSpan) {
						return true;
					}

					DueTicks = _clock._ticks + dueTime.Ticks;
					_clock._timers.Add(this);
				}

				return true;
			}

			public void Fire() => _callback(_state);

			public void Dispose() {
				lock (_clock._lock) {
					_clock._timers.Remove(this);
				}
			}

			public System.Threading.Tasks.ValueTask DisposeAsync() {
				Dispose();
				return default;
			}
		}
	}
}
