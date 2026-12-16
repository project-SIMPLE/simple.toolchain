using System.Threading;
using UnityEditor;
using UnityEngine;

public class GAMAGeometryExportUI : EditorWindow
{
    public string ip = "localhost";
    public string port = "8080";
    public float GamaCRSCoefX = 1.0f;
    public float GamaCRSCoefY = 1.0f;
    public float GamaCRSOffsetX = 0.0f;
    public float GamaCRSOffsetY = 0.0f;

    private GameObject toExport;
    private bool isRunning = false;
    private string statusMessage = string.Empty;
    private CancellationTokenSource cts;

    private void OnDisable()
    {
        CancelCurrentOperation();
    }

    private void OnGUI()
    {
        GUILayout.Space(10);

        using (new EditorGUI.DisabledScope(isRunning))
        {
            toExport = (GameObject)EditorGUILayout.ObjectField("GameObject to export", toExport, typeof(GameObject), true);
            GUILayout.Space(6);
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
            using (new EditorGUI.DisabledScope(toExport == null))
            {
                if (GUILayout.Button("Export geometries"))
                {
                    StartExportAsync();
                }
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

    private async void StartExportAsync()
    {
        isRunning = true;
        cts = new CancellationTokenSource();
        statusMessage = "Starting export...";
        Repaint();

        try
        {
            var exporter = new GAMAGeometryExport();
            bool success = await exporter.ExportGeometriesAsync(
                toExport, ip, port, GamaCRSCoefX, GamaCRSCoefY, GamaCRSOffsetX, GamaCRSOffsetY,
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
