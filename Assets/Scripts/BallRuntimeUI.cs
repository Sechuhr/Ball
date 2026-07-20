using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public static class BallRuntimeUI
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void CreateUI()
    {
        BallBalanceManager manager = Object.FindFirstObjectByType<BallBalanceManager>();

        if (manager == null)
            return;

        EnsureEventSystem();

        // The scene already contains the arm-style Start/Stop buttons. Bind
        // those buttons instead of creating a second UI layer on top of them.
        Button sceneStart = FindButton("Start");
        Button sceneStop = FindButton("Stop");

        if (sceneStart != null)
            sceneStart.onClick.AddListener(manager.StartPlay);

        if (sceneStop != null)
            sceneStop.onClick.AddListener(manager.StopPlay);

        if (sceneStart != null && sceneStop != null)
            return;

        if (GameObject.Find("EMG Runtime UI") != null)
            return;

        GameObject canvasObject = new GameObject(
            "EMG Runtime UI",
            typeof(Canvas),
            typeof(CanvasScaler),
            typeof(GraphicRaycaster)
        );

        Canvas canvas = canvasObject.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 100;

        CanvasScaler scaler = canvasObject.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;

        CreateButton(
            canvasObject.transform,
            "Start Button",
            "START",
            new Vector2(-120f, 70f),
            manager.StartPlay
        );

        CreateButton(
            canvasObject.transform,
            "Stop Button",
            "STOP",
            new Vector2(120f, 70f),
            manager.StopPlay
        );
    }

    private static Button FindButton(string objectName)
    {
        Button[] buttons = Object.FindObjectsByType<Button>(FindObjectsSortMode.None);

        foreach (Button button in buttons)
        {
            if (button.gameObject.name == objectName)
                return button;
        }

        return null;
    }

    private static void EnsureEventSystem()
    {
        if (Object.FindFirstObjectByType<EventSystem>() != null)
            return;

        new GameObject(
            "EventSystem",
            typeof(EventSystem),
            typeof(StandaloneInputModule)
        );
    }

    private static void CreateButton(
        Transform parent,
        string objectName,
        string label,
        Vector2 position,
        UnityEngine.Events.UnityAction action
    )
    {
        GameObject buttonObject = new GameObject(
            objectName,
            typeof(RectTransform),
            typeof(Image),
            typeof(Button)
        );

        buttonObject.transform.SetParent(parent, false);

        RectTransform rect = buttonObject.GetComponent<RectTransform>();
        rect.anchorMin = new Vector2(0.5f, 0f);
        rect.anchorMax = new Vector2(0.5f, 0f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = position;
        rect.sizeDelta = new Vector2(200f, 72f);

        Image image = buttonObject.GetComponent<Image>();
        image.color = new Color(0.15f, 0.15f, 0.15f, 0.92f);

        Button button = buttonObject.GetComponent<Button>();
        button.targetGraphic = image;
        button.onClick.AddListener(action);

        GameObject textObject = new GameObject(
            "Text",
            typeof(RectTransform),
            typeof(Text)
        );

        textObject.transform.SetParent(buttonObject.transform, false);

        RectTransform textRect = textObject.GetComponent<RectTransform>();
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = Vector2.zero;
        textRect.offsetMax = Vector2.zero;

        Text text = textObject.GetComponent<Text>();
        text.text = label;
        text.alignment = TextAnchor.MiddleCenter;
        text.font = Resources.GetBuiltinResource<Font>("Arial.ttf");
        text.fontSize = 30;
        text.fontStyle = FontStyle.Bold;
        text.color = Color.white;
    }
}
