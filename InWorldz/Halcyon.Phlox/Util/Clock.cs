using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Halcyon.Phlox.Util
{
    public class Clock
    {

        public static UInt64 GetLongTickCount()
        {
            return (UInt64)Environment.TickCount64;
        }

        public static DateTime TickCountToDateTime(UInt64 tickCount, UInt64 currentTickCount)
        {
            //tick count should never be zero. if it is it's just uninitialized
            if (tickCount == 0)
            {
                return DateTime.Now;
            }

            try
            {
                Int64 diff = (Int64)tickCount - (Int64)currentTickCount;
                return DateTime.Now.AddMilliseconds((double)diff);
            }
            catch (ArgumentOutOfRangeException e)
            {

                throw new ArgumentOutOfRangeException(
                    String.Format("{0}: tickCount: {1}, currentTickCount: {2}", e.Message, tickCount, currentTickCount),
                    e);
            }
        }
    }
}
