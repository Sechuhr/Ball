using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class BallBalanceManager : MonoBehaviour
{
    [Header("Balls")]
    public Transform leftBall;
    public Transform rightBall;

    [Header("CSV")]
    public TextAsset leftCsv;
    public TextAsset rightCsv;

    [Header("CSV Column")]
    public int valueColumnIndex = 1;

    [Header("Timing")]
    public float sampleRate = 1000f;
    public float updateInterval = 1f / 60f;

    [Header("EMG Processing")]
    public int adaptiveWindowSize = 900;

    [Range(0f, 1f)]
    public float baselinePercentile = 0.50f;

    [Range(0f, 1f)]
    public float noisePercentile = 0.15f;

    [Range(0f, 1f)]
    public float peakPercentile = 0.97f;

    [Header("Ball Size")]
    public float minSize = 0.6f;
    public float normalSize = 1.3f;
    public float maxSize = 1.8f;

    [Header("Balance Mapping")]
    public float ratioForMaxSize = 2.0f;
    public float sizeSmoothSpeed = 2.0f;

    [Header("Debug")]
    public bool debugPrint = true;
    public int printEveryNUpdates = 60;

    private readonly List<float> csvLeft = new List<float>();
    private readonly List<float> csvRight = new List<float>();

    private readonly Queue<float> rawWindowL = new Queue<float>();
    private readonly Queue<float> rawWindowR = new Queue<float>();

    private readonly Queue<float> actWindowL = new Queue<float>();
    private readonly Queue<float> actWindowR = new Queue<float>();

    private int csvIndex = 0;
    private int updateCount = 0;

    private float currentSizeL;
    private float currentSizeR;

    private Coroutine coroutine;

    void Start()
    {
        currentSizeL = normalSize;
        currentSizeR = normalSize;

        SetBallColor(leftBall);
        SetBallColor(rightBall);

        LoadCsv();
        StartPlay();
    }

    void LoadCsv()
    {
        csvLeft.Clear();
        csvRight.Clear();

        rawWindowL.Clear();
        rawWindowR.Clear();

        actWindowL.Clear();
        actWindowR.Clear();

        csvIndex = 0;
        updateCount = 0;

        LoadOne(leftCsv, csvLeft);
        LoadOne(rightCsv, csvRight);

        int minCount = Mathf.Min(csvLeft.Count, csvRight.Count);

        while (csvLeft.Count > minCount)
            csvLeft.RemoveAt(csvLeft.Count - 1);

        while (csvRight.Count > minCount)
            csvRight.RemoveAt(csvRight.Count - 1);

        Debug.Log("CSV loaded: " + minCount);
    }

    void LoadOne(TextAsset csv, List<float> target)
    {
        if (csv == null)
        {
            Debug.LogError("CSV missing.");
            return;
        }

        string[] lines = csv.text.Split('\n');

        foreach (string line in lines)
        {
            string l = line.Trim();

            if (string.IsNullOrEmpty(l))
                continue;

            string[] cols = l.Split(',');

            if (cols.Length <= valueColumnIndex)
                continue;

            if (float.TryParse(cols[valueColumnIndex].Trim(), out float v))
                target.Add(v);
        }
    }

    public void StartPlay()
    {
        if (coroutine != null)
            StopCoroutine(coroutine);

        coroutine = StartCoroutine(Play());
    }

    public void StopPlay()
    {
        if (coroutine != null)
            StopCoroutine(coroutine);

        coroutine = null;
    }

    IEnumerator Play()
    {
        if (csvLeft.Count == 0 || csvRight.Count == 0)
            yield break;

        WaitForSeconds wait = new WaitForSeconds(updateInterval);

        while (true)
        {
            int n = Mathf.Max(
                1,
                Mathf.RoundToInt(sampleRate * updateInterval)
            );

            float sumL = 0f;
            float sumR = 0f;

            for (int i = 0; i < n; i++)
            {
                sumL += csvLeft[csvIndex];
                sumR += csvRight[csvIndex];

                csvIndex++;

                if (csvIndex >= csvLeft.Count)
                    csvIndex = 0;
            }

            float rawL = sumL / n;
            float rawR = sumR / n;

            float actL = CalculateActivation(
                rawL,
                rawWindowL,
                actWindowL,
                out float peakL
            );

            float actR = CalculateActivation(
                rawR,
                rawWindowR,
                actWindowR,
                out float peakR
            );

            UpdateBallSize(actL, actR, peakL, peakR);

            if (debugPrint &&
                updateCount++ % Mathf.Max(1, printEveryNUpdates) == 0)
            {
                Debug.Log(
                    $"rawL={rawL:F2} rawR={rawR:F2} " +
                    $"actL={actL:F2} actR={actR:F2} " +
                    $"peakL={peakL:F2} peakR={peakR:F2} " +
                    $"sizeL={currentSizeL:F2} sizeR={currentSizeR:F2}"
                );
            }

            yield return wait;
        }
    }

    float CalculateActivation(
        float raw,
        Queue<float> rawWindow,
        Queue<float> actWindow,
        out float peakActivation
    )
    {
        AddWindow(rawWindow, raw);

        if (rawWindow.Count < 30)
        {
            peakActivation = 1f;
            return 0f;
        }

        List<float> rawValues = new List<float>(rawWindow);
        rawValues.Sort();

        float baseline = GetPercentile(
            rawValues,
            baselinePercentile
        );

        float rectified = Mathf.Abs(raw - baseline);

        AddWindow(actWindow, rectified);

        List<float> actValues = new List<float>(actWindow);
        actValues.Sort();

        float noise = GetPercentile(
            actValues,
            noisePercentile
        );

        peakActivation = GetPercentile(
            actValues,
            peakPercentile
        );

        float activation = Mathf.Max(
            0f,
            rectified - noise
        );

        return activation;
    }

    void UpdateBallSize(
        float actL,
        float actR,
        float peakL,
        float peakR
    )
    {
        float l = Mathf.Max(actL, 0f);
        float r = Mathf.Max(actR, 0f);

        float pL = Mathf.Max(peakL, 0.0001f);
        float pR = Mathf.Max(peakR, 0.0001f);

        // 纵向变化：每个球根据自己的 EMG 强度变大/变小
        float verticalL = Mathf.Clamp01(l / pL);
        float verticalR = Mathf.Clamp01(r / pR);

        float targetL = Mathf.Lerp(minSize, normalSize, verticalL);
        float targetR = Mathf.Lerp(minSize, normalSize, verticalR);

        // 横向对比：左右差异越大，强侧越接近 maxSize
        if (l > r)
        {
            float ratio = l / Mathf.Max(r, 0.0001f);

            float t = Mathf.InverseLerp(
                1f,
                ratioForMaxSize,
                ratio
            );

            t = Mathf.Clamp01(t);

            targetL = Mathf.Lerp(
                targetL,
                maxSize,
                t
            );
        }
        else if (r > l)
        {
            float ratio = r / Mathf.Max(l, 0.0001f);

            float t = Mathf.InverseLerp(
                1f,
                ratioForMaxSize,
                ratio
            );

            t = Mathf.Clamp01(t);

            targetR = Mathf.Lerp(
                targetR,
                maxSize,
                t
            );
        }

        float follow = Mathf.Clamp01(
            sizeSmoothSpeed * updateInterval
        );

        currentSizeL = Mathf.Lerp(
            currentSizeL,
            targetL,
            follow
        );

        currentSizeR = Mathf.Lerp(
            currentSizeR,
            targetR,
            follow
        );

        currentSizeL = Mathf.Clamp(
            currentSizeL,
            minSize,
            maxSize
        );

        currentSizeR = Mathf.Clamp(
            currentSizeR,
            minSize,
            maxSize
        );

        ApplyScale(leftBall, currentSizeL);
        ApplyScale(rightBall, currentSizeR);
    }

    void ApplyScale(Transform ball, float size)
    {
        if (ball == null)
            return;

        ball.localScale = Vector3.one * size;
    }

    void SetBallColor(Transform ball)
    {
        if (ball == null)
            return;

        Renderer[] renderers =
            ball.GetComponentsInChildren<Renderer>(true);

        Shader shader =
            Shader.Find("Universal Render Pipeline/Lit");

        if (shader == null)
            shader = Shader.Find("Standard");

        if (shader == null)
            shader = Shader.Find("Sprites/Default");

        foreach (Renderer renderer in renderers)
        {
            Material mat = new Material(shader);

            mat.color = Color.green;

            if (mat.HasProperty("_BaseColor"))
                mat.SetColor("_BaseColor", Color.green);

            if (mat.HasProperty("_Color"))
                mat.SetColor("_Color", Color.green);

            renderer.sharedMaterial = mat;
            renderer.material = mat;
        }
    }

    void AddWindow(
        Queue<float> window,
        float value
    )
    {
        window.Enqueue(value);

        while (window.Count > adaptiveWindowSize)
            window.Dequeue();
    }

    float GetPercentile(
        List<float> sortedValues,
        float percentile
    )
    {
        if (sortedValues == null ||
            sortedValues.Count == 0)
            return 0f;

        percentile = Mathf.Clamp01(percentile);

        int index = Mathf.RoundToInt(
            (sortedValues.Count - 1) * percentile
        );

        index = Mathf.Clamp(
            index,
            0,
            sortedValues.Count - 1
        );

        return sortedValues[index];
    }
}