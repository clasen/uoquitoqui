using System;
using System.Collections.Generic;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Uoquitoqui.Voice
{
    public enum SignalingStatus
    {
        Connecting,
        Open,
        Reconnecting,
    }

    /// <summary>
    /// WebSocket to the signaling server that never gives up. Every (re)connection sends the
    /// same idempotent join, so resuming a session and rebuilding a room after a server restart
    /// are the same code path. All callbacks run on the Unity main thread.
    /// </summary>
    internal sealed class SignalingClient
    {
        /// <summary>The bool is true for the first joined message received on a new socket.</summary>
        public event Action<ServerMessage, bool> Joined;
        public event Action<ServerMessage> Received;
        public event Action<SignalingStatus> StatusChanged;

        private const double LeaveFlushTimeout = 1.0;

        private readonly VoiceSettings _settings;
        private readonly JoinMessage _join;
        private readonly Queue<string> _outbox = new Queue<string>();
        private CancellationTokenSource _stop;
        private CancellationTokenSource _session;
        private CancellationTokenSource _retryDelay;
        private ClientWebSocket _socket;
        private bool _joined;
        private bool _everJoined;
        private bool _joinedOnSocket;
        private bool _pumping;
        private double _lastPongAt;

        public SignalingClient(VoiceSettings settings, string room, string nickname, string token)
        {
            _settings = settings;
            _join = new JoinMessage { room = room, nickname = nickname, token = token };
        }

        public void Start()
        {
            _stop = new CancellationTokenSource();
            Observe(RunAsync(_stop.Token));
        }

        /// <summary>Leaves the room for good.</summary>
        public void Stop()
        {
            var stop = _stop;
            if (stop == null) return;
            _stop = null;
            Observe(StopAsync(stop));
        }

        public void SetNickname(string nickname)
        {
            _join.nickname = nickname;
            if (_joined) Write(JsonUtility.ToJson(_join));
        }

        /// <summary>Signals sent while the socket is down are dropped; the mesh resyncs on reconnect.</summary>
        public void Signal(object message)
        {
            if (_joined) Write(JsonUtility.ToJson(message));
        }

        /// <summary>A network change leaves the old socket bound to a dead route: replace it right away.</summary>
        public void ReconnectNow()
        {
            _session?.Cancel();
            _retryDelay?.Cancel();
        }

        private async Task RunAsync(CancellationToken stop)
        {
            var attempt = 0;
            while (!stop.IsCancellationRequested)
            {
                StatusChanged?.Invoke(_everJoined ? SignalingStatus.Reconnecting : SignalingStatus.Connecting);
                _joinedOnSocket = false;

                using (var socket = new ClientWebSocket())
                using (var session = CancellationTokenSource.CreateLinkedTokenSource(stop))
                {
                    _session = session;
                    try
                    {
                        await socket.ConnectAsync(new Uri(_settings.serverUrl), session.Token);
                        _socket = socket;
                        _lastPongAt = Time.realtimeSinceStartupAsDouble;
                        Write(JsonUtility.ToJson(_join));
                        Observe(PingLoopAsync(session));
                        await ReceiveLoopAsync(socket, session.Token);
                    }
                    catch (Exception error) when (IsConnectionFailure(error))
                    {
                    }
                    finally
                    {
                        session.Cancel();
                        _session = null;
                        _socket = null;
                        _joined = false;
                        _outbox.Clear();
                    }
                }

                if (stop.IsCancellationRequested) break;
                if (_joinedOnSocket) attempt = 0;
                StatusChanged?.Invoke(_everJoined ? SignalingStatus.Reconnecting : SignalingStatus.Connecting);

                var ceiling = Math.Min(_settings.reconnectMaxDelay, _settings.reconnectBaseDelay * Math.Pow(2, attempt));
                attempt += 1;
                using (var delay = CancellationTokenSource.CreateLinkedTokenSource(stop))
                {
                    _retryDelay = delay;
                    try
                    {
                        var jitter = 0.5 + UnityEngine.Random.value / 2;
                        await Task.Delay(TimeSpan.FromSeconds(ceiling * jitter), delay.Token);
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    finally
                    {
                        _retryDelay = null;
                    }
                }
            }
        }

        private async Task ReceiveLoopAsync(ClientWebSocket socket, CancellationToken token)
        {
            var chunk = new byte[16 * 1024];
            using (var text = new MemoryStream())
            {
                while (socket.State == WebSocketState.Open)
                {
                    var result = await socket.ReceiveAsync(new ArraySegment<byte>(chunk), token);
                    if (result.MessageType == WebSocketMessageType.Close) return;
                    text.Write(chunk, 0, result.Count);
                    if (!result.EndOfMessage) continue;

                    var json = Encoding.UTF8.GetString(text.GetBuffer(), 0, (int)text.Length);
                    text.SetLength(0);
                    Dispatch(JsonUtility.FromJson<ServerMessage>(json));
                }
            }
        }

        private void Dispatch(ServerMessage message)
        {
            if (message.type == MessageType.Pong)
            {
                _lastPongAt = Time.realtimeSinceStartupAsDouble;
                return;
            }

            // A listener failure is an application bug, not a reason to drop the connection.
            try
            {
                if (message.type == MessageType.Joined)
                {
                    var socketChanged = !_joinedOnSocket;
                    _joined = true;
                    _everJoined = true;
                    _joinedOnSocket = true;
                    StatusChanged?.Invoke(SignalingStatus.Open);
                    Joined?.Invoke(message, socketChanged);
                }
                else
                {
                    Received?.Invoke(message);
                }
            }
            catch (Exception error)
            {
                Debug.LogException(error);
            }
        }

        private async Task PingLoopAsync(CancellationTokenSource session)
        {
            try
            {
                while (true)
                {
                    await Task.Delay(TimeSpan.FromSeconds(_settings.pingInterval), session.Token);
                    if (Time.realtimeSinceStartupAsDouble - _lastPongAt > _settings.pongTimeout)
                    {
                        session.Cancel();
                        return;
                    }
                    Write(JsonUtility.ToJson(new BareMessage { type = MessageType.Ping }));
                }
            }
            catch (Exception error) when (IsConnectionFailure(error))
            {
            }
        }

        private async Task StopAsync(CancellationTokenSource stop)
        {
            if (_joined)
            {
                Write(JsonUtility.ToJson(new BareMessage { type = MessageType.Leave }));
                var deadline = Time.realtimeSinceStartupAsDouble + LeaveFlushTimeout;
                while (_pumping && Time.realtimeSinceStartupAsDouble < deadline) await Task.Yield();
            }
            stop.Cancel();
            stop.Dispose();
        }

        private void Write(string json)
        {
            var socket = _socket;
            var session = _session;
            if (socket == null || session == null || socket.State != WebSocketState.Open) return;
            _outbox.Enqueue(json);
            if (!_pumping) Observe(PumpAsync(socket, session.Token));
        }

        /// <summary>ClientWebSocket allows a single send at a time, so messages go out in order.</summary>
        private async Task PumpAsync(ClientWebSocket socket, CancellationToken token)
        {
            _pumping = true;
            try
            {
                while (_outbox.Count > 0 && socket.State == WebSocketState.Open)
                {
                    var bytes = Encoding.UTF8.GetBytes(_outbox.Dequeue());
                    await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, token);
                }
            }
            catch (Exception error) when (IsConnectionFailure(error))
            {
            }
            finally
            {
                _pumping = false;
            }
        }

        private static bool IsConnectionFailure(Exception error)
        {
            return error is WebSocketException
                || error is OperationCanceledException
                || error is IOException
                || error is ObjectDisposedException
                || error is System.Net.Sockets.SocketException;
        }

        private static void Observe(Task task)
        {
            task.ContinueWith(
                failed => Debug.LogException(failed.Exception),
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted,
                TaskScheduler.FromCurrentSynchronizationContext());
        }
    }
}
