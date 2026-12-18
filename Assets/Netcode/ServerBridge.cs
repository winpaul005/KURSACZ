using System.Collections;
using UnityEngine;
using UnityEngine.Networking;

public class ServerBridge : MonoBehaviour
{
    [Header("Network setup")]
    [SerializeField]
    private string APIUrl = "http://127.0.0.1";
    // Start is called once before the first execution of Update after the MonoBehaviour is created
    private IEnumerator Start()
    {
        //checking initial connection
        using var request= UnityWebRequest.Get(APIUrl);
        request.timeout = 10;
        yield return request.SendWebRequest();
        if (request.result == UnityWebRequest.Result.Success)
            Debug.Log(request.downloadHandler.text);
        else
            Debug.LogError($"{request.result} ({request.responseCode}): {request.error}");
    }

    // Update is called once per frame
    void Update()
    {
        
    }
}
