/*
 * Copyright (c) 2015, InWorldz Halcyon Developers
 * All rights reserved.
 * 
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 * 
 *   * Redistributions of source code must retain the above copyright notice, this
 *     list of conditions and the following disclaimer.
 * 
 *   * Redistributions in binary form must reproduce the above copyright notice,
 *     this list of conditions and the following disclaimer in the documentation
 *     and/or other materials provided with the distribution.
 * 
 *   * Neither the name of halcyon nor the names of its
 *     contributors may be used to endorse or promote products derived from
 *     this software without specific prior written permission.
 * 
 * THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
 * AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
 * IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
 * FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
 * DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
 * SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
 * CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
 * OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
 * OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Halcyon.Framework
{
    /// <summary>
    /// Exception thrown when an inventory storage interface can not retrieve
    /// or store an item
    /// </summary>
    public class InventoryStorageException : Exception
    {
        private string _details = String.Empty;

        public string ErrorDetails
        {
            get { return _details; }
        }

        public InventoryStorageException(string message)
            : base(message)
        {
        }

        /// <summary>
        /// True for the three kinds of refusal: a row that is not there (<see cref="InventoryObjectMissingException"/>), an owner
        /// check (<see cref="InventorySecurityException"/>) and a rule (<see cref="InventoryRuleException"/>). Any other
        /// <see cref="InventoryStorageException"/> is a failure: the store did not complete a write or could not be read
        /// (docs/inventory/write-failures.md). A caller that treats a refusal one way and a failure another catches with this.
        /// </summary>
        public static bool IsRefusal(Exception e)
        {
            return e is InventoryObjectMissingException || e is InventorySecurityException || e is InventoryRuleException;
        }

        public InventoryStorageException(string message, Exception innerException)
            : base(message, innerException)
        {
        }

        public InventoryStorageException(string message, string errorDetails)
            : base(message)
        {
            _details = errorDetails;
        }

        public InventoryStorageException(string message, string errorDetails, Exception innerException)
            : base(message, innerException)
        {
            _details = errorDetails;
        }

        public override string Message
        {
            get
            {
                if (String.IsNullOrEmpty(_details))
                {
                    return base.Message;
                }
                else
                {
                    return base.Message + " [" + _details + "]";
                }
            }
        }
    }
}
