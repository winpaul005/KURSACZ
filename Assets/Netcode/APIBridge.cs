using UnityEngine.Networking;
using UnityEngine;
using System.Collections;
using System;

[Serializable]
public class kysDTO
{
    //keys keys keys o algo o algo
    public string jwtToken;
    public string refreshToken;
}
[Serializable]
public class AuthDTO
{
    //keys keys keys o algo o algo
    public string name;
    public string password;
}
public class APIBridge : MonoBehaviour
{
    public bool isLoggedIn() =>_isLoggedIn;
    private bool _isLoggedIn = false;
    public string url = "http://127.0.0.1:8082";
    public string GetJWTToken() => _jwtToken; 
    private string _jwtToken;
    public string GetRefreshToken() => _refreshToken; 
    private string _refreshToken;

    // Start is called once before the first execution of Update after the MonoBehaviour is created
    void Start()
    {
        
    }
    public IEnumerator authHttp(AuthDTO _auth)
    {
        using var request = UnityWebRequest.Post(url+"/auth",JsonUtility.ToJson(_auth), "application/json");
        request.timeout = 10;
        request.SetRequestHeader("Authorization", "Bearer "+_jwtToken);
        yield return request.SendWebRequest();

        if (request.result != UnityWebRequest.Result.Success)
        {
            Debug.LogError($"GET failed ({request.responseCode}): {request.error}");
            yield break;
        }
        kysDTO keys = JsonUtility.FromJson<kysDTO>(request.downloadHandler.text);
        _jwtToken = keys.jwtToken;
        _refreshToken = keys.refreshToken;
        _isLoggedIn = (request.result == UnityWebRequest.Result.Success);
        //result.Invoke(_isLoggedIn);
        yield return null;
    }
    public IEnumerator updateJwt(string passwd)
    {
        using var request = UnityWebRequest.Get(url+"/auth");
        request.timeout = 10;

        yield return request.SendWebRequest();

        if (request.result != UnityWebRequest.Result.Success)
        {
            Debug.LogError($"GET failed ({request.responseCode}): {request.error}");
            yield break;
        }
        kysDTO keys = JsonUtility.FromJson<kysDTO>(request.downloadHandler.text);
        _jwtToken = keys.jwtToken;
        _refreshToken = keys.refreshToken;
    }
    // Update is called once per frame
    void Update()
    {
        
    }
}
