using System.Collections.Generic;
using System.Text;
using UnityEngine;

public class DebugOverlay : MonoBehaviour
{
    public TMPro.TextMeshProUGUI debugOverlay;
    public int maxLines = 20;

    private readonly object queueLock = new object();
    private readonly Queue<string> queue = new Queue<string>();
    private readonly StringBuilder builder = new StringBuilder(512);
    private volatile bool isDirty = false;

    void OnEnable()
    {
        Application.logMessageReceivedThreaded += HandleLog;
    }

    void OnDisable()
    {
        Application.logMessageReceivedThreaded -= HandleLog;
    }

    void HandleLog(string logString, string stackTrace, LogType type)
    {
        lock (queueLock)
        {
            while (queue.Count >= maxLines && maxLines > 0)
            {
                queue.Dequeue();
            }

            if (maxLines > 0)
            {
                queue.Enqueue(logString);
            }

            isDirty = true;
        }
    }

    void Update()
    {
        if (!isDirty || debugOverlay == null) return;

        lock (queueLock)
        {
            builder.Clear();
            builder.Append("Debug Logs\n\n");
            foreach (string st in queue)
            {
                builder.Append(st).Append('\n');
            }
            isDirty = false;
        }

        debugOverlay.text = builder.ToString();
    }
}
