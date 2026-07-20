using System;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

public class EMGWebSocketReceiver : MonoBehaviour
{
    [Header("WebSocket")]
    public string serverUrl = "ws://localhost:6790";

    [Header("Latest EMG")]
    public float leftEMG;
    public float rightEMG;

    [Header("Status")]
    public bool isReceiving;
    public bool isConnected;
    public bool hasReceivedData;
    public string status = "Stopped";

    [Header("Debug")]
    public bool logConnectionEvents = true;

    private ClientWebSocket webSocket;
    private CancellationTokenSource cancellation;
    private readonly ConcurrentQueue<EMGMessage> receivedMessages =
        new ConcurrentQueue<EMGMessage>();

    private bool connectionRequested;

    [Serializable]
    private class EMGMessage
    {
        public float left;
        public float right;
        public double timestamp;
        public int sample_index;
        public string source;
    }

    public async void StartReceiving()
    {
        if (connectionRequested || isConnected)
            return;

        connectionRequested = true;
        isReceiving = true;
        hasReceivedData = false;
        status = "Connecting";

        cancellation = new CancellationTokenSource();
        webSocket = new ClientWebSocket();

        try
        {
            await webSocket.ConnectAsync(
                new Uri(serverUrl),
                cancellation.Token
            );

            isConnected = true;
            status = "Connected";

            if (logConnectionEvents)
                Debug.Log("EMG WebSocket connected: " + serverUrl);

            _ = ReceiveLoop(cancellation.Token);
        }
        catch (Exception ex)
        {
            status = "Connection failed";
            isConnected = false;
            isReceiving = false;
            Debug.LogError("EMG WebSocket connection failed: " + ex.Message);
            DisposeSocket();
        }
        finally
        {
            connectionRequested = false;
        }
    }

    public async void StopReceiving()
    {
        isReceiving = false;
        status = "Stopping";

        if (cancellation != null && !cancellation.IsCancellationRequested)
            cancellation.Cancel();

        if (webSocket != null &&
            (webSocket.State == WebSocketState.Open ||
             webSocket.State == WebSocketState.CloseReceived))
        {
            try
            {
                await webSocket.CloseAsync(
                    WebSocketCloseStatus.NormalClosure,
                    "Stopped by Unity",
                    CancellationToken.None
                );
            }
            catch
            {
                // Socket may already be closing after cancellation.
            }
        }

        isConnected = false;
        hasReceivedData = false;
        status = "Stopped";
        DisposeSocket();

        while (receivedMessages.TryDequeue(out _)) { }

        if (logConnectionEvents)
            Debug.Log("EMG WebSocket stopped.");
    }

    private async Task ReceiveLoop(CancellationToken token)
    {
        byte[] buffer = new byte[4096];
        StringBuilder messageBuilder = new StringBuilder();

        try
        {
            while (!token.IsCancellationRequested &&
                   webSocket != null &&
                   webSocket.State == WebSocketState.Open)
            {
                WebSocketReceiveResult result;
                messageBuilder.Clear();

                do
                {
                    result = await webSocket.ReceiveAsync(
                        new ArraySegment<byte>(buffer),
                        token
                    );

                    if (result.MessageType == WebSocketMessageType.Close)
                        break;

                    messageBuilder.Append(
                        Encoding.UTF8.GetString(buffer, 0, result.Count)
                    );
                }
                while (!result.EndOfMessage);

                if (result.MessageType == WebSocketMessageType.Close)
                    break;

                string payload = messageBuilder.ToString();

                try
                {
                    EMGMessage message = JsonUtility.FromJson<EMGMessage>(payload);

                    if (message != null)
                        receivedMessages.Enqueue(message);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("Ignoring invalid EMG JSON: " + ex.Message);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal when Stop is pressed.
        }
        catch (Exception ex)
        {
            Debug.LogError("EMG WebSocket receive error: " + ex.Message);
        }
        finally
        {
            isConnected = false;

            if (isReceiving)
            {
                isReceiving = false;
                status = "Disconnected";
            }
        }
    }

    private void Update()
    {
        // Apply only on Unity's main thread.
        // Drain the queue so leftEMG/rightEMG always contain the newest sample.
        while (receivedMessages.TryDequeue(out EMGMessage message))
        {
            leftEMG = message.left;
            rightEMG = message.right;
            hasReceivedData = true;
        }
    }

    private void DisposeSocket()
    {
        cancellation?.Dispose();
        cancellation = null;

        webSocket?.Dispose();
        webSocket = null;
    }

    private void OnApplicationQuit()
    {
        StopReceiving();
    }
}
