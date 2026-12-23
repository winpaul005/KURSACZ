using PurrNet;
using PurrNet.Transports;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Kursacz.Netcode
{
    [RequireComponent(typeof(NetworkManager), typeof(UDPTransport),typeof(APIBridge))]
    public sealed class NetworkProcessor : MonoBehaviour
    {
        private NetworkManager manager;
        private UDPTransport udp;
        private APIBridge apiBridge;
        private string address = "127.0.0.1";
        private string loginUI = "username";
        private string passwdUI = "passwd";
        private bool showMenu = true;
        private bool wasRunning;

        private void Awake()
        {
            manager = GetComponent<NetworkManager>();
            udp = GetComponent<UDPTransport>();
            apiBridge = GetComponent<APIBridge>();
            Application.runInBackground = true;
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

            GUILayout.BeginArea(new Rect(16, 16, 260, 400), GUI.skin.box);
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
                if(apiBridge.isLoggedIn())
                {
                    address = GUILayout.TextField(address, 255);
                    if (GUILayout.Button("Host"))
                    {
                        udp.address = "127.0.0.1";
                        manager.StartHost();
                        showMenu = false;
                    }

                    GUI.enabled = !string.IsNullOrWhiteSpace(address);
                    if (GUILayout.Button("Join"))
                    {
                        udp.address = address.Trim();
                        manager.StartClient();
                        showMenu = false;
                    }                   
                }
                else
                {
                    loginUI = GUILayout.TextField(loginUI,255);
                    passwdUI = GUILayout.PasswordField(passwdUI,'-',255);
                    if(GUILayout.Button("Login"))
                    {
                        StartCoroutine(apiBridge.authHttp(new AuthDTO(){name = loginUI, password = passwdUI}));
                    }

                }

                GUI.enabled = true;
            }
            GUILayout.EndArea();
        }
    }
}
