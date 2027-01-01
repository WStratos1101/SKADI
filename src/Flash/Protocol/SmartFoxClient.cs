// © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MacSkua.Skadi.Flash.Protocol;

public sealed class SmartFoxLoginRejectedException : InvalidOperationException
{
    public string? RequiredVersion { get; }

    public SmartFoxLoginRejectedException(string serverMessage, string? requiredVersion = null)
        : base($"SmartFox login rejected: {serverMessage}")
    {
        RequiredVersion = requiredVersion;
    }
}

public sealed class SmartFoxClient : IAsyncDisposable
{
    internal const int MaxFrameBytes = 8 * 1024 * 1024;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private volatile bool _disposed;

    private TcpClient? _tcp;
    private NetworkStream? _stream;
    private CancellationTokenSource? _sessionCts;
    private Task? _readLoopTask;
    private Task? _keepAliveTask;
    private long _lastNormalSendTickMs;

    public int MinNormalSendIntervalMs { get; set; } = 65;

    private TaskCompletionSource<bool>? _apiOkTcs;
    private TaskCompletionSource<string>? _loginResponseTcs;

    public bool IsConnected => _tcp?.Connected == true && _stream is not null;
    public DateTimeOffset ConnectedAtUtc { get; private set; }
    public DateTimeOffset LastInboundUtc { get; private set; }
    public string? DisconnectedReason { get; private set; }

    public event Action<DecodedPacket>? PacketReceived;
    public event Action<string>? Disconnected;

    public async Task ConnectAndHandshakeAsync(
        string host,
        int port,
        string username,
        string token,
        int sfsVersion = 157,
        string clientVersion = "5.31",
        bool sendAutoJoin = false,
        bool sendFirstJoin = true,
        Action<string>? onStepLog = null,
        CancellationToken ct = default)
    {
        await DisconnectAsync().ConfigureAwait(false);

        _tcp = new TcpClient { NoDelay = true };
        _tcp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);

        await _tcp.ConnectAsync(host, port, ct).ConfigureAwait(false);
        _stream = _tcp.GetStream();
        ConnectedAtUtc = DateTimeOffset.UtcNow;
        LastInboundUtc = ConnectedAtUtc;
        DisconnectedReason = null;
        onStepLog?.Invoke($"[TCP] Socket connected to {host}:{port}");

        _apiOkTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _loginResponseTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        _sessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _readLoopTask = Task.Run(() => ReadLoopAsync(_sessionCts.Token), CancellationToken.None);

        string verChk = $"<msg t='sys'><body action='verChk' r='0'><ver v='{sfsVersion}' /></body></msg>";
        await SendRawAsync(verChk, ct).ConfigureAwait(false);
        onStepLog?.Invoke($"[TCP] Sent verChk (v={sfsVersion}), waiting for apiOK...");

        using (CancellationTokenSource verTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            verTimeout.CancelAfter(TimeSpan.FromSeconds(15));
            await _apiOkTcs.Task.WaitAsync(verTimeout.Token).ConfigureAwait(false);
        }
        onStepLog?.Invoke("[TCP] Received apiOK.");

        string safeClientVer = string.IsNullOrWhiteSpace(clientVersion) ? "5.31" : clientVersion.Trim();
        string sfsNick = $"SPIDER#0001~{username}~{safeClientVer}";
        string loginXml =
            $"<msg t='sys'><body action='login' r='0'><login z='zone_master'>" +
            $"<nick><![CDATA[{sfsNick}]]></nick>" +
            $"<pword><![CDATA[{token}]]></pword>" +
            $"</login></body></msg>";
        await SendRawAsync(loginXml, ct).ConfigureAwait(false);
        onStepLog?.Invoke($"[TCP] Sent login ({sfsNick}), waiting for loginResponse...");

        string loginResp;
        using (CancellationTokenSource loginTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            loginTimeout.CancelAfter(TimeSpan.FromSeconds(20));
            loginResp = await _loginResponseTcs.Task.WaitAsync(loginTimeout.Token).ConfigureAwait(false);
        }

        string[] lrParts = loginResp.Split('%', StringSplitOptions.None);
        string okFlag = lrParts.Length > 4 ? lrParts[4].Trim() : string.Empty;
        bool loginOk = okFlag.Equals("true", StringComparison.OrdinalIgnoreCase) || okFlag == "1";
        if (!loginOk)
        {
            string serverMsg = lrParts.Length > 7 ? string.Join(" ", lrParts.Skip(7)).Trim() : loginResp;
            throw new SmartFoxLoginRejectedException(serverMsg, TryParseRequiredVersion(serverMsg));
        }
        onStepLog?.Invoke("[TCP] Received loginResponse (OK).");

        if (sendAutoJoin)
        {
            await SendRawAsync("<msg t='sys'><body action='autoJoin' r='-1'></body></msg>", ct).ConfigureAwait(false);
        }

        if (sendFirstJoin)
        {
            await SendRawAsync("%xt%zm%firstJoin%1%", ct).ConfigureAwait(false);
            await SendRawAsync("%xt%zm%cmd%1%ignoreList%$clearAll%", ct).ConfigureAwait(false);
            onStepLog?.Invoke("[TCP] Sent firstJoin.");
        }

        _keepAliveTask = Task.Run(() => KeepAliveLoopAsync(_sessionCts.Token), CancellationToken.None);
    }

    internal static bool IsPriorityPacket(string payload)
    {
        if (string.IsNullOrEmpty(payload))
            return true;
        return payload[0] == '<'
            || payload.Contains("%gar%", StringComparison.Ordinal)
            || payload.Contains("%moveToCell%", StringComparison.Ordinal)
            || payload.Contains("%mv%", StringComparison.Ordinal)
            || payload.Contains("%afk%", StringComparison.Ordinal);
    }

    public async Task SendRawAsync(string payload, CancellationToken ct = default)
    {
        if (_disposed)
            return;

        NetworkStream? stream = _stream;
        if (stream is null || !IsConnected)
            throw new InvalidOperationException("SmartFox TCP client is not connected.");

        byte[] frame = AqwPacketCodec.EncodeFrame(payload);
        bool isPriority = IsPriorityPacket(payload);
        bool lockAcquired = false;
        try
        {
            await _sendLock.WaitAsync(ct).ConfigureAwait(false);
            lockAcquired = true;

            if (_disposed || !IsConnected || _stream is null)
                return;

            if (!isPriority && MinNormalSendIntervalMs > 0)
            {
                long elapsed = Environment.TickCount64 - _lastNormalSendTickMs;
                if (_lastNormalSendTickMs > 0 && elapsed < MinNormalSendIntervalMs)
                {
                    await Task.Delay((int)(MinNormalSendIntervalMs - elapsed), ct).ConfigureAwait(false);
                }
            }

            if (_disposed || _stream is null)
                return;

            await _stream.WriteAsync(frame, ct).ConfigureAwait(false);
            await _stream.FlushAsync(ct).ConfigureAwait(false);

            if (!isPriority)
                _lastNormalSendTickMs = Environment.TickCount64;
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            if (lockAcquired)
            {
                try { _sendLock.Release(); } catch (ObjectDisposedException) { }
            }
        }
    }

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        byte[] readBuffer = new byte[8192];
        byte[] frameBuffer = new byte[16384];
        int frameLen = 0;
        string reason = "closed";

        try
        {
            NetworkStream stream = _stream!;
            while (!ct.IsCancellationRequested)
            {
                int bytesRead = await stream.ReadAsync(readBuffer, ct).ConfigureAwait(false);
                if (bytesRead == 0)
                {
                    reason = "remote EOF";
                    break;
                }

                LastInboundUtc = DateTimeOffset.UtcNow;

                for (int i = 0; i < bytesRead; i++)
                {
                    byte b = readBuffer[i];
                    if (b != 0)
                    {
                        if (frameLen >= MaxFrameBytes)
                        {
                            reason = $"frame exceeded max size ({MaxFrameBytes} bytes)";
                            return;
                        }
                        if (frameLen == frameBuffer.Length)
                        {
                            int nextSize = Math.Min(frameBuffer.Length * 2, MaxFrameBytes);
                            Array.Resize(ref frameBuffer, nextSize);
                        }
                        frameBuffer[frameLen++] = b;
                        continue;
                    }

                    if (frameLen == 0)
                        continue;

                    DecodedPacket packet = AqwPacketCodec.DecodeFrame(frameBuffer.AsSpan(0, frameLen));
                    frameLen = 0;

                    HandleHandshakeSignals(packet);

                    try
                    {
                        PacketReceived?.Invoke(packet);
                    }
                    catch
                    {
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            reason = "cancelled";
        }
        catch (Exception ex)
        {
            reason = $"{ex.GetType().Name}: {ex.Message}";
        }
        finally
        {
            DisconnectedReason = reason;
            _apiOkTcs?.TrySetException(new IOException($"Disconnected before apiOK ({reason})."));
            _loginResponseTcs?.TrySetException(new IOException($"Disconnected before loginResponse ({reason})."));
            Disconnected?.Invoke(reason);
        }
    }

    private void HandleHandshakeSignals(DecodedPacket packet)
    {
        if (packet.Kind == PacketKind.Xml)
        {
            if (packet.Command == "apiOK" ||
                packet.Content.Contains("action='apiOK'", StringComparison.Ordinal) ||
                packet.Content.Contains("action=\"apiOK\"", StringComparison.Ordinal))
            {
                _apiOkTcs?.TrySetResult(true);
            }
            else if (packet.Command == "apiKO")
            {
                _apiOkTcs?.TrySetException(new InvalidOperationException($"SmartFox apiKO: {packet.Content}"));
            }
            else if (packet.Command == "logKO")
            {
                _loginResponseTcs?.TrySetException(new InvalidOperationException($"SmartFox logKO: {packet.Content}"));
            }
        }
        else if (packet.Kind == PacketKind.StringExt && packet.Command == "loginResponse")
        {
            _loginResponseTcs?.TrySetResult(packet.Content);
        }
    }

    public static string? TryParseRequiredVersion(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return null;

        Match m = Regex.Match(message, @"version\s+(\d+(?:\.\d+)+)", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : null;
    }

    private async Task KeepAliveLoopAsync(CancellationToken ct)
    {
        try
        {
            using PeriodicTimer timer = new(TimeSpan.FromSeconds(45));
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (!IsConnected)
                    break;

                await SendRawAsync("%xt%zm%afk%1%false%", ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
    }

    public async Task DisconnectAsync()
    {
        if (_sessionCts is not null)
        {
            try { await _sessionCts.CancelAsync().ConfigureAwait(false); } catch { }
        }

        try { _stream?.Close(); } catch { }
        try { _tcp?.Close(); } catch { }

        if (_readLoopTask is not null)
        {
            try { await _readLoopTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { }
        }

        if (_keepAliveTask is not null)
        {
            try { await _keepAliveTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { }
        }

        _stream?.Dispose();
        _tcp?.Dispose();
        _sessionCts?.Dispose();

        _stream = null;
        _tcp = null;
        _sessionCts = null;
        _readLoopTask = null;
        _keepAliveTask = null;
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        await DisconnectAsync().ConfigureAwait(false);
        try { _sendLock.Dispose(); } catch { }
    }
}
