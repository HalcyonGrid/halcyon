using System.Numerics;
using JoltPhysicsSharp;

namespace Halcyon.Physics
{
    /// <summary>
    /// A body sleeps only when it is still. Jolt puts a body to sleep that has stayed within 15 mm for half a second, whatever its speed is then, and takes its speed away. A ball that turns round on a slope does
    /// that at its highest point, and would lie there for ever with nothing that holds it. So a body has Jolt's leave to sleep only while it is still, and Jolt's half second counts from when it got it.
    /// </summary>
    public partial class JoltPrim
    {
        /// <summary>The speed, m/s, and the spin, rad/s, under which a body counts as still: over what the contact solver leaves of a body at rest.</summary>
        private const float STILL_SPEED = 0.005f, STILL_SPIN = 0.01f;

        /// <summary>A body that has not got this far, m, in <see cref="GETS_NOWHERE_STEPS"/> steps (4 s) may sleep though it is not still: it trembles, sways or turns where it is.</summary>
        private const float GETS_NOWHERE_DISTANCE = 0.005f;

        private const int GETS_NOWHERE_STEPS = 256;

        /// <summary>What a vehicle asks for (<see cref="SetAllowSleeping"/>).</summary>
        private bool _vehicleMaySleep = true;

        /// <summary>What the body in the world has now.</summary>
        private bool _bodyMaySleep = true;

        private Vector3 _nowhereFrom;
        private int _nowhereSteps;

        /// <summary>
        /// Whether the body may fall asleep when it is still. PhysX's vehicles set a sleep threshold of zero to stay awake; that is this, false.
        /// </summary>
        internal void SetAllowSleeping(bool allow)
        {
            _vehicleMaySleep = allow;
            LetTheBodySleep(allow);
        }

        /// <summary>Lets a body sleep while it is still, or gets nowhere, and not while it moves. Called for a body that is awake, at each step.</summary>
        private void LetTheBodySleepIfItIsStill()
        {
            if (!IsFreeDynamic) return;

            Vector3 at = Bodies.GetPosition(_body);
            if (_nowhereSteps == 0 || (at - _nowhereFrom).LengthSquared() > GETS_NOWHERE_DISTANCE * GETS_NOWHERE_DISTANCE)
            {
                _nowhereFrom = at;
                _nowhereSteps = 0;
            }

            if (_nowhereSteps < GETS_NOWHERE_STEPS) _nowhereSteps++;

            bool still = Bodies.GetLinearVelocity(_body).LengthSquared() < STILL_SPEED * STILL_SPEED && Bodies.GetAngularVelocity(_body).LengthSquared() < STILL_SPIN * STILL_SPIN;
            LetTheBodySleep(_vehicleMaySleep && (still || _nowhereSteps == GETS_NOWHERE_STEPS));
        }

        private void LetTheBodySleep(bool allow)
        {
            if (!_hasBody || allow == _bodyMaySleep) return;

            BodyLockInterface locks = _scene.World.System.BodyLockInterface;
            BodyLockWrite bodyLock;
            locks.LockWrite(_body, out bodyLock);
            try
            {
                if (!bodyLock.Succeeded) return;

                bodyLock.Body.AllowSleeping = allow;   // Jolt starts its half second afresh when it is allowed again
                _bodyMaySleep = allow;
            }
            finally
            {
                locks.UnlockWrite(bodyLock);
            }
        }
    }
}
