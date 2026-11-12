/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using LibreMetaverse;
using MySqlConnector;

namespace OpenSim.Data
{
    /// <summary>
    /// Parameter binding with the leniency the data layer was written against.
    /// </summary>
    /// <remarks>
    /// MySql.Data sent any value it did not recognise as its ToString(). A great deal of this
    /// code passes UUIDs (and now and then some other object) straight in as parameters and
    /// relied on that. MySqlConnector throws NotSupportedException instead. All parameters are
    /// therefore added through AddValue, which applies the old conversion in one place.
    /// </remarks>
    public static class MySqlParameterExtensions
    {
        public static MySqlParameter AddValue(this MySqlParameterCollection parameters, string name, object value)
        {
            return parameters.AddWithValue(name, Normalize(value));
        }

        public static object Normalize(object value)
        {
            if (value == null)
                return DBNull.Value;

            if (value is UUID)
                return value.ToString();

            // Everything the driver handles natively: numbers, strings, booleans, dates and
            // enums are IConvertible; the rest are listed.
            if (value is IConvertible || value is byte[] || value is Guid || value is TimeSpan
                || value is DateTimeOffset || value is DBNull || value is ReadOnlyMemory<byte> || value is Memory<byte>)
            {
                return value;
            }

            return value.ToString();
        }
    }
}
