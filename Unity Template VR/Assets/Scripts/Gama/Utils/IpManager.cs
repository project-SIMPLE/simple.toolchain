using System.Collections;
using System.Net;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

public class IpManager : MonoBehaviour
{
    [SerializeField] private double delay = 2000;

    private bool ready = false;
    private TextMeshProUGUI playerTextOutput;

    private static bool NotValid(string ip)
    {
        if (string.IsNullOrWhiteSpace(ip)) return true;
        if (ip.Equals("localhost", System.StringComparison.OrdinalIgnoreCase)) return false;
        return !IPAddress.TryParse(ip, out _);
    }

    void Start()
    {
        string ip = PlayerPrefs.GetString("IP");
        if (NotValid(ip))
            ip = "127.0.0.1";

        GameObject textObj = GameObject.FindGameObjectWithTag("textIP");
        if (textObj != null)
            playerTextOutput = textObj.GetComponentInChildren<TextMeshProUGUI>();

        if (playerTextOutput != null)
            playerTextOutput.text = ip;

        ready = false;
        StartCoroutine(EnableInputAfterDelay());

        PlayerPrefs.SetString("IP", ip);
        PlayerPrefs.Save();
    }

    private IEnumerator EnableInputAfterDelay()
    {
        yield return new WaitForSecondsRealtime((float)(delay / 1000.0));
        ready = true;
    }

    public void OnTriggerEnterBtn(Text text)
    {
        if (ready && text != null && playerTextOutput != null)
        {
            playerTextOutput.text += text.text;
        }
    }

    public void OnTriggerEnterValidate()
    {
        if (ready && playerTextOutput != null)
        {
            PlayerPrefs.SetString("IP", playerTextOutput.text);
            PlayerPrefs.Save();
            SceneManager.LoadScene("Startup Menu");
        }
    }

    public void OnTriggerEnterCancel()
    {
        if (ready)
        {
            SceneManager.LoadScene("Startup Menu");
        }
    }

    public void OnTriggerEnterDelete()
    {
        if (ready && playerTextOutput != null && playerTextOutput.text.Length > 0)
        {
            playerTextOutput.text = playerTextOutput.text.Substring(0, playerTextOutput.text.Length - 1);
        }
    }
}
