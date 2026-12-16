using System.Threading;
using UnityEditor;
using UnityEngine;

public class GAMAGeometryLoaderUI : EditorWindow
{
    public string ip = "localhost";
    public string port = "8080";
    public float GamaCRSCoefX = 1.0f;
    public float GamaCRSCoefY = 1.0f;
    public float offsetYBackgroundGeom = 0.0f;
    public float GamaCRSOffsetX = 0.0f;
    public float GamaCRSOffsetY = 0.0f;

    private bool isRunning = false;
    private string statusMessage = string.Empty;
    private CancellationTokenSource cts;

    void OnDisable()
    {
        CancelCurrentOperation();
    }

    void OnGUI()
    {
        GUILayout.Space(10);
        EditorGUILayout.LabelField("Define the connection parameters", EditorStyles.wordWrappedLabel);
        GUILayout.Space(10);

        using (new EditorGUI.DisabledScope(isRunning))
        {
            ip = EditorGUILayout.TextField("IP:", ip);
            GUILayout.Space(6);
            port = EditorGUILayout.TextField("Port:", port);
            GUILayout.Space(6);
            GamaCRSCoefX = EditorGUILayout.FloatField("X-scaling:", GamaCRSCoefX);
            GUILayout.Space(6);
            GamaCRSCoefY = EditorGUILayout.FloatField("Z-scaling:", GamaCRSCoefY);
            GUILayout.Space(6);
            GamaCRSOffsetX = EditorGUILayout.FloatField("X-Offset:", GamaCRSOffsetX);
            GUILayout.Space(6);
            GamaCRSOffsetY = EditorGUILayout.FloatField("Z-Offset:", GamaCRSOffsetY);
            GUILayout.Space(6);
            offsetYBackgroundGeom = EditorGUILayout.FloatField("Y-Offset:", offsetYBackgroundGeom);
        }

        if (!string.IsNullOrEmpty(statusMessage))
        {
            GUILayout.Space(12);
            EditorGUILayout.HelpBox(statusMessage, isRunning ? MessageType.Info : MessageType.None);
        }

        GUILayout.Space(24);
        EditorGUILayout.BeginHorizontal();
        if (!isRunning)
        {
            if (GUILayout.Button("Import"))
            {
                StartImportAsync();
            }
            if (GUILayout.Button("Close"))
            {
                Close();
            }
        }
        else
        {
            if (GUILayout.Button("Cancel"))
            {
                CancelCurrentOperation();
            }
        }
        EditorGUILayout.EndHorizontal();
    }

    private async void StartImportAsync()
    {
        isRunning = true;
        cts = new CancellationTokenSource();
        statusMessage = "Starting import...";
        Repaint();

        try
        {
            var loader = new GAMAGeometryLoader();
            bool success = await loader.GenerateGeometriesAsync(
                ip, port, GamaCRSCoefX, GamaCRSCoefY, GamaCRSOffsetX, GamaCRSOffsetY, offsetYBackgroundGeom,
                cts.Token,
                msg =>
                {
                    statusMessage = msg;
                    Repaint();
                });

            if (success)
            {
                Close();
            }
        }
        finally
        {
            isRunning = false;
            cts?.Dispose();
            cts = null;
            Repaint();
        }
    }

    private void CancelCurrentOperation()
    {
        if (cts != null && !cts.IsCancellationRequested)
        {
            cts.Cancel();
        }
    }
}
