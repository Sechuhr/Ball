using System.Collections;
using System.Collections.Generic;
using UnityEngine;

[RequireComponent(typeof(EMGWebSocketReceiver))]
public class BallBalanceManager : MonoBehaviour
{
    [Header("Realtime EMG")]
    public EMGWebSocketReceiver emgReceiver;

    [Header("Balls")]
    public Transform leftBall;
    public Transform rightBall;

    [Header("Update")]
    public float updateInterval = 1f / 60f;

    [Header("EMG Processing")]
    public int adaptiveWindowSize = 900;

    [Range(0f, 1f)]
    public float baselinePercentile = 0.50f;

    [Range(0f, 1f)]
    public float noisePercentile = 0.15f;

    [Range(0f, 1f)]
    public float peakPercentile = 0.97f;

    [Range(0f, 1f)]
    public float activationDeadZone = 0.04f;

    [Range(0.2f, 3f)]
    public float activationGamma = 0.75f;

    [Min(0f)]
    public float minimumActivationRange = 30f;

    public float sourceAttackSpeed = 100f;
    public float sourceReleaseSpeed = 18f;

    [Header("Source Denoising")]
    [Range(3, 9)]
    public int sourceMedianWindowSize = 3;

    [Header("Simultaneous Increase Gate")]
    public int shortTermAverageWindow = 12;

    [Range(0.01f, 1f)]
    public float simultaneousRiseThreshold = 0.22f;

    [Range(0.01f, 0.2f)]
    public float simultaneousRiseConfirmTime = 0.02f;

    [Range(0.05f, 1f)]
    public float comparisonReleaseDelay = 0.12f;

    [Range(0.1f, 0.9f)]
    public float comparisonReleaseRatio = 0.30f;

    [Header("Ball Size")]
    public float normalSize = 1.3f;
    public float maxSize = 1.8f;
    public float growSpeed = 80f;
    public float shrinkSpeed = 25f;

    [Tooltip("Both balls use this colour while the scene is running.")]
    public Color ballColor = new Color(0.10f, 0.85f, 0.20f, 1f);

    [Range(0f, 1f)]
    public float ballActivationThreshold = 0.02f;

    [Range(0.01f, 1f)]
    public float balanceDiffForMaxSize = 0.18f;

    [Header("Difference Noise Filtering")]
    [Range(0f, 0.2f)]
    public float balanceNoiseDeadZone = 0.05f;

    public float differenceSlowSpeed = 8f;
    public float differenceFastSpeed = 45f;

    [Range(0.02f, 0.5f)]
    public float differenceFastResponseThreshold = 0.15f;

    [Header("Behaviour")]
    public bool resetBallsWhenStopped = true;
    public bool autoStart = false;

    [Header("Debug")]
    public bool debugPrint = true;
    public int printEveryNUpdates = 60;

    private readonly Queue<float> rawWindowL = new Queue<float>();
    private readonly Queue<float> rawWindowR = new Queue<float>();
    private readonly Queue<float> actWindowL = new Queue<float>();
    private readonly Queue<float> actWindowR = new Queue<float>();
    private readonly Queue<float> sourceMedianWindowL = new Queue<float>();
    private readonly Queue<float> sourceMedianWindowR = new Queue<float>();
    private readonly Queue<float> shortTermWindowL = new Queue<float>();
    private readonly Queue<float> shortTermWindowR = new Queue<float>();

    private float smoothActivationL;
    private float smoothActivationR;

    private float smoothedSignedDifference;

    private bool comparisonActive;
    private float simultaneousRiseTimer;
    private float comparisonReleaseTimer;
    private float shortMeanL;
    private float shortMeanR;
    private float riseL;
    private float riseR;
    private int dominantSide;

    private float currentSizeL;
    private float currentSizeR;
    private Vector3 baseScaleL = Vector3.one;
    private Vector3 baseScaleR = Vector3.one;

    private Coroutine playCoroutine;
    private int updateCount;

    public bool IsPlaying => playCoroutine != null;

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

        currentSizeL = normalSize;
        currentSizeR = normalSize;
        ApplyBallColour();
        ApplyBallSizes();

        if (autoStart)
            StartPlay();
    }

    public void StartPlay()
    {
        ResetSignalProcessing();

        if (playCoroutine != null)
            StopCoroutine(playCoroutine);

        playCoroutine = StartCoroutine(Play());

        if (emgReceiver != null)
            emgReceiver.StartReceiving();
    }

    public void StopPlay()
    {
        if (playCoroutine != null)
            StopCoroutine(playCoroutine);

        playCoroutine = null;

        if (emgReceiver != null)
            emgReceiver.StopReceiving();

        ResetSignalProcessing();

        if (resetBallsWhenStopped)
        {
            currentSizeL = normalSize;
            currentSizeR = normalSize;
            ApplyBallSizes();
        }
    }

    private void ResetSignalProcessing()
    {
        rawWindowL.Clear();
        rawWindowR.Clear();
        actWindowL.Clear();
        actWindowR.Clear();
        sourceMedianWindowL.Clear();
        sourceMedianWindowR.Clear();
        shortTermWindowL.Clear();
        shortTermWindowR.Clear();

        smoothActivationL = 0f;
        smoothActivationR = 0f;

        smoothedSignedDifference = 0f;

        comparisonActive = false;
        simultaneousRiseTimer = 0f;
        comparisonReleaseTimer = 0f;
        shortMeanL = 0f;
        shortMeanR = 0f;
        riseL = 0f;
        riseR = 0f;
        dominantSide = 0;

        currentSizeL = normalSize;
        currentSizeR = normalSize;
        ApplyBallSizes();

        updateCount = 0;
    }

    private IEnumerator Play()
    {
        WaitForSeconds wait = new WaitForSeconds(updateInterval);

        while (true)
        {
            if (emgReceiver == null ||
                !emgReceiver.isReceiving ||
                !emgReceiver.isConnected ||
                !emgReceiver.hasReceivedData)
            {
                yield return wait;
                continue;
            }

            float rawL = emgReceiver.leftEMG;
            float rawR = emgReceiver.rightEMG;

            float targetL = CalculateEmgActivation(
                rawL,
                rawWindowL,
                actWindowL,
                ref smoothActivationL,
                out float actL,
                out float baseL,
                out float peakL
            );

            float targetR = CalculateEmgActivation(
                rawR,
                rawWindowR,
                actWindowR,
                ref smoothActivationR,
                out float actR,
                out float baseR,
                out float peakR
            );

            /* 每个数据源先独立中值滤波，再进行任何左右比较。 */
            float filteredL = ApplySourceMedianFilter(
                targetL,
                sourceMedianWindowL
            );

            float filteredR = ApplySourceMedianFilter(
                targetR,
                sourceMedianWindowR
            );

            bool allowComparison = UpdateSimultaneousIncreaseGate(
                filteredL,
                filteredR
            );

            if (allowComparison)
                UpdateBallSize(filteredL, filteredR);
            else
                UpdateBallSize(0f, 0f);

            if (debugPrint &&
                updateCount++ % Mathf.Max(1, printEveryNUpdates) == 0)
            {
                Debug.Log(
                    $"rawL={rawL:F2} rawR={rawR:F2} " +
                    $"baseL={baseL:F2} baseR={baseR:F2} " +
                    $"actL={actL:F2} actR={actR:F2} " +
                    $"peakL={peakL:F2} peakR={peakR:F2} " +
                    $"targetL={targetL:F3} targetR={targetR:F3} " +
                    $"filteredL={filteredL:F3} filteredR={filteredR:F3} " +
                    $"meanL={shortMeanL:F3} meanR={shortMeanR:F3} " +
                    $"riseL={riseL:F3} riseR={riseR:F3} " +
                    $"compare={comparisonActive} " +
                    $"diff={smoothedSignedDifference:F3} " +
                    $"sizeL={currentSizeL:F3} sizeR={currentSizeR:F3}"
                );
            }

            yield return wait;
        }
    }

    private float CalculateEmgActivation(
        float raw,
        Queue<float> rawWindow,
        Queue<float> actWindow,
        ref float smoothedActivation,
        out float activation,
        out float baseline,
        out float peakActivation
    )
    {
        AddWindow(rawWindow, raw);

        if (rawWindow.Count < 10)
        {
            activation = 0f;
            smoothedActivation = 0f;
            baseline = raw;
            peakActivation = 1f;
            return 0f;
        }

        List<float> rawValues = new List<float>(rawWindow);
        rawValues.Sort();

        baseline = GetPercentile(rawValues, baselinePercentile);
        float rectified = Mathf.Abs(raw - baseline);

        AddWindow(actWindow, rectified);

        List<float> actValues = new List<float>(actWindow);
        actValues.Sort();

        float noise = GetPercentile(actValues, noisePercentile);
        peakActivation = GetPercentile(actValues, peakPercentile);

        float instantActivation = Mathf.Max(0f, rectified - noise);

        /*
         * 非对称包络：真实发力快速上升，回落和噪声慢速平滑。
         * 这样比统一加大平滑更实时，也更稳定。
         */
        float envelopeSpeed =
            instantActivation > smoothedActivation
                ? sourceAttackSpeed
                : sourceReleaseSpeed;

        float smoothFactor = 1f - Mathf.Exp(
            -Mathf.Max(0.01f, envelopeSpeed) * updateInterval
        );

        smoothedActivation = Mathf.Lerp(
            smoothedActivation,
            instantActivation,
            smoothFactor
        );

        activation = smoothedActivation;

        float measuredRange = peakActivation - noise;

        /*
         * 防止很小的 ADC 噪声因为归一化而被错误放大到 1。
         * 当前系统输入为 OpenSignals 16-bit 原始量级。
         */
        if (measuredRange < minimumActivationRange)
            return 0f;

        float range = Mathf.Max(measuredRange, minimumActivationRange);
        float normalized = Mathf.Clamp01(activation / range);

        normalized = Mathf.InverseLerp(
            activationDeadZone,
            1f,
            normalized
        );

        normalized = Mathf.Pow(
            Mathf.Clamp01(normalized),
            Mathf.Max(0.2f, activationGamma)
        );

        return Mathf.Clamp01(normalized);
    }

    private float ApplySourceMedianFilter(
        float value,
        Queue<float> window
    )
    {
        int windowSize = Mathf.Clamp(sourceMedianWindowSize, 3, 9);

        if (windowSize % 2 == 0)
            windowSize += 1;

        window.Enqueue(value);

        while (window.Count > windowSize)
            window.Dequeue();

        List<float> values = new List<float>(window);
        values.Sort();

        return values[values.Count / 2];
    }

    /*
     * 左右先分别和自己的短期平均值比较。
     * 只有左右两侧都大幅增加，才允许进入左右差值比较。
     */
    private bool UpdateSimultaneousIncreaseGate(float valueL, float valueR)
    {
        int averageWindow = Mathf.Max(6, shortTermAverageWindow);
        bool baselineReady =
            shortTermWindowL.Count >= Mathf.Min(6, averageWindow) &&
            shortTermWindowR.Count >= Mathf.Min(6, averageWindow);

        shortMeanL = GetAverage(shortTermWindowL, valueL);
        shortMeanR = GetAverage(shortTermWindowR, valueR);

        riseL = Mathf.Max(0f, valueL - shortMeanL);
        riseR = Mathf.Max(0f, valueR - shortMeanR);

        if (!comparisonActive)
        {
            if (baselineReady &&
                riseL >= simultaneousRiseThreshold &&
                riseR >= simultaneousRiseThreshold)
            {
                simultaneousRiseTimer += updateInterval;

                if (simultaneousRiseTimer >= simultaneousRiseConfirmTime)
                {
                    comparisonActive = true;
                    comparisonReleaseTimer = comparisonReleaseDelay;
                    simultaneousRiseTimer = 0f;
                }
            }
            else
            {
                simultaneousRiseTimer = 0f;
            }

            /* 未进入比较时持续更新每一侧自己的短期基线。 */
            if (!comparisonActive)
            {
                AddLimitedWindow(shortTermWindowL, valueL, averageWindow);
                AddLimitedWindow(shortTermWindowR, valueR, averageWindow);
            }
        }
        else
        {
            /*
             * 比较期间冻结短期平均值，避免发力数据抬高基线。
             * 双侧增量消失后延迟退出，防止边界处闪烁。
             */
            float releaseThreshold =
                simultaneousRiseThreshold * comparisonReleaseRatio;

            if (riseL >= releaseThreshold && riseR >= releaseThreshold)
            {
                comparisonReleaseTimer = comparisonReleaseDelay;
            }
            else
            {
                comparisonReleaseTimer = Mathf.Max(
                    0f,
                    comparisonReleaseTimer - updateInterval
                );
            }

            if (comparisonReleaseTimer <= 0f)
            {
                comparisonActive = false;
                simultaneousRiseTimer = 0f;

                shortTermWindowL.Clear();
                shortTermWindowR.Clear();
                AddLimitedWindow(shortTermWindowL, valueL, averageWindow);
                AddLimitedWindow(shortTermWindowR, valueR, averageWindow);
            }
        }

        return comparisonActive;
    }

    private float GetAverage(Queue<float> window, float fallback)
    {
        if (window == null || window.Count == 0)
            return fallback;

        List<float> values = new List<float>(window);
        values.Sort();

        /*
         * 去掉两端异常值后再求平均。短期尖峰不会明显抬高基线，
         * 但仍然保留“与短期平均值比较”的核心逻辑。
         */
        int trimCount = values.Count >= 8 ? values.Count / 5 : 0;
        int start = trimCount;
        int end = values.Count - trimCount;
        float sum = 0f;

        for (int i = start; i < end; i++)
            sum += values[i];

        return sum / Mathf.Max(1, end - start);
    }

    private void AddLimitedWindow(
        Queue<float> window,
        float value,
        int maxCount
    )
    {
        window.Enqueue(value);

        while (window.Count > maxCount)
            window.Dequeue();
    }

    /*
     * 只有通过双侧同步增量门控后才会调用本函数。
     * 差值继续低通平滑并经过死区，避免左右比较阶段抖动。
     */
    private void UpdateBallSize(float actL, float actR)
    {
        float targetSizeL = normalSize;
        float targetSizeR = normalSize;

        float maxAct = Mathf.Max(actL, actR);

        float signedDifference = actL - actR;

        /*
         * 自适应差值滤波：变化小时强力平滑，真实差异突然出现时
         * 自动提高速度，减少视觉延迟。
         */
        float differenceChange = Mathf.Abs(
            signedDifference - smoothedSignedDifference
        );

        float fastResponse = Mathf.InverseLerp(
            balanceNoiseDeadZone,
            Mathf.Max(
                balanceNoiseDeadZone + 0.01f,
                differenceFastResponseThreshold
            ),
            differenceChange
        );

        float adaptiveDifferenceSpeed = Mathf.Lerp(
            differenceSlowSpeed,
            differenceFastSpeed,
            fastResponse
        );

        float differenceFollow = 1f - Mathf.Exp(
            -Mathf.Max(0.01f, adaptiveDifferenceSpeed) * updateInterval
        );

        smoothedSignedDifference = Mathf.Lerp(
            smoothedSignedDifference,
            signedDifference,
            differenceFollow
        );

        float filteredDifference = Mathf.Abs(smoothedSignedDifference);

        if (maxAct >= ballActivationThreshold &&
            filteredDifference > balanceNoiseDeadZone)
        {
            float switchThreshold = balanceNoiseDeadZone * 1.5f;

            if (dominantSide == 0)
                dominantSide = smoothedSignedDifference > 0f ? 1 : -1;
            else if (dominantSide > 0 &&
                     smoothedSignedDifference < -switchThreshold)
                dominantSide = -1;
            else if (dominantSide < 0 &&
                     smoothedSignedDifference > switchThreshold)
                dominantSide = 1;

            float t = Mathf.Clamp01(
                Mathf.InverseLerp(
                    balanceNoiseDeadZone,
                    Mathf.Max(
                        balanceNoiseDeadZone + 0.01f,
                        balanceDiffForMaxSize
                    ),
                    filteredDifference
                )
            );

            float enlargedSize = Mathf.Lerp(normalSize, maxSize, t);

            if (dominantSide > 0)
                targetSizeL = enlargedSize;
            else if (dominantSide < 0)
                targetSizeR = enlargedSize;
        }
        else
        {
            dominantSide = 0;
        }

        float followL = Mathf.Clamp01(
            (targetSizeL > currentSizeL ? growSpeed : shrinkSpeed) *
            updateInterval
        );

        float followR = Mathf.Clamp01(
            (targetSizeR > currentSizeR ? growSpeed : shrinkSpeed) *
            updateInterval
        );

        currentSizeL = Mathf.Lerp(currentSizeL, targetSizeL, followL);
        currentSizeR = Mathf.Lerp(currentSizeR, targetSizeR, followR);

        currentSizeL = Mathf.Clamp(currentSizeL, normalSize, maxSize);
        currentSizeR = Mathf.Clamp(currentSizeR, normalSize, maxSize);

        ApplyBallSizes();
    }

    private void ApplyBallSizes()
    {
        if (leftBall != null)
            leftBall.localScale = baseScaleL * currentSizeL;

        if (rightBall != null)
            rightBall.localScale = baseScaleR * currentSizeR;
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

        Renderer[] renderers = ball.GetComponentsInChildren<Renderer>(true);

        foreach (Renderer renderer in renderers)
        {
            // material creates an instance, so changing one ball does not
            // unexpectedly change the imported FBX material of the other.
            Material material = renderer.material;

            if (material.HasProperty("_Color"))
                material.SetColor("_Color", ballColor);

            if (material.HasProperty("_BaseColor"))
                material.SetColor("_BaseColor", ballColor);
        }
    }

    private void AddWindow(Queue<float> window, float value)
    {
        window.Enqueue(value);

        while (window.Count > Mathf.Max(30, adaptiveWindowSize))
            window.Dequeue();
    }

    private float GetPercentile(List<float> sortedValues, float percentile)
    {
        if (sortedValues == null || sortedValues.Count == 0)
            return 0f;

        percentile = Mathf.Clamp01(percentile);

        int index = Mathf.RoundToInt(
            (sortedValues.Count - 1) * percentile
        );

        return sortedValues[Mathf.Clamp(index, 0, sortedValues.Count - 1)];
    }

    private void OnDestroy()
    {
        if (emgReceiver != null)
            emgReceiver.StopReceiving();
    }
}