using UnityEngine;
using NativeWebSocket;
using System;
using System.Text;

/// <summary>
/// Receives realtime EMG data from Python WebSocket.
/// Expected payload:
///   {"type":"emg","left":32768,"right":32810,"lslTimestamp":123.456}
///
/// All original JSON input, validation and connection behaviour is preserved.
/// Only the newest EMG value is retained.
/// </summary>
public class EMGWebSocketReceiver : MonoBehaviour
{
    public string websocketUrl = "ws://localhost:6790";

    [Header("Realtime Raw EMG")]
    public float leftEMG;   // CH1
    public float rightEMG;  // CH2

    [Header("Connection State")]
    public bool isConnected = false;
    public bool isReceiving = false;
    public bool hasReceivedData = false;

    [Header("Input Validation")]
    [Tooltip("OpenSignals 16-bit raw EMG is normally between 0 and 65535.")]
    public bool validateRawRange = true;

    [Tooltip("Warn when data looks like nSeq/DI instead of CH1/CH2.")]
    public bool warnWrongColumnMapping = true;

    [Tooltip("Clamp abnormal values to 16-bit range before Manager uses them.")]
    public bool clampTo16BitRange = false;

    [Header("Debug")]
    public bool debugPrint = true;
    public int printEveryNFrames = 60;

    private WebSocket websocket;

    [Serializable]
    public class EMGData
    {
        public string type;
        public float left;
        public float right;
        public double timestamp;
        public double lslTimestamp;
    }

    public async void StartReceiving()
    {
        if (isReceiving)
        {
            Debug.Log("Already receiving EMG.");
            return;
        }

        hasReceivedData = false;
        websocket = new WebSocket(websocketUrl);

        websocket.OnOpen += () =>
        {
            Debug.Log("Connected to Python EMG WebSocket.");
            isConnected = true;
            isReceiving = true;
        };

        websocket.OnError += (e) =>
        {
            Debug.LogError("WebSocket Error: " + e);
            isConnected = false;
            isReceiving = false;
        };

        websocket.OnClose += (e) =>
        {
            Debug.Log("WebSocket closed.");
            isConnected = false;
            isReceiving = false;
        };

        websocket.OnMessage += (bytes) =>
        {
            string message = Encoding.UTF8.GetString(bytes);

            EMGData data;
            try
            {
                data = JsonUtility.FromJson<EMGData>(message);
            }
            catch (Exception ex)
            {
                Debug.LogError("Cannot parse EMG JSON: " + ex.Message + " | message=" + message);
                return;
            }

            // Preserve command acknowledgements and other JSON messages.
            // Only messages carrying EMG values update the realtime fields.
            if (!string.IsNullOrEmpty(data.type) && data.type != "emg")
                return;

            float rawLeft = data.left;
            float rawRight = data.right;

            if (warnWrongColumnMapping)
            {
                if (rawLeft > 65535f && Mathf.Abs(rawRight) < 2f)
                {
                    Debug.LogWarning(
                        "EMG column mapping looks wrong. " +
                        $"Received left={rawLeft:F2}, right={rawRight:F2}. " +
                        "This looks like nSeq/DI, not CH1/CH2. " +
                        "Fix Python sender: use CH1 and CH2 columns."
                    );
                }
            }

            if (validateRawRange &&
                (rawLeft < 0f || rawLeft > 65535f ||
                 rawRight < 0f || rawRight > 65535f))
            {
                Debug.LogWarning(
                    $"EMG raw value outside 16-bit range: left={rawLeft:F2}, right={rawRight:F2}. " +
                    "Check whether Python is sending the correct OpenSignals columns."
                );
            }

            if (clampTo16BitRange)
            {
                rawLeft = Mathf.Clamp(rawLeft, 0f, 65535f);
                rawRight = Mathf.Clamp(rawRight, 0f, 65535f);
            }

            // Deliberately overwrite old data. No history and no application-level queue.
            leftEMG = rawLeft;
            rightEMG = rawRight;
            hasReceivedData = true;
        };

        await websocket.Connect();
    }

    public async void StopReceiving()
    {
        isReceiving = false;
        hasReceivedData = false;

        if (websocket != null)
        {
            await websocket.Close();
            websocket = null;
        }
    }

    public async void SendCommand(string command)
    {
        if (websocket == null || websocket.State != WebSocketState.Open)
            return;

        await websocket.SendText(command);
    }

    private void Update()
    {
#if !UNITY_WEBGL || UNITY_EDITOR
        // Python now sends at a display-safe rate, so this queue no longer grows.
        websocket?.DispatchMessageQueue();
#endif

        if (debugPrint &&
            isReceiving &&
            Time.frameCount % Mathf.Max(1, printEveryNFrames) == 0)
        {
            Debug.Log(
                $"Realtime EMG Raw: CH1(left)={leftEMG:F2}, CH2(right)={rightEMG:F2}"
            );
        }
    }

    private async void OnApplicationQuit()
    {
        if (websocket != null)
            await websocket.Close();
    }
}