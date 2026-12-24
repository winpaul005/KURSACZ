using PurrNet;
using PurrNet.Transports;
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
        private bool lootBusy;
        private readonly Vector3[] lootPositions = { new(-2.5f, 0, -6.5f), new(2.5f, 0, -6.5f) };
        private readonly bool[] opened = new bool[2];
        private int pendingBox = -1;
        private float lootMessageUntil;
        private string lootStatus = "";
        private string accountStatus = "";
        private bool lobbyBusy;
        private string lobbyTicket;
        private string lobbyStatus = "";
        private float nextLobbyRenewal;
        private string loginUI = "";
        private string passwdUI = "";
        private bool showMenu = true;
        private bool wasRunning;

        private void Awake()
        {
            manager = GetComponent<NetworkManager>();
            relay = GetComponent<PurrTransport>();
            apiBridge = GetComponent<APIBridge>();
            Application.runInBackground = true;
        }

        private void Start()
        {
            for (int i = 0; i < lootPositions.Length; i++)
            {
                var position = lootPositions[i];
                if (Physics.Raycast(position + Vector3.up * 4f, Vector3.down, out var floor, 8f,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                    position = floor.point;
                lootPositions[i] = position;
                var crate = new GameObject("Loot box " + (i + 1)).transform;
                crate.SetParent(transform, false);
                crate.position = position;
                var wood = new Color(0.35f, 0.18f, 0.07f);
                var gold = new Color(1f, 0.72f, 0.16f);
                AddCratePart(crate, new Vector3(0, .35f, 0), new Vector3(1, .7f, .8f), wood, true);
                AddCratePart(crate, new Vector3(0, .74f, 0), new Vector3(1.04f, .12f, .84f), gold, false);
                AddCratePart(crate, new Vector3(0, .4f, 0), new Vector3(.16f, .81f, .85f), gold, false);
            }
        }

        private static void AddCratePart(Transform crate, Vector3 offset, Vector3 size, Color color, bool solid)
        {
            var part = GameObject.CreatePrimitive(PrimitiveType.Cube);
            part.transform.SetParent(crate, false);
            part.transform.localPosition = offset;
            part.transform.localScale = size;
            part.GetComponent<Collider>().enabled = solid;
            var properties = new MaterialPropertyBlock();
            properties.SetColor("_BaseColor", color);
            properties.SetColor("_Color", color);
            part.GetComponent<Renderer>().SetPropertyBlock(properties);
        }

        private bool Running => manager.clientState != ConnectionState.Disconnected
            || manager.serverState != ConnectionState.Disconnected;

        public bool AcceptsInput => !showMenu;

        private void Update()
        {
            if (wasRunning && !Running)
            {
                showMenu = true;
                pendingBox = -1;
                lootBusy = false;
                lootStatus = "";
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

            if (!showMenu && apiBridge.isLoggedIn() && NetworkPlayer.TryGetLocal(out var player) && player)
            {
                int box = NearbyBox(player.transform.position);
                if (box >= 0 && !opened[box] && !lootBusy && !lobbyBusy && Keyboard.current?.fKey.wasPressedThisFrame == true)
                {
                    pendingBox = box;
                    lootBusy = true;
                    lootStatus = "Opening…";
                    lootMessageUntil = Time.unscaledTime + 5f;
                    player.RequestLootbox(box);
                }
                if (pendingBox >= 0 && Time.unscaledTime >= lootMessageUntil)
                    FinishLootbox("No response. Press F to retry.");
            }

            if (showMenu || !NetworkPlayer.TryGetLocal(out _))
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }
        }

        private void OnGUI()
        {
            if (!showMenu && NetworkPlayer.TryGetLocal(out var player) && player)
            {
                DrawLootPrompt(player.transform.position);
                return;
            }

            GUILayout.BeginArea(new Rect(16, 16, 300, 240), GUI.skin.box);
            GUILayout.Label("KURSACZ Multiplayer");
            if(apiBridge.isLoggedIn())
            {
                GUI.enabled = !lootBusy && !lobbyBusy;
                if(GUILayout.Button("Logout"))
                {
                    apiBridge.Logout();
                    lootStatus = "";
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
        }

        public bool IsNearLootbox(int box, Vector3 position)
        {
            return box >= 0 && box < lootPositions.Length &&
                (position - lootPositions[box]).sqrMagnitude <= 4f;
        }

        private int NearbyBox(Vector3 position)
        {
            for (int i = 0; i < lootPositions.Length; i++)
                if (IsNearLootbox(i, position))
                    return i;
            return -1;
        }

        private void DrawLootPrompt(Vector3 position)
        {
            if (!apiBridge.isLoggedIn())
                return;
            int box = NearbyBox(position);
            string message = lootBusy || Time.unscaledTime < lootMessageUntil ? lootStatus :
                box < 0 ? "" : opened[box] ? "Loot box opened" : "[F] Open loot box";
            if (message.Length > 0)
                GUI.Box(new Rect((Screen.width - 320) / 2f, Screen.height - 100, 320, 36), message);
        }

        public void OnLootboxChecked(int box, bool allowed)
        {
            if (box != pendingBox || !lootBusy)
                return;
            pendingBox = -1;
            if (!allowed)
            {
                FinishLootbox("Move closer to the box.");
                return;
            }
            string ticket = lobbyTicket;
            StartCoroutine(apiBridge.OpenLootbox(box, ticket, (prize, error) =>
            {
                if (ticket != lobbyTicket || !Running)
                    return;
                if (prize == null)
                {
                    FinishLootbox(error);
                    return;
                }
                opened[box] = true;
                FinishLootbox($"Got {prize.name}! Owned: {prize.quantity}");
            }));
        }

        private void FinishLootbox(string message)
        {
            pendingBox = -1;
            lootBusy = false;
            lootStatus = message;
            lootMessageUntil = Time.unscaledTime + 3f;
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
                System.Array.Clear(opened, 0, opened.Length);
                lootMessageUntil = 0;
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
