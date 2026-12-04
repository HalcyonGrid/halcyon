using System.Diagnostics;
using NUnit.Framework;
using static Halcyon.Whip.Client.Tests.ScriptedWhipPeer;

namespace Halcyon.Whip.Client.Tests;

/// <summary>
/// RemoteServer against a scripted server. The protocol has no request numbers, so the client pairs each answer with the
/// request at the head of its queue; these tests pin that an answer is only ever accepted for the request it answers (by code and
/// by asset ID), that a connection which may still carry an answer is never used again, and that the receive thread survives
/// whatever the server sends.
/// </summary>
[TestFixture]
[NonParallelizable]
public class TestRemoteServer
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    private ScriptedWhipPeer _peer = null!;
    private RemoteServer _client = null!;

    [SetUp]
    public void BeforeEveryTest()
    {
        _peer = new ScriptedWhipPeer();
        _client = new RemoteServer("127.0.0.1", (ushort)_peer.Port, Password)
        {
            ResponseTimeout = TimeSpan.FromMilliseconds(500),
            ReconnectDelay = TimeSpan.FromMilliseconds(100),
        };
        _client.Start();
    }

    [TearDown]
    public void AfterEveryTest()
    {
        try { _client.Stop(); } catch { /* it may have been stopped by the test */ }
        _peer.Dispose();
    }

    /// <summary>Runs a client call on its own thread, failing the test if it does not return (an unanswered request must not hang).</summary>
    private static (T? Value, Exception? Error) Outcome<T>(Func<T> call)
    {
        var task = Task.Run(() =>
        {
            try { return ((T?)call(), (Exception?)null); }
            catch (Exception e) { return (default(T), e); }
        });
        if (!task.Wait(Patience)) Assert.Fail("The client call did not return: a request was left waiting.");
        return task.Result;
    }

    private static Exception? Failure(Action call) => Outcome<object?>(() => { call(); return null; }).Error;

    /// <summary>Repeats a call that may meet the client while it is reconnecting, until it succeeds.</summary>
    private static T Eventually<T>(Func<T> call)
    {
        var until = DateTime.UtcNow + Patience;
        while (true)
        {
            var (value, error) = Outcome(call);
            if (error == null) return value!;
            Assert.That(DateTime.UtcNow, Is.LessThan(until), "The client never recovered: " + error);
            Thread.Sleep(50);
        }
    }

    private string Store(string name, byte fill = 1)
    {
        var id = NewId();
        _peer.Stored[id] = Body(NewAsset(id, name, fill));
        return id;
    }

    // ---- ordinary behavior ----------------------------------------------------------------------------------------------

    [Test]
    public void GetAsset_ReturnsTheStoredAsset()
    {
        var id = Store("alpha", 7);
        var asset = _client.GetAsset(id);
        Assert.That(asset.Uuid, Is.EqualTo(id));
        Assert.That(asset.Name, Is.EqualTo("alpha"));
        Assert.That(asset.Data, Is.All.EqualTo((byte)7));
    }

    [Test]
    public void GetAsset_OfAMissingAsset_ThrowsNotFound()
    {
        Assert.That(Failure(() => _client.GetAsset(NewId())), Is.InstanceOf<AssetNotFoundError>());
    }

    [Test]
    public void PutAsset_StoresTheAsset()
    {
        var id = NewId();
        _client.PutAsset(NewAsset(id, "beta", 3));
        Assert.That(_peer.Stored.ContainsKey(id));
    }

    [Test]
    public void PutAsset_RefusedByTheServer_ThrowsWithTheServersText()
    {
        _peer.Script = request => Task.FromResult<Answer?>(Answer.Text(RcError, request.Id, "Unable to store asset, asset already exists"));
        var error = Failure(() => _client.PutAsset(NewAsset(NewId(), "gamma", 1)));
        Assert.That(error, Is.InstanceOf<AssetServerError>());
        Assert.That(error!.Message, Does.EndWith("asset already exists"));
    }

    [Test]
    public void GetServerStatus_ReturnsTheText()
    {
        Assert.That(_client.GetServerStatus(), Does.Contain("WHIP Server Status"));
    }

    [Test]
    public void TwoCallersForOneAsset_SendOneRequest_AndBothGetTheAsset()
    {
        var id = Store("shared");
        _peer.Script = async request =>
        {
            await Task.Delay(250);
            return null;
        };
        var first = Task.Run(() => _client.GetAsset(id));
        _peer.WaitForRequestAsync(r => r.Id == id, Patience).Wait();
        var second = Task.Run(() => _client.GetAsset(id));
        Assert.That(Task.WaitAll([first, second], Patience));
        Assert.That(first.Result.Uuid, Is.EqualTo(id));
        Assert.That(second.Result.Uuid, Is.EqualTo(id));
        Assert.That(_peer.Requests.Count(r => r.Type == Get && r.Id == id), Is.EqualTo(1));
    }

    [Test]
    public void AnswersArrivingInPieces_AreNotCutOffByTheResponseTimeoutWhileBytesFlow()
    {
        var id = NewId();
        var big = new Asset(id, 0, false, false, 1, "big", "", new byte[20000]);
        _peer.Script = request =>
        {
            // 6 pieces, 150 ms apart: 900 ms in all, longer than the 500 ms timeout, with no gap near it.
            _ = _peer.SendInPiecesAsync(request.Connection, Answer.Of(RcFound, request.Id, Body(big)), 6, TimeSpan.FromMilliseconds(150));
            return Task.FromResult<Answer?>(Answer.None);
        };
        Assert.That(_client.GetAsset(id).Data, Has.Length.EqualTo(20000));
    }

    // ---- a request gets its whole timeout, and a timeout is not a pause -------------------------------------------------------

    [Test]
    public void ARequestMadeOnAnIdleConnection_IsGivenItsFullTimeout()
    {
        var id = Store("slowish");
        _peer.Script = async request =>
        {
            await Task.Delay(400);
            return null;
        };
        _client.ResponseTimeout = TimeSpan.FromMilliseconds(600);
        Thread.Sleep(400); // The connection has been idle for most of one timeout when the request goes out.
        Assert.That(_client.GetAsset(id).Uuid, Is.EqualTo(id), "The answer came 400 ms after the request, inside its 600 ms.");
    }

    [Test]
    public void AnIdleConnection_IsKeptAcrossSeveralTimeouts()
    {
        var id = Store("idle");
        Thread.Sleep(1500); // Three of the 500 ms timeouts, with nothing asked.
        Assert.That(_client.GetAsset(id).Uuid, Is.EqualTo(id));
        Assert.That(_peer.ConnectionsAccepted, Is.EqualTo(1), "Nothing was lost, so nothing is reconnected.");
    }

    [Test]
    public void AnUnansweredRequest_FailsAtItsTimeout_AndTheConnectionIsNotUsedAgain()
    {
        var id = Store("quiet");
        _peer.Script = request => Task.FromResult<Answer?>(request.Id == id && _peer.Requests.Count(r => r.Id == id) == 1 ? Answer.None : null);
        var stopwatch = Stopwatch.StartNew();
        Assert.That(Failure(() => _client.GetAsset(id)), Is.InstanceOf<AssetServerError>());
        Assert.That(stopwatch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(5)));
        Assert.That(Eventually(() => _client.GetAsset(id)).Uuid, Is.EqualTo(id), "The next request is served.");
        Assert.That(_peer.ConnectionsAccepted, Is.EqualTo(2), "The answer to the first may still come, so its connection was closed.");
    }

    // ---- a late answer is never the answer to the next request ----------------------------------------------------------------

    [Test]
    public void ALateRcOkForPutA_IsNotTakenAsTheAnswerToPutB()
    {
        var a = NewAsset(NewId(), "A", 1);
        var b = NewAsset(NewId(), "B", 2);
        _peer.Script = async request =>
        {
            if (request.Id == a.Uuid)
            {
                await _peer.WaitForRequestAsync(r => r.Id == b.Uuid, Patience); // A's answer is let go once B has been sent
                return Answer.Of(RcOk, a.Uuid);
            }
            return Answer.None; // the server never answers B
        };
        Assert.That(Failure(() => _client.PutAsset(a)), Is.InstanceOf<AssetServerError>(), "A fails at the timeout.");
        var failureOfB = Failure(() => _client.PutAsset(b));
        Assert.That(failureOfB, Is.InstanceOf<AssetServerError>(), "B is not acknowledged by A's RC_OK.");
        Assert.That(failureOfB!.Message, Does.Contain("did not answer"), "B was sent, and failed because the server never answered it.");
        Assert.That(_peer.Requests.Any(r => r.Id == b.Uuid), "B reached the server.");
    }

    [Test]
    public void ALateRcFoundForGetX_IsNotReturnedAsTheAnswerToGetY()
    {
        var x = Store("X", 1);
        var y = NewId();
        _peer.Script = async request =>
        {
            if (request.Id == x)
            {
                await _peer.WaitForRequestAsync(r => r.Id == y, Patience);
                return Answer.Of(RcFound, x, _peer.Stored[x]);
            }
            return Answer.None;
        };
        Assert.That(Failure(() => _client.GetAsset(x)), Is.InstanceOf<AssetServerError>());
        var (asset, error) = Outcome(() => _client.GetAsset(y));
        Assert.That(asset?.Uuid, Is.Not.EqualTo(x), "GET Y must not return asset X.");
        Assert.That(error?.Message, Does.Contain("did not answer"), "Y was sent, and failed because the server never answered it.");
    }

    [Test]
    public void ALateAnswerDoesNotShiftThePairing_SoAGetsRcFoundNeverAcknowledgesAPut()
    {
        var x = Store("X", 1);
        var y = Store("Y", 2);
        var p = NewAsset(NewId(), "P", 3);
        _peer.Script = async request =>
        {
            if (request.Id == x)
            {
                await _peer.WaitForRequestAsync(r => r.Id == p.Uuid, Patience);
                return Answer.Of(RcFound, x, _peer.Stored[x]);
            }
            return request.Id == y ? null : Answer.None; // Y is answered; P never is
        };
        Assert.That(Failure(() => _client.GetAsset(x)), Is.InstanceOf<AssetServerError>());
        var gotY = new TaskCompletionSource<Asset?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _client.GetAssetAsync(y, (asset, error) => gotY.TrySetResult(asset));
        _peer.WaitForRequestAsync(r => r.Id == y, Patience).Wait();
        Assert.That(Failure(() => _client.PutAsset(p)), Is.InstanceOf<AssetServerError>(), "P was never answered.");
        Assert.That(gotY.Task.Wait(Patience));
        Assert.That(gotY.Task.Result?.Uuid, Is.EqualTo(y));
    }

    // ---- an answer is checked against its request -----------------------------------------------------------------------------

    [Test]
    public void AnAnswerUnderAnotherAssetsId_IsAnErrorAndNotThatAssetsBytes()
    {
        var x = Store("X", 1);
        var y = NewId();
        _peer.Script = request => Task.FromResult<Answer?>(Answer.Of(RcFound, x, _peer.Stored[x]));
        var (asset, error) = Outcome(() => _client.GetAsset(y));
        Assert.That(error, Is.InstanceOf<AssetServerError>());
        Assert.That(asset, Is.Null);
    }

    [Test]
    public void AFoundBodyOfAnotherAsset_IsAnError()
    {
        var x = Store("X", 1);
        var y = Store("Y", 2);
        _peer.Script = request => Task.FromResult<Answer?>(Answer.Of(RcFound, x, _peer.Stored[y]));
        var (asset, error) = Outcome(() => _client.GetAsset(x));
        Assert.That(error, Is.InstanceOf<AssetServerError>());
        Assert.That(asset, Is.Null);
    }

    [Test]
    public void APutAnsweredLikeAGet_IsNotAcknowledged()
    {
        var p = NewAsset(NewId(), "P", 1);
        _peer.Script = request => Task.FromResult<Answer?>(Answer.Of(RcFound, request.Id, Body(p)));
        Assert.That(Failure(() => _client.PutAsset(p)), Is.InstanceOf<AssetServerError>());
    }

    [Test]
    public void AGetAnsweredLikeAPut_IsAnError()
    {
        var id = Store("X");
        _peer.Script = request => Task.FromResult<Answer?>(Answer.Of(RcOk, request.Id));
        Assert.That(Failure(() => _client.GetAsset(id)), Is.InstanceOf<AssetServerError>());
    }

    // ---- the receive thread survives -------------------------------------------------------------------------------------------

    [Test]
    public async Task AnAnswerNobodyAskedFor_DoesNotEndTheClient()
    {
        var id = Store("after");
        await _peer.SendAsync(0, Answer.Of(RcOk, ZeroId));
        await _peer.WaitForConnectionsAsync(2, Patience); // the client drops the connection that carried it
        Assert.That(Eventually(() => _client.GetAsset(id)).Uuid, Is.EqualTo(id));
    }

    [Test]
    public async Task ACleanCloseByTheServer_OfAnIdleConnection_IsNoticedAndReconnected()
    {
        var id = Store("after");
        _peer.CloseConnection(0);
        await _peer.WaitForConnectionsAsync(2, Patience);
        Assert.That(Eventually(() => _client.GetAsset(id)).Uuid, Is.EqualTo(id));
    }

    [Test]
    public async Task ARequestMadeWhileANewConnectionIsBeingMade_WaitsForIt()
    {
        var id = Store("patient");
        // The handshake read gives up after the response timeout (500 ms here): with a 300 ms delay and the sleeps below, a loaded Windows runner went past it. Not what this tests.
        _client.ResponseTimeout = TimeSpan.FromSeconds(10);
        await Task.Delay(200); // the connection is older than the reconnect delay, so its replacement is tried at once
        _peer.HandshakeDelay = TimeSpan.FromMilliseconds(300);
        _peer.CloseConnection(0);
        await Task.Delay(100); // the client has seen the close and is partway through the handshake
        Assert.That(_client.GetAsset(id).Uuid, Is.EqualTo(id), "The request waited for the new connection and was served on it.");
        Assert.That(_peer.ConnectionsAccepted, Is.EqualTo(2));
    }

    [Test]
    public async Task ARequestMadeWhileTheClientRestsAfterAQuickLoss_FailsAtOnce()
    {
        _client.ReconnectDelay = TimeSpan.FromSeconds(5);
        _peer.CloseConnection(0); // lost soon after it was made: the next try is a while off
        await Task.Delay(100);
        var stopwatch = Stopwatch.StartNew();
        Assert.That(Failure(() => _client.GetAsset(NewId())), Is.InstanceOf<AssetServerError>());
        Assert.That(stopwatch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(2)));
    }

    // ---- one request's trouble is not another's ---------------------------------------------------------------------------------

    [Test]
    public void CallersOfOneAssetWhoseRequestGoesUnanswered_AreAllFailed()
    {
        var id = Store("X");
        _peer.Script = request => Task.FromResult<Answer?>(Answer.None);
        var first = Task.Run(() => Failure(() => _client.GetAsset(id)));
        _peer.WaitForRequestAsync(r => r.Id == id, Patience).Wait();
        var second = Task.Run(() => Failure(() => _client.GetAsset(id))); // joins the request that is out
        Assert.That(Task.WaitAll([first, second], Patience), "A caller was left waiting.");
        Assert.That(first.Result, Is.InstanceOf<AssetServerError>());
        Assert.That(second.Result, Is.InstanceOf<AssetServerError>());
        Assert.That(_peer.Requests.Count(r => r.Id == id), Is.EqualTo(1));
    }

    [Test]
    public async Task TheDeadlineOfAPipelinedRequest_CountsFromTheAnswerBeforeIt()
    {
        // The timeline is scripted by events, not raced: X goes out first, Y is sent once the peer has X, X is answered Late after
        // Y arrived, and Y is answered Late after X's answer. Y's answer is then more than ResponseTimeout (2 x Late) after Y's own
        // request, but only Late after the answer before it. The margins to ResponseTimeout are 300 ms in the one direction (what the
        // test must see, so that a client counting from the request fails it) and 600 ms in the other (the noise a loaded machine
        // may add before the test fails by itself).
        var timeout = TimeSpan.FromMilliseconds(1500);
        var late = TimeSpan.FromMilliseconds(900);
        _client.ResponseTimeout = timeout;
        var x = Store("X", 1);
        var y = Store("Y", 2);
        var xAnswered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _peer.Script = async request =>
        {
            if (request.Id == x)
            {
                await _peer.WaitForRequestAsync(r => r.Id == y, Patience);
                await Task.Delay(late);
                await _peer.SendAsync(request.Connection, Answer.Of(RcFound, x, _peer.Stored[x]));
                xAnswered.SetResult();
            }
            else
            {
                await xAnswered.Task;
                await Task.Delay(late);
                return null; // the default answer, now
            }
            return Answer.None;
        };

        var getX = Task.Run(() => _client.GetAsset(x));
        await _peer.WaitForRequestAsync(r => r.Id == x, Patience); // so that Y is the second request on the wire, not the first
        var getY = Task.Run(() => _client.GetAsset(y));

        Assert.That(await Task.WhenAll(getX, getY).WaitAsync(Patience), Has.Length.EqualTo(2));
        Assert.That(getX.Result.Uuid, Is.EqualTo(x));
        Assert.That(getY.Result.Uuid, Is.EqualTo(y));
        Assert.That(_peer.ConnectionsAccepted, Is.EqualTo(1), "No request timed out, so the connection was kept.");
    }

    [Test]
    public async Task AnAnswerThatStallsInTheMiddle_IsCutOff_AndTheConnectionReplaced()
    {
        var id = Store("stall");
        var body = _peer.Stored[id];
        _peer.Script = request =>
        {
            if (_peer.Requests.Count(r => r.Id == id) > 1) return Task.FromResult<Answer?>(null);
            _ = _peer.SendPartialAsync(request.Connection, Answer.Of(RcFound, id, body), 37 + 10); // the header and 10 bytes
            return Task.FromResult<Answer?>(Answer.None);
        };
        Assert.That(Failure(() => _client.GetAsset(id)), Is.InstanceOf<AssetServerError>());
        await _peer.WaitForConnectionsAsync(2, Patience);
        Assert.That(Eventually(() => _client.GetAsset(id)).Uuid, Is.EqualTo(id));
    }

    [Test]
    public void ABodyThatIsNotAnAsset_UnderTheRightHeader_FailsThatRequestOnly()
    {
        var bad = NewId();
        var good = Store("good");
        _peer.Script = request => Task.FromResult<Answer?>(request.Id == bad ? Answer.Of(RcFound, bad, new byte[5]) : null);
        Assert.That(Failure(() => _client.GetAsset(bad)), Is.InstanceOf<AssetServerError>());
        Assert.That(_client.GetAsset(good).Uuid, Is.EqualTo(good));
        Assert.That(_peer.ConnectionsAccepted, Is.EqualTo(1), "The connection was sound, so it was kept.");
    }

    [Test]
    public void AnErrorAnswerThatEchoesTheId_FailsThatRequestOnly()
    {
        var bad = NewId();
        var good = Store("good");
        _peer.Script = request => Task.FromResult<Answer?>(request.Id == bad ? Answer.Text(RcError, bad, "Invalid asset UUID") : null);
        var error = Failure(() => _client.GetAsset(bad));
        Assert.That(error, Is.InstanceOf<AssetServerError>());
        Assert.That(error!.Message, Is.EqualTo("Invalid asset UUID"));
        Assert.That(_client.GetAsset(good).Uuid, Is.EqualTo(good));
        Assert.That(_peer.ConnectionsAccepted, Is.EqualTo(1));
    }

    [Test]
    public void AnEchoedIdInAnotherCase_IsTheSameId()
    {
        var id = Store("case");
        _peer.Script = request => Task.FromResult<Answer?>(Answer.Of(RcFound, request.Id.ToUpperInvariant(), _peer.Stored[id]));
        Assert.That(_client.GetAsset(id).Uuid, Is.EqualTo(id));
    }

    [Test]
    public void TheAdministrativeRequests_AreAnsweredWithTheZeroId()
    {
        _peer.Script = request => Task.FromResult<Answer?>(request.Type switch
        {
            16 => Answer.Text(RcOk, ZeroId, "ab1,ab2,"),
            14 => Answer.Of(RcOk, ZeroId),
            _ => null,
        });
        Assert.That(_client.GetAssetIds("ab1"), Is.EqualTo("ab1,ab2,"));
        _client.MaintPurgeLocals();
    }

    [Test]
    public void AnAdministrativeRequestAnsweredUnderAnAssetsId_IsAnError()
    {
        var id = NewId();
        _peer.Script = request => Task.FromResult<Answer?>(Answer.Text(RcOk, id, "status"));
        Assert.That(Failure(() => _client.GetServerStatus()), Is.InstanceOf<AssetServerError>());
    }

    // ---- callbacks and stopping --------------------------------------------------------------------------------------------------

    [Test]
    public void ACallback_IsGivenTheErrorWhenTheRequestFails()
    {
        _peer.Script = request => Task.FromResult<Answer?>(Answer.None);
        var called = new TaskCompletionSource<AssetServerError?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _client.GetAssetAsync(NewId(), (asset, error) => called.TrySetResult(error));
        Assert.That(called.Task.Wait(Patience));
        Assert.That(called.Task.Result, Is.Not.Null);
    }

    [Test]
    public void ACallback_MayStopTheClient_AndMayBlock()
    {
        var id = Store("stopper");
        var done = new ManualResetEventSlim();
        _client.GetAssetAsync(id, (asset, error) =>
        {
            _client.Stop();
            done.Set();
        });
        Assert.That(done.Wait(Patience), "Stop from a callback deadlocked.");
    }

    [Test]
    public void ABlockingCall_FromACallback_DoesNotStopDeadlinesFromBeingEnforced()
    {
        var x = Store("X", 1);
        var y = NewId();
        var inner = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _peer.Script = request => Task.FromResult<Answer?>(request.Id == y ? Answer.None : null);
        _client.GetAssetAsync(x, (asset, error) => inner.TrySetResult(Failure(() => _client.GetAsset(y)))); // y is never answered
        Assert.That(inner.Task.Wait(Patience), "The request made inside the callback was left waiting.");
        Assert.That(inner.Task.Result, Is.InstanceOf<AssetServerError>());
    }

    private Asset Big(string id) => new(id, 0, false, false, 1, "big", "", new byte[40_000_000]);

    [Test]
    [Platform(Exclude = "Win", Reason = "The premise is a send that blocks because 40 MB cannot sit in the loopback socket buffers; Windows probably buffers (and auto-tunes) enough of it that the send ends at once and the 500 ms response timeout counts from there, while the server still waits 1.2 s to read.")]
    public void ASlowSendOfALargeBody_IsNotCutOffByTheResponseTimeout_ThatCountsFromTheEndOfTheSend()
    {
        // The server reads the body 1.2 s after the header, and 40 MB cannot sit in the sockets' buffers, so the send takes that long.
        _peer.BodyReadDelay = TimeSpan.FromMilliseconds(1200);
        var big = Big(NewId());
        _client.PutAsset(big);
        Assert.That(_peer.Stored.ContainsKey(big.Uuid));
        Assert.That(_peer.ConnectionsAccepted, Is.EqualTo(1));
    }

    [Test]
    public void Stop_DoesNotWaitForASendThatIsBlocked()
    {
        _peer.BodyReadDelay = TimeSpan.FromSeconds(60); // the server does not read the body, so the send blocks
        var put = Task.Run(() => Failure(() => _client.PutAsset(Big(NewId()))));
        Thread.Sleep(1000);
        var stopwatch = Stopwatch.StartNew();
        _client.Stop();
        Assert.That(stopwatch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(5)));
        Assert.That(put.Wait(Patience), "The PUT was left waiting.");
        Assert.That(put.Result, Is.InstanceOf<AssetServerError>());
    }

    [Test]
    public void ABlockedSend_IsEndedWhenTheServerDoesNotAnswerInTime_AndOthersAreNotHeldUpForever()
    {
        // An earlier request goes unanswered while a large PUT blocks the send lock: its deadline resets the connection, which ends the send.
        var x = Store("X");
        _peer.Script = request => Task.FromResult<Answer?>(request.Id == x ? Answer.None : null);
        _peer.BodyReadDelay = TimeSpan.FromSeconds(60);
        var getX = Task.Run(() => Failure(() => _client.GetAsset(x)));
        _peer.WaitForRequestAsync(r => r.Id == x, Patience).Wait();
        var stopwatch = Stopwatch.StartNew();
        var put = Task.Run(() => Failure(() => _client.PutAsset(Big(NewId()))));
        Assert.That(Task.WaitAll([getX, put], Patience), "A request was left waiting behind the blocked send.");
        Assert.That(stopwatch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(5)), "The deadline ended the send; the send's own 10 s timeout did not have to.");
        Assert.That(getX.Result, Is.InstanceOf<AssetServerError>());
        Assert.That(put.Result, Is.InstanceOf<AssetServerError>());
    }

    [Test]
    public async Task Stop_ReturnsPromptly_EvenWhileAConnectionIsBeingMade()
    {
        _client.ResponseTimeout = TimeSpan.FromSeconds(30);
        await Task.Delay(200); // older than the reconnect delay, so the replacement is tried at once
        _peer.HandshakeDelay = TimeSpan.FromSeconds(30);
        _peer.CloseConnection(0);
        await _peer.WaitForConnectionsAsync(2, Patience); // the client is in the handshake, which the server does not answer
        var stopwatch = Stopwatch.StartNew();
        _client.Stop();
        Assert.That(stopwatch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(5)));
    }

    [Test]
    public void Start_WhileTheClientIsStarted_IsRefused()
    {
        Assert.Throws<InvalidOperationException>(() => _client.Start());
    }

    [Test]
    public void TheTimeoutsRefuseNonsense()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => _client.ResponseTimeout = TimeSpan.Zero);
        Assert.Throws<ArgumentOutOfRangeException>(() => _client.ReconnectDelay = TimeSpan.FromSeconds(-1));
    }

    [Test]
    public void ARequestToAServerThatWentAway_FailsAndDoesNotHang()
    {
        _peer.GoDown();
        var error = Failure(() => _client.GetAsset(NewId()));
        Assert.That(error, Is.InstanceOf<AssetServerError>());
    }

    [Test]
    public void AServerThatClosesInsteadOfAnswering_FailsTheRequest()
    {
        _peer.Script = request =>
        {
            _peer.CloseConnection(request.Connection);
            return Task.FromResult<Answer?>(Answer.None);
        };
        Assert.That(Failure(() => _client.GetAsset(NewId())), Is.InstanceOf<AssetServerError>());
    }

    [Test]
    public void AClientThatCallbackThrows_KeepsWorking()
    {
        var id = Store("thrower");
        _client.GetAssetAsync(id, (asset, error) => throw new InvalidOperationException("the caller's callback failed"));
        _peer.WaitForRequestAsync(r => r.Id == id, Patience).Wait();
        Thread.Sleep(200);
        Assert.That(Eventually(() => _client.GetAsset(id)).Uuid, Is.EqualTo(id));
    }

    [Test]
    public async Task Stop_ReturnsPromptly_EvenWhileTheClientIsWaitingToReconnect()
    {
        _client.ReconnectDelay = TimeSpan.FromSeconds(30);
        _peer.GoDown();
        await Task.Delay(500); // the client has seen the close and is in its wait
        var stopwatch = Stopwatch.StartNew();
        _client.Stop();
        Assert.That(stopwatch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(5)));
    }

    [Test]
    public void Stop_FreesARequestThatIsWaiting()
    {
        _peer.Script = request => Task.FromResult<Answer?>(Answer.None);
        _client.ResponseTimeout = TimeSpan.FromSeconds(30);
        var waiting = Task.Run(() => Failure(() => _client.GetAsset(NewId())));
        _peer.WaitForRequestAsync(r => r.Type == Get, Patience).Wait();
        _client.Stop();
        Assert.That(waiting.Wait(Patience), "The waiting request was left waiting by Stop.");
        Assert.That(waiting.Result, Is.InstanceOf<AssetServerError>());
    }
}
