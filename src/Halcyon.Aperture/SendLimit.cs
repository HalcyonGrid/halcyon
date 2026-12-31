using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.Aperture {
	/// <summary>
	/// The most bytes per second this Aperture process sends to all viewers together ([Server] MaxSendBytesPerSecond, ADR aperture/0001), shared round-robin
	/// between the capabilities that are sending at the moment and, within a capability, given to its oldest reply first. A reply takes its place in the
	/// order once (<see cref="NextOrder"/>), asks for a turn before each piece it writes (<see cref="WaitTurnAsync"/>) and writes what it is granted, at
	/// most <see cref="PIECE_BYTES"/>.
	/// <para>
	/// The capabilities that are waiting take turns in a queue: a capability's turn is worth one piece of bytes, given to its oldest waiting reply (the one
	/// that began first), so a reply waits only for the bytes of the capability's replies that began before it; and a capability with nobody waiting leaves the queue, so whatever it cannot use goes to the others and the whole limit is used whenever
	/// anyone is waiting. A turn is given when the allowance has the bytes for it: the allowance fills with time at the limit and holds at most a piece and
	/// <see cref="SLACK"/> worth, and when it is short one timer is set for the moment it will have them. Nothing polls.
	/// </para>
	/// <para>
	/// A reply that has been given its turn is writing, not waiting, so a viewer that stops reading holds up only itself. A reply whose viewer hangs up
	/// while it waits leaves the queue at once.
	/// </para>
	/// </summary>
	internal sealed class SendLimit {
		/// <summary>The largest piece a reply writes at a time, and what one turn of a capability is worth.</summary>
		public const int PIECE_BYTES = 16 * 1024;

		/// <summary>How far ahead of the limit the allowance may run, as time at the limit: covers a timer that fires late.</summary>
		public static readonly TimeSpan SLACK = TimeSpan.FromMilliseconds(50);

		private sealed class Waiter {
			public CapabilityTurns Capability;
			public LinkedListNode<Waiter> Node;
			public int Wanted;
			public long Order;
			public TaskCompletionSource<int> Granted;
			public CancellationTokenRegistration Registration;
		}

		private sealed class CapabilityTurns {
			public Guid Id;
			public readonly LinkedList<Waiter> Waiting = new LinkedList<Waiter>();
			public LinkedListNode<CapabilityTurns> Node;
			public int TurnLeft;
		}

		private readonly object _lock = new object();
		private readonly TimeProvider _clock;
		private readonly double _bytesPerSecond;
		private readonly double _capacity;
		private readonly Dictionary<Guid, CapabilityTurns> _byId = new Dictionary<Guid, CapabilityTurns>();
		private readonly LinkedList<CapabilityTurns> _queue = new LinkedList<CapabilityTurns>();
		private readonly ITimer _timer;

		private double _allowance;
		private long _lastFill;
		private bool _timerSet;

		private int _waiting;

		private long _order;

		/// <summary>A reply's place in its capability's order, taken once before its first turn: an older reply is sent first.</summary>
		public long NextOrder() => Interlocked.Increment(ref _order);

		/// <summary>How many replies are waiting for a turn.</summary>
		public int Waiting {
			get {
				lock (_lock) {
					return _waiting;
				}
			}
		}

		public SendLimit(long bytesPerSecond, TimeProvider clock) {
			if (bytesPerSecond <= 0) {
				throw new ArgumentOutOfRangeException(nameof(bytesPerSecond), "A send limit needs a positive number of bytes per second; no limit is no SendLimit.");
			}

			_clock = clock ?? throw new ArgumentNullException(nameof(clock));
			_bytesPerSecond = bytesPerSecond;
			_capacity = PIECE_BYTES + bytesPerSecond * SLACK.TotalSeconds;
			_allowance = _capacity;
			_lastFill = _clock.GetTimestamp();
			_timer = _clock.CreateTimer(_ => {
				lock (_lock) {
					_timerSet = false;
					Pump();
				}
			}, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
		}

		/// <summary>
		/// Waits for <paramref name="capability"/>'s turn and returns how many bytes the caller may write now: at least 1 and at most
		/// <paramref name="wanted"/> (which is cut to <see cref="PIECE_BYTES"/>). <paramref name="order"/> is the reply's <see cref="NextOrder"/>.
		/// </summary>
		/// <exception cref="OperationCanceledException">The viewer went away first; the turn goes to the others.</exception>
		public Task<int> WaitTurnAsync(Guid capability, long order, int wanted, CancellationToken cancellationToken) {
			if (wanted <= 0) {
				throw new ArgumentOutOfRangeException(nameof(wanted), "A turn is for at least one byte.");
			}

			cancellationToken.ThrowIfCancellationRequested();

			var waiter = new Waiter {
				Wanted = Math.Min(wanted, PIECE_BYTES),
				Order = order,
				Granted = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously),
			};

			lock (_lock) {
				if (!_byId.TryGetValue(capability, out var turns)) {
					turns = new CapabilityTurns { Id = capability };
					_byId.Add(capability, turns);
				}

				waiter.Capability = turns;
				waiter.Node = InOrder(turns.Waiting, waiter);
				_waiting++;

				if (turns.Node == null) {
					turns.Node = _queue.AddLast(turns);
				}

				// Under the lock, so that a turn given meanwhile reads a whole registration. A token cancelled by now runs Leave here, which takes this
				// lock again on the same thread.
				if (cancellationToken.CanBeCanceled) {
					waiter.Registration = cancellationToken.Register(() => Leave(waiter, cancellationToken));
				}

				Pump();
			}

			return waiter.Granted.Task;
		}

		/// <summary>Puts a waiting reply before every newer one: a reply that comes back for its next piece is usually the oldest, at the front.</summary>
		private static LinkedListNode<Waiter> InOrder(LinkedList<Waiter> waiting, Waiter waiter) {
			for (var node = waiting.First; node != null; node = node.Next) {
				if (node.Value.Order > waiter.Order) {
					return waiting.AddBefore(node, waiter);
				}
			}

			return waiting.AddLast(waiter);
		}

		private void Leave(Waiter waiter, CancellationToken cancellationToken) {
			lock (_lock) {
				if (waiter.Node != null) {
					var turns = waiter.Capability;
					turns.Waiting.Remove(waiter.Node);
					waiter.Node = null;
					_waiting--;

					if (turns.Waiting.Count == 0) {
						Drop(turns);
					}

					Pump();
				}
			}

			waiter.Granted.TrySetCanceled(cancellationToken);
		}

		/// <summary>A capability with nobody waiting leaves the queue; whatever was left of its turn goes to the others.</summary>
		private void Drop(CapabilityTurns turns) {
			if (turns.Node != null) {
				_queue.Remove(turns.Node);
				turns.Node = null;
			}

			turns.TurnLeft = 0;
			_byId.Remove(turns.Id);
		}

		private void Fill() {
			var now = _clock.GetTimestamp();
			var elapsed = _clock.GetElapsedTime(_lastFill, now).TotalSeconds;

			if (elapsed > 0) {
				_allowance = Math.Min(_allowance + elapsed * _bytesPerSecond, _capacity);
				_lastFill = now;
			}
		}

		/// <summary>Gives every turn the allowance has the bytes for, and sets the timer for the next one. Called with the lock held.</summary>
		private void Pump() {
			Fill();

			while (_queue.First != null) {
				var turns = _queue.First.Value;

				if (turns.TurnLeft <= 0) {
					turns.TurnLeft = PIECE_BYTES;
				}

				var waiter = turns.Waiting.First.Value;
				var grant = Math.Min(waiter.Wanted, turns.TurnLeft);

				// Half a byte of slack for the rounding of time to timer ticks.
				if (_allowance + 0.5 < grant) {
					var wait = TimeSpan.FromTicks((long)Math.Ceiling((grant - _allowance) / _bytesPerSecond * TimeSpan.TicksPerSecond));
					_timer.Change(wait, Timeout.InfiniteTimeSpan);
					_timerSet = true;
					return;
				}

				_allowance = Math.Max(0, _allowance - grant);
				turns.TurnLeft -= grant;
				turns.Waiting.Remove(waiter.Node);
				waiter.Node = null;
				_waiting--;
				waiter.Registration.Unregister(); // Not Dispose: that waits for a running callback, which waits for this lock.

				if (turns.Waiting.Count == 0) {
					Drop(turns);
				}
				else if (turns.TurnLeft <= 0) {
					// Its turn is used: to the back of the queue.
					_queue.Remove(turns.Node);
					turns.Node = _queue.AddLast(turns);
				}

				waiter.Granted.TrySetResult(grant);
			}

			if (_timerSet) {
				_timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
				_timerSet = false;
			}
		}
	}
}
