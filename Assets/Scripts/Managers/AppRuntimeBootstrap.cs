using UnityEngine;

public static class AppRuntimeBootstrap
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void EnsureAppRoot()
    {
        if (Object.FindAnyObjectByType<AppManager>() != null)
            return;

        var root = new GameObject("[App]");
        Object.DontDestroyOnLoad(root);
        root.AddComponent<AppManager>();
    }
}

