using UnityEngine.Networking;
using System.Collections.Generic;
using Kursacz.Player;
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
    public string url = "http://127.0.0.1:8082/api";
    public string GetJWTToken() => _jwtToken; 
    private string _jwtToken;
    public string GetRefreshToken() => _refreshToken; 
    private string _refreshToken;

    private sealed class SlotUpload
    {
        public SlotState Latest;
        public Action<string, SlotState> Confirm;
        public bool Closed;
    }

    private readonly Dictionary<string, SlotUpload> sessions = new();
    private readonly Dictionary<string, string> reports = new();
    private bool refreshing;
    private int loginGeneration;

    [Serializable]
    private sealed class Achievement
    {
        public string title;
        public string description;
        public bool unlocked;
    }

    [Serializable]
    private sealed class AchievementList
    {
        public Achievement[] items;
    }

    private readonly HashSet<string> unlocked = new();
    private readonly Queue<string> notifications = new();
    private bool achievementsLoaded;
    private bool checkingAchievements;
    private bool checkAgain;

    public bool TryGetUnlock(out string message) => notifications.TryDequeue(out message);

    private void CheckAchievements()
    {
        if (checkingAchievements)
        {
            checkAgain = true;
            return;
        }
        checkingAchievements = true;
        StartCoroutine(ReadAchievements(loginGeneration));
    }

    private IEnumerator ReadAchievements(int generation)
    {
        do
        {
            checkAgain = false;
            using var request = UnityWebRequest.Get(url.TrimEnd('/') + "/achievements");
            request.timeout = 6;
            request.SetRequestHeader("Authorization", "Bearer " + _jwtToken);
            yield return request.SendWebRequest();
            if (generation != loginGeneration)
                yield break;
            if (request.result != UnityWebRequest.Result.Success)
                continue;

            AchievementList list;
            try
            {
                // JsonUtility expects an object around the API's top-level array.
                list = JsonUtility.FromJson<AchievementList>("{\"items\":" + request.downloadHandler.text + "}");
            }
            catch (ArgumentException)
            {
                continue;
            }
            if (list?.items == null || list.items.Length == 0)
                continue;
            foreach (var item in list.items)
            {
                if (item != null && item.unlocked && !string.IsNullOrEmpty(item.title) &&
                    unlocked.Add(item.title) && achievementsLoaded)
                    notifications.Enqueue(item.title + "\n" + item.description);
            }
            achievementsLoaded = true;
        } while (checkAgain);
        checkingAchievements = false;
    }

    public void SendTelemetry(string session, string json)
    {
        if (!_isLoggedIn)
            return;
        bool pending = reports.ContainsKey(session);
        reports[session] = json;
        if (!pending)
            StartCoroutine(UploadTelemetry(session, loginGeneration));
    }

    private IEnumerator UploadTelemetry(string session, int generation)
    {
        string endpoint = url.TrimEnd('/') + "/telemetry/sessions/" + session;
        int failures = 0;
        while (generation == loginGeneration && reports.TryGetValue(session, out string json))
        {
            using var request = new UnityWebRequest(endpoint, "PUT");
            request.uploadHandler = new UploadHandlerRaw(System.Text.Encoding.UTF8.GetBytes(json));
            request.SetRequestHeader("Content-Type", "application/json");
            request.SetRequestHeader("Authorization", "Bearer " + _jwtToken);
            request.timeout = 5;
            yield return request.SendWebRequest();
            if (generation != loginGeneration)
                yield break;

            if (request.result == UnityWebRequest.Result.Success)
            {
                CheckAchievements();
                if (reports[session] == json)
                    break;
                failures = 0;
                continue;
            }
            if (++failures >= 3)
                break;
            if (request.responseCode == 401 && !string.IsNullOrEmpty(_refreshToken))
                yield return updateJwt(null);
            else
                yield return new WaitForSecondsRealtime(failures * 2f);
        }
        if (generation == loginGeneration)
            reports.Remove(session);
    }

    public void SyncSlots(string session, SlotState state, Action<string, SlotState> confirm)
    {
        if (sessions.TryGetValue(session, out var current))
        {
            current.Latest = state;
            return;
        }

        var upload = new SlotUpload { Latest = state, Confirm = confirm };
        sessions.Add(session, upload);
        StartCoroutine(UploadSlots(session, upload));
    }

    public void EndSlots(string session)
    {
        if (sessions.TryGetValue(session, out var upload))
            upload.Closed = true;
    }

    // Serialize writes per spawn and renew the temporary record during idle periods.
    private IEnumerator UploadSlots(string session, SlotUpload upload)
    {
        string endpoint = url.TrimEnd('/') + "/inventory/sessions/" + session;
        int failures = 0;
        while (true)
        {
            bool closing = upload.Closed;
            var state = upload.Latest;
            using var request = new UnityWebRequest(endpoint, closing ? "DELETE" : "PUT");
            request.downloadHandler = new DownloadHandlerBuffer();
            if (!closing)
            {
                request.uploadHandler = new UploadHandlerRaw(System.Text.Encoding.UTF8.GetBytes(JsonUtility.ToJson(state)));
                request.SetRequestHeader("Content-Type", "application/json");
            }
            request.timeout = 5;
            request.SetRequestHeader("Authorization", "Bearer " + _jwtToken);
            yield return request.SendWebRequest();

            if (request.result == UnityWebRequest.Result.Success)
            {
                if (closing)
                    break;

                failures = 0;
                SlotState saved = null;
                try
                {
                    saved = JsonUtility.FromJson<SlotState>(request.downloadHandler.text);
                }
                catch (ArgumentException)
                {
                    // A proxy can return an HTML page with status 200.
                }
                if (saved?.slots == null || saved.slots.Length != PlayerCarry.Capacity ||
                    saved.selected != state.selected || saved.revision != state.revision)
                {
                    upload.Confirm(session, null);
                    yield return new WaitForSecondsRealtime(2f);
                    continue;
                }

                upload.Confirm(session, saved);
                float renew = Time.unscaledTime + 30f;
                while (!upload.Closed && upload.Latest == state && Time.unscaledTime < renew)
                    yield return null;
                continue;
            }

            failures++;
            if (closing && failures >= 3)
                break;
            if (!closing)
                upload.Confirm(session, null);

            if (request.responseCode == 401 && !string.IsNullOrEmpty(_refreshToken) && failures % 3 == 1)
                yield return updateJwt(null);
            else
                yield return new WaitForSecondsRealtime(Mathf.Min(8, failures * 2));
        }
        sessions.Remove(session);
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
        if (_isLoggedIn)
            CheckAchievements();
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

    public IEnumerator updateJwt(string passwd)
    {
        if (refreshing)
        {
            while (refreshing)
                yield return null;
            yield break;
        }
        int generation = loginGeneration;
        var body = JsonUtility.ToJson(new kysDTO { refreshToken = _refreshToken });
        using var request = UnityWebRequest.Post(url.TrimEnd('/') + "/auth/refresh", body, "application/json");
        request.timeout = 10;

        refreshing = true;
        yield return request.SendWebRequest();
        refreshing = false;
        if (generation != loginGeneration)
            yield break;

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
        loginGeneration++;
        reports.Clear();
        unlocked.Clear();
        notifications.Clear();
        achievementsLoaded = checkingAchievements = checkAgain = false;
        _isLoggedIn = false;
        _jwtToken = "";
        _refreshToken = "";
    }
}
