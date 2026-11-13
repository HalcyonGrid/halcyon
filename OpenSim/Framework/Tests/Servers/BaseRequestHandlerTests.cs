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
using System.Text;
using NUnit.Framework;

namespace OpenSim.Framework.Servers.HttpServer.Tests
{
    [TestFixture]
    public class BaseRequestHandlerTests
    {
        private const string BASE_PATH = "/testpath";

        private class BaseRequestHandlerImpl : BaseRequestHandler
        {
            public BaseRequestHandlerImpl(string httpMethod, string path) : base(httpMethod, path)
            {
            }

            public string ParamOf(string path) { return GetParam(path); }
            public string[] SplitOf(string path) { return SplitParams(path); }
        }

        [Test]
        public void TestConstructor()
        {
            BaseRequestHandlerImpl handler = new BaseRequestHandlerImpl( null, null );
        }

        [Test]
        public void TestGetParams()
        {
            var handler = new BaseRequestHandlerImpl(null, BASE_PATH);

            Assert.AreEqual(String.Empty, handler.ParamOf(null));
            Assert.AreEqual(String.Empty, handler.ParamOf(""));
            Assert.AreEqual(String.Empty, handler.ParamOf("/other/path"));
            Assert.AreEqual(String.Empty, handler.ParamOf(BASE_PATH));
            Assert.AreEqual("/more", handler.ParamOf(BASE_PATH + "/more"));
            Assert.AreEqual("/a/b?c=d", handler.ParamOf(BASE_PATH + "/a/b?c=d"));
        }

        [Test]
        public void TestSplitParams()
        {
            var handler = new BaseRequestHandlerImpl(null, BASE_PATH);

            Assert.AreEqual(0, handler.SplitOf(BASE_PATH).Length);
            Assert.AreEqual(0, handler.SplitOf("/other/path").Length);
            Assert.AreEqual(new[] { "a", "b", "c=d" }, handler.SplitOf(BASE_PATH + "/a/b?c=d"));
            Assert.AreEqual(new[] { "a", "b", "c" }, handler.SplitOf(BASE_PATH + "//a/b&c/"));
        }
    }
}
