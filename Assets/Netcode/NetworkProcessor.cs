using PurrNet;
using PurrNet.Transports;
using MoonSharp.Interpreter;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Kursacz.Netcode
{
    [RequireComponent(typeof(NetworkManager), typeof(PurrTransport), typeof(APIBridge))]
    public sealed class NetworkProcessor : MonoBehaviour
    {
        private NetworkManager manager;
        private PurrTransport relay;
        private APIBridge apiBridge;
        private string roomName = "";
        private bool accountBusy;
        private string accountStatus = "";
        private bool lobbyBusy;
        private string lobbyTicket;
        private string lobbyStatus = "";
        private float nextLobbyRenewal;
        private string loginUI = "";
        private string passwdUI = "";
        private bool showMenu = true;
        private bool wasRunning;
        private string unlockMessage;
        private float unlockUntil;
        private GUIStyle unlockStyle;
        private Script newsScript;
        private DynValue nextHeadline;
        private string headline;
        private float nextNewsTime;
        private GUIStyle newsStyle;

        private void Awake()
        {
            manager = GetComponent<NetworkManager>();
            relay = GetComponent<PurrTransport>();
            apiBridge = GetComponent<APIBridge>();
            Application.runInBackground = true;
        }

        private void Start()
        {
            var source = Resources.Load<TextAsset>("Kursacz/News.lua");
            if (!source)
                return;

            try
            {
                newsScript = new Script(CoreModules.Math);
                nextHeadline = newsScript.DoString(source.text, codeFriendlyName: "News.lua");
                if (nextHeadline.Type != DataType.Function)
                    nextHeadline = null;
            }
            catch (InterpreterException error)
            {
                Debug.LogWarning(error.Message);
            }
        }

        private void UpdateNews()
        {
            if (nextHeadline == null || Time.unscaledTime < nextNewsTime)
                return;
            try
            {
                headline = newsScript.Call(nextHeadline).String;
                nextNewsTime = Time.unscaledTime + 12f;
            }
            catch (InterpreterException error)
            {
                nextHeadline = null;
                Debug.LogWarning(error.Message);
            }
        }

        private bool Running => manager.clientState != ConnectionState.Disconnected
            || manager.serverState != ConnectionState.Disconnected;

        public bool AcceptsInput => !showMenu;

        private void Update()
        {
            if (!apiBridge.isLoggedIn())
                unlockMessage = null;
            else if (Time.unscaledTime >= unlockUntil && apiBridge.TryGetUnlock(out var message))
            {
                unlockMessage = message;
                unlockUntil = Time.unscaledTime + 5f;
            }

            if (wasRunning && !Running)
            {
                showMenu = true;
            }
            wasRunning = Running;

            if (lobbyTicket != null && !lobbyBusy)
            {
                if (!Running)
                    UpdateMembership(leave: true);
                else if (Time.unscaledTime >= nextLobbyRenewal)
                    UpdateMembership(leave: false);
            }

            if (Running && Keyboard.current?.escapeKey.wasPressedThisFrame == true)
                showMenu = !showMenu;

            if (showMenu || !NetworkPlayer.TryGetLocal(out _))
            {
                UpdateNews();
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }
        }

        private void OnGUI()
        {
            if (unlockMessage != null && Time.unscaledTime < unlockUntil)
            {
                unlockStyle ??= new GUIStyle(GUI.skin.box) { wordWrap = true, alignment = TextAnchor.MiddleCenter };
                float width = Mathf.Min(340f, Screen.width - 32f);
                GUI.Box(new Rect((Screen.width - width) / 2f, 16, width, 76),
                    "Achievement unlocked\n" + unlockMessage, unlockStyle);
            }
            if (!showMenu && NetworkPlayer.TryGetLocal(out var player) && player)
            {
                return;
            }

            GUILayout.BeginArea(new Rect(16, 16, 300, 240), GUI.skin.box);
            GUILayout.Label("KURSACZ Multiplayer");
            if(apiBridge.isLoggedIn())
            {
                GUI.enabled = !lobbyBusy && !Running;
                if(GUILayout.Button("Logout"))
                {
                    apiBridge.Logout();
                }
                GUI.enabled = true;
            }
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
                if(apiBridge.isLoggedIn())
                {
                    GUILayout.Label("Room name");
                    roomName = GUILayout.TextField(roomName, 64);
                    GUI.enabled = !lobbyBusy && lobbyTicket == null && !string.IsNullOrWhiteSpace(roomName);
                    if (GUILayout.Button("Host"))
                        EnterLobby(host: true);

                    if (GUILayout.Button("Join"))
                        EnterLobby(host: false);

                    GUI.enabled = true;
                    GUILayout.Label(lobbyStatus);
                }
                else
                {
                    GUILayout.Label("Username");
                    GUI.enabled = !accountBusy;
                    loginUI = GUILayout.TextField(loginUI, 255);
                    GUILayout.Label("Password");
                    passwdUI = GUILayout.PasswordField(passwdUI, '-', 255);
                    GUI.enabled = !accountBusy && !string.IsNullOrWhiteSpace(loginUI) && passwdUI.Length > 0;
                    var credentials = new AuthDTO { name = loginUI.Trim(), password = passwdUI };
                    if (GUILayout.Button("Login"))
                    {
                        accountBusy = true;
                        accountStatus = "Logging in…";
                        StartCoroutine(apiBridge.authHttp(credentials, FinishAccountRequest));
                    }
                    GUI.enabled = GUI.enabled && !accountBusy;
                    if (GUILayout.Button("Register"))
                    {
                        accountBusy = true;
                        accountStatus = "Registering…";
                        StartCoroutine(apiBridge.registerHTTP(credentials, FinishAccountRequest));
                    }
                    GUI.enabled = true;
                    GUILayout.Label(accountStatus);
                }

                GUI.enabled = true;
            }
            GUILayout.EndArea();
            if (!string.IsNullOrEmpty(headline))
            {
                newsStyle ??= new GUIStyle(GUI.skin.box) { wordWrap = true, alignment = TextAnchor.MiddleLeft };
                GUI.Box(new Rect(16, 264, 300, 70), "NEWS  •  " + headline, newsStyle);
            }
        }

        private void EnterLobby(bool host)
        {
            var room = roomName.Trim();
            lobbyBusy = true;
            lobbyStatus = "Connecting…";
            StartCoroutine(apiBridge.EnterLobby(room, host, (ticket, error) =>
            {
                lobbyBusy = false;
                if (string.IsNullOrEmpty(ticket))
                {
                    lobbyStatus = error;
                    return;
                }

                lobbyTicket = ticket;
                nextLobbyRenewal = Time.unscaledTime + 20;
                relay.roomName = room;
                relay.masterServer = apiBridge.RelayUrl + ticket + "/";
                lobbyStatus = "";
                showMenu = false;
                if (host)
                    manager.StartHost();
                else
                    manager.StartClient();
            }));
        }

        private void UpdateMembership(bool leave)
        {
            lobbyBusy = true;
            StartCoroutine(apiBridge.UpdateLobby(lobbyTicket, leave, success =>
            {
                lobbyBusy = false;
                if (leave)
                {
                    lobbyTicket = null;
                    return;
                }
                if (success)
                {
                    nextLobbyRenewal = Time.unscaledTime + 20;
                    return;
                }

                lobbyStatus = "Lobby connection lost.";
                if (manager.clientState != ConnectionState.Disconnected)
                    manager.StopClient();
                if (manager.serverState != ConnectionState.Disconnected)
                    manager.StopServer();
            }));
        }

        private void FinishAccountRequest(string message)
        {
            accountBusy = false;
            accountStatus = message;
            if (apiBridge.isLoggedIn())
                passwdUI = "";
        }
    }
}
