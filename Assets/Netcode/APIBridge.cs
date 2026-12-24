using UnityEngine.Networking;
using UnityEngine;
using System.Collections;
using System;

[Serializable]
public class kysDTO
{
    //keys keys keys o algo o algo
    public string jwtToken;
    public string accessToken;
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
    public IEnumerator authHttp(AuthDTO _auth, Action<string> onComplete)
    {
        using var request = UnityWebRequest.Post(url.TrimEnd('/') + "/auth",JsonUtility.ToJson(_auth), "application/json");
        request.timeout = 10;
        yield return request.SendWebRequest();

        if (request.result != UnityWebRequest.Result.Success)
        {
            onComplete("Login failed. Check your credentials or server connection.");
            yield break;
        }
        kysDTO keys = JsonUtility.FromJson<kysDTO>(request.downloadHandler.text);
        _jwtToken = keys.accessToken ?? keys.jwtToken;
        _refreshToken = keys.refreshToken;
        _isLoggedIn = !string.IsNullOrEmpty(_jwtToken);
        onComplete(_isLoggedIn ? "" : "Login returned no access token.");
    }

    public IEnumerator registerHTTP(AuthDTO credentials, Action<string> onComplete)
    {
        using var request = UnityWebRequest.Post(url.TrimEnd('/') + "/auth/register",
            JsonUtility.ToJson(credentials), "application/json");
        request.timeout = 12;
        yield return request.SendWebRequest();

        if (request.responseCode == 201)
            onComplete("Account created. Click Login.");
        else if (request.responseCode == 409)
            onComplete("Username already taken.");
        else
            onComplete("Registration failed. Check your details or server connection.");
    }

    [Serializable]
    private class LootRequest
    {
        public int box;
        public string ticket;
    }

    [Serializable]
    public class LootReward
    {
        public int id;
        public string name;
        public int quantity;
    }

    public IEnumerator OpenLootbox(int box, string ticket, Action<LootReward, string> onComplete)
    {
        var body = JsonUtility.ToJson(new LootRequest { box = box, ticket = ticket });
        for (int attempt = 0; attempt < 2; attempt++)
        {
            using var request = UnityWebRequest.Post(url.TrimEnd('/') + "/inventory/lootbox", body, "application/json");
            request.timeout = 10;
            request.SetRequestHeader("Authorization", "Bearer " + _jwtToken);
            yield return request.SendWebRequest();

            if (request.responseCode == 401 && attempt == 0 && !string.IsNullOrEmpty(_refreshToken))
            {
                yield return updateJwt(null);
                continue;
            }
            if (request.result == UnityWebRequest.Result.Success)
            {
                var prize = JsonUtility.FromJson<LootReward>(request.downloadHandler.text);
                if (prize != null && !string.IsNullOrEmpty(prize.name) && prize.quantity > 0)
                {
                    onComplete(prize, "");
                    yield break;
                }
            }
            onComplete(null, request.responseCode == 401 ? "Log in again." : "Could not open box. Retry.");
            yield break;
        }
    }

    public IEnumerator updateJwt(string passwd)
    {
        var body = JsonUtility.ToJson(new kysDTO { refreshToken = _refreshToken });
        using var request = UnityWebRequest.Post(url.TrimEnd('/') + "/auth/refresh", body, "application/json");
        request.timeout = 10;

        yield return request.SendWebRequest();

        if (request.result != UnityWebRequest.Result.Success)
        {
            Debug.LogError($"Request failed ({request.responseCode}): {request.error}");
            yield break;
        }
        kysDTO keys = JsonUtility.FromJson<kysDTO>(request.downloadHandler.text);
        _jwtToken = keys.accessToken ?? keys.jwtToken;
        _refreshToken = keys.refreshToken;
    }

    [Serializable]
    private class LobbyRequest
    {
        public string room;
        public bool host;
    }

    [Serializable]
    private class LobbyMembership
    {
        public string ticket;
    }

    public string RelayUrl => url.TrimEnd('/') + "/lobbies/relay/";

    public IEnumerator EnterLobby(string room, bool host, Action<string, string> onComplete)
    {
        var endpoint = url.TrimEnd('/') + "/lobbies/membership";
        var body = JsonUtility.ToJson(new LobbyRequest { room = room, host = host });
        for (int attempt = 0; attempt < 2; attempt++)
        {
            using var request = UnityWebRequest.Post(endpoint, body, "application/json");
            request.timeout = 10;
            request.SetRequestHeader("Authorization", "Bearer " + _jwtToken);
            yield return request.SendWebRequest();

            if (request.result == UnityWebRequest.Result.Success)
            {
                var membership = JsonUtility.FromJson<LobbyMembership>(request.downloadHandler.text);
                onComplete(membership?.ticket, "Could not read lobby membership.");
                yield break;
            }
            if (request.responseCode == 401 && attempt == 0 && !string.IsNullOrEmpty(_refreshToken))
            {
                yield return updateJwt(null);
                continue;
            }
            var message = request.downloadHandler.text?.Trim();
            onComplete(null, string.IsNullOrEmpty(message) ? "Lobby service unavailable." : message);
            yield break;
        }
    }

    public IEnumerator UpdateLobby(string ticket, bool leave, Action<bool> onComplete)
    {
        using var request = new UnityWebRequest(url.TrimEnd('/') + "/lobbies/membership", leave ? "DELETE" : "PUT");
        request.timeout = 10;
        request.SetRequestHeader("Authorization", "Bearer " + ticket);
        yield return request.SendWebRequest();
        onComplete(request.result == UnityWebRequest.Result.Success);
    }

    public void Logout()
    {
        _isLoggedIn = false;
        _jwtToken = "";
        _refreshToken = "";
    }
}
