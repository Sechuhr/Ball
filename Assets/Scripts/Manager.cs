using UnityEngine;

[RequireComponent(typeof(EMGWebSocketReceiver))]
public class BallBalanceManager : MonoBehaviour
{
    [Header("Realtime EMG")]
    public EMGWebSocketReceiver emgReceiver;

    [Header("Balls")]
    public Transform leftBall;
    public Transform rightBall;

    [Header("Raw ADC Input")]
    [Tooltip("16-bit OpenSignals ADC centre. For raw 0-65535 data, use 32768.")]
    public float adcCenter = 32768f;

    [Header("Adjustable Denoise Threshold")]
    [Tooltip("Left signal amplitude below this raw ADC value is ignored completely.")]
    [Min(0f)]
    public float leftDenoiseThreshold = 3000f;

    [Tooltip("Right signal amplitude below this raw ADC value is ignored completely.")]
    [Min(0f)]
    public float rightDenoiseThreshold = 3000f;

    [Header("Direct Mapping")]
    [Tooltip("Cleaned left raw ADC amplitude that maps to maximum ball size.")]
    [Min(1f)]
    public float leftSignalRange = 25000f;

    [Tooltip("Cleaned right raw ADC amplitude that maps to maximum ball size.")]
    [Min(1f)]
    public float rightSignalRange = 25000f;

    [Tooltip("Amplifies the mapped ball-size response without changing the denoise threshold or signal-processing logic. Based on the supplied recording, 5 gives a clearly visible response while retaining the original mapping behaviour.")]
    [Range(1f, 10f)]
    public float visualGain = 7f;

    [Tooltip("Only one lightweight EMA layer. Increase for faster response; decrease for stronger smoothing.")]
    [Range(1f, 200f)]
    public float smoothingSpeed = 50f;

    [Header("Ball Size")]
    [Min(0f)]
    public float normalSize = 1.3f;

    [Min(0f)]
    public float maxSize = 0.8f;

    [Tooltip("Both balls use this colour while the scene is running.")]
    public Color ballColor = new Color(0.10f, 0.85f, 0.20f, 1f);

    [Header("Behaviour")]
    public bool resetBallsWhenStopped = true;
    public bool autoStart = false;

    [Header("Debug")]
    public bool debugPrint = false;

    [Min(1)]
    public int printEveryNFrames = 60;

    private bool isPlaying;
    private float leftActivation;
    private float rightActivation;
    private Vector3 baseScaleL = Vector3.one;
    private Vector3 baseScaleR = Vector3.one;
    private int debugFrameCounter;

    public bool IsPlaying => isPlaying;

    private void Awake()
    {
        if (emgReceiver == null)
            emgReceiver = GetComponent<EMGWebSocketReceiver>();

        if (emgReceiver == null)
            emgReceiver = gameObject.AddComponent<EMGWebSocketReceiver>();
    }

    private void Start()
    {
        if (leftBall != null)
            baseScaleL = leftBall.localScale;

        if (rightBall != null)
            baseScaleR = rightBall.localScale;

        ApplyBallColour();
        ApplyBallSizes(normalSize, normalSize);

        if (autoStart)
            StartPlay();
    }

    private void Update()
    {
        if (!isPlaying ||
            emgReceiver == null ||
            !emgReceiver.isReceiving ||
            !emgReceiver.isConnected ||
            !emgReceiver.hasReceivedData)
        {
            return;
        }

        // Receiver values are read directly. No queue, list, array or history is stored here.
        float rawLeft = emgReceiver.leftEMG;
        float rawRight = emgReceiver.rightEMG;

        // Convert unsigned 16-bit ADC values into amplitudes around the centre value.
        float leftAmplitude = Mathf.Abs(rawLeft - adcCenter);
        float rightAmplitude = Mathf.Abs(rawRight - adcCenter);

        // Anything below the adjustable threshold is discarded immediately.
        float leftCleaned = leftAmplitude > leftDenoiseThreshold
            ? leftAmplitude - leftDenoiseThreshold
            : 0f;

        float rightCleaned = rightAmplitude > rightDenoiseThreshold
            ? rightAmplitude - rightDenoiseThreshold
            : 0f;

        // Direct independent mapping from each cleaned channel to its ball.
        float leftTarget = Mathf.Clamp01(
            (leftCleaned / Mathf.Max(1f, leftSignalRange)) * visualGain
        );

        float rightTarget = Mathf.Clamp01(
            (rightCleaned / Mathf.Max(1f, rightSignalRange)) * visualGain
        );

        // A single low-latency smoothing stage. No secondary size smoothing.
        float deltaTime = Time.unscaledDeltaTime;
        leftActivation = ExpLerp(leftActivation, leftTarget, smoothingSpeed, deltaTime);
        rightActivation = ExpLerp(rightActivation, rightTarget, smoothingSpeed, deltaTime);

        float leftSize = Mathf.Lerp(normalSize, maxSize, leftActivation);
        float rightSize = Mathf.Lerp(normalSize, maxSize, rightActivation);
        ApplyBallSizes(leftSize, rightSize);

        if (debugPrint)
        {
            debugFrameCounter++;
            if (debugFrameCounter >= Mathf.Max(1, printEveryNFrames))
            {
                debugFrameCounter = 0;
                Debug.Log(
                    $"L raw={rawLeft:F0} amp={leftAmplitude:F0} clean={leftCleaned:F0} act={leftActivation:F3} | " +
                    $"R raw={rawRight:F0} amp={rightAmplitude:F0} clean={rightCleaned:F0} act={rightActivation:F3}"
                );
            }
        }
    }

    public void StartPlay()
    {
        ResetProcessingState();
        isPlaying = true;

        if (emgReceiver != null)
            emgReceiver.StartReceiving();
    }

    public void StopPlay()
    {
        isPlaying = false;

        if (emgReceiver != null)
            emgReceiver.StopReceiving();

        ResetProcessingState();

        if (resetBallsWhenStopped)
            ApplyBallSizes(normalSize, normalSize);
    }

    private void ResetProcessingState()
    {
        leftActivation = 0f;
        rightActivation = 0f;
        debugFrameCounter = 0;
    }

    private static float ExpLerp(float current, float target, float speed, float deltaTime)
    {
        float factor = 1f - Mathf.Exp(
            -Mathf.Max(0.01f, speed) * Mathf.Max(0.0001f, deltaTime)
        );

        return Mathf.Lerp(current, target, factor);
    }

    private void ApplyBallSizes(float leftSize, float rightSize)
    {
        if (leftBall != null)
            leftBall.localScale = baseScaleL * leftSize;

        if (rightBall != null)
            rightBall.localScale = baseScaleR * rightSize;
    }

    private void ApplyBallColour()
    {
        ApplyColourToBall(leftBall);
        ApplyColourToBall(rightBall);
    }

    private void ApplyColourToBall(Transform ball)
    {
        if (ball == null)
            return;

        // Called only once during Start, not during realtime processing.
        Renderer[] renderers = ball.GetComponentsInChildren<Renderer>(true);

        for (int i = 0; i < renderers.Length; i++)
        {
            Material material = renderers[i].material;

            if (material.HasProperty("_Color"))
                material.SetColor("_Color", ballColor);

            if (material.HasProperty("_BaseColor"))
                material.SetColor("_BaseColor", ballColor);
        }
    }

    private void OnDestroy()
    {
        if (emgReceiver != null)
            emgReceiver.StopReceiving();
    }
}