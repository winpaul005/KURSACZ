using System;
using System.Collections;
using System.Text.RegularExpressions;
using PurrNet;
using PurrNet.Transports;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Networking;

namespace Kursacz.Netcode
{
    [RequireComponent(typeof(NetworkManager), typeof(UDPTransport))]
    public sealed class NetworkProcessor : MonoBehaviour
    {
        [SerializeField] private string lobbyServiceUrl;

        private NetworkManager manager;
        private UDPTransport udp;
        private string address = "127.0.0.1";
        private ushort directPort;
        private string lobbyId = "";
        private string lobbyAccessToken;
        private string lobbyStatus;
        private bool joiningLobby;
        private bool showMenu = true;
        private bool wasRunning;

        [Serializable]
        private sealed class LobbyEndpoint
        {
            public string host;
            public int port;
        }

        private void Awake()
        {
            manager = GetComponent<NetworkManager>();
            udp = GetComponent<UDPTransport>();
            directPort = udp.serverPort;
            Application.runInBackground = true;
        }

        public void SetLobbyAccessToken(string accessToken)
        {
            lobbyAccessToken = accessToken;
        }

        private bool Running => manager.clientState != ConnectionState.Disconnected
            || manager.serverState != ConnectionState.Disconnected;

        public bool AcceptsInput => !showMenu;

        private void Update()
        {
            if (wasRunning && !Running)
                showMenu = true;
            wasRunning = Running;

            if (Running && Keyboard.current?.escapeKey.wasPressedThisFrame == true)
                showMenu = !showMenu;

            if (showMenu || !NetworkPlayer.TryGetLocal(out _))
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }
        }

        private void OnGUI()
        {
            if (!showMenu && NetworkPlayer.TryGetLocal(out _))
                return;

            bool lobbiesEnabled = !string.IsNullOrWhiteSpace(lobbyServiceUrl);
            float menuHeight = lobbiesEnabled && !Running ? 270 : 145;
            GUILayout.BeginArea(new Rect(16, 16, 260, menuHeight), GUI.skin.box);
            GUILayout.Label($"KURSACZ Multiplayer   ·   UDP {udp.serverPort}");
            if (Running)
            {
                GUILayout.Label(NetworkPlayer.TryGetLocal(out _) ? "Connected" : manager.clientState.ToString());
                if (GUILayout.Button("Disconnect"))
                {
                    if (manager.clientState != ConnectionState.Disconnected)
                        manager.StopClient();
                    if (manager.serverState != ConnectionState.Disconnected)
                        manager.StopServer();
                }
            }
            else
            {
                GUI.enabled = !joiningLobby;
                address = GUILayout.TextField(address, 255);
                if (GUILayout.Button("Host"))
                {
                    udp.address = "127.0.0.1";
                    udp.serverPort = directPort;
                    manager.StartHost();
                    showMenu = false;
                }

                GUI.enabled = !joiningLobby && !string.IsNullOrWhiteSpace(address);
                if (GUILayout.Button("Join"))
                {
                    Connect(address.Trim(), directPort);
                }

                if (lobbiesEnabled && !Running)
                {
                    GUI.enabled = !joiningLobby;
                    GUILayout.Label("Lobby ID");
                    lobbyId = GUILayout.TextField(lobbyId, 64);
                    bool signedIn = !string.IsNullOrWhiteSpace(lobbyAccessToken);
                    GUI.enabled = !joiningLobby && signedIn
                        && Regex.IsMatch(lobbyId.Trim(), @"\A[a-z0-9][a-z0-9-]{0,63}\z");
                    if (GUILayout.Button("Join lobby"))
                        StartCoroutine(ResolveLobby(lobbyId.Trim()));

                    GUI.enabled = true;
                    if (!signedIn)
                        GUILayout.Label("Sign in to join a lobby.");
                    else if (!string.IsNullOrEmpty(lobbyStatus))
                        GUILayout.Label(lobbyStatus);
                }
                GUI.enabled = true;
            }
            GUILayout.EndArea();
        }

        private IEnumerator ResolveLobby(string id)
        {
            if (!Uri.TryCreate(lobbyServiceUrl.Trim(), UriKind.Absolute, out var baseUri)
                || baseUri.Scheme != Uri.UriSchemeHttps || string.IsNullOrEmpty(baseUri.Host)
                || !string.IsNullOrEmpty(baseUri.Query) || !string.IsNullOrEmpty(baseUri.Fragment)
                || !string.IsNullOrEmpty(baseUri.UserInfo))
            {
                lobbyStatus = "Configure an HTTPS lobby service URL.";
                yield break;
            }

            joiningLobby = true;
            lobbyStatus = "Looking up lobby…";
            string accessToken = lobbyAccessToken;
            try
            {
                using var request = UnityWebRequest.Get($"{baseUri.AbsoluteUri.TrimEnd('/')}/v1/lobbies/{id}");
                request.timeout = 10;
                request.redirectLimit = 0;
                request.SetRequestHeader("Authorization", $"Bearer {accessToken}");
                yield return request.SendWebRequest();

                if (!string.Equals(accessToken, lobbyAccessToken, StringComparison.Ordinal))
                {
                    lobbyStatus = "Session changed. Try joining again.";
                    yield break;
                }

                if (request.result != UnityWebRequest.Result.Success)
                {
                    lobbyStatus = request.responseCode switch
                    {
                        401 => "Session expired or invalid. Sign in again.",
                        404 => "Lobby not found.",
                        _ => "Could not reach the lobby service."
                    };
                    yield break;
                }

                LobbyEndpoint endpoint;
                try
                {
                    endpoint = JsonUtility.FromJson<LobbyEndpoint>(request.downloadHandler.text);
                }
                catch (ArgumentException)
                {
                    endpoint = null;
                }

                if (endpoint == null || string.IsNullOrWhiteSpace(endpoint.host)
                    || endpoint.port < 1 || endpoint.port > ushort.MaxValue)
                {
                    lobbyStatus = "Invalid lobby endpoint.";
                    yield break;
                }

                lobbyStatus = null;
                if (!Running)
                    Connect(endpoint.host, (ushort)endpoint.port);
            }
            finally
            {
                joiningLobby = false;
            }
        }

        private void Connect(string host, ushort port)
        {
            udp.address = host;
            udp.serverPort = port;
            manager.StartClient();
            showMenu = false;
        }
    }
}
