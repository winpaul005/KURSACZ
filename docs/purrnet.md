# PurrNet multiplayer in KURSACZ

## Run a session

1. Open [MultiplayerExample.unity](../Assets/Netcode/MultiplayerExample.unity) in Unity and enter Play Mode.
2. Click **Host**. This starts the server and connects the host's own player.
3. Launch a standalone build and click **Join** with `127.0.0.1` on the same machine. On a LAN, enter the host's LAN IP. The transport uses UDP port `5000`. Change **Server Port** on `UDPTransport` in both copies of the scene if you need a different port.
4. Press **Esc** to open the session menu and click **Disconnect** to leave. Disconnecting from the host instance also stops the server.

Use **WASD** and the mouse to move and look, **Shift** to sprint, **Space** to jump, and **C** to switch first- and third-person views. Aim at the cube and press **E** to pick it up or release it. Aim at the wrench and press **E** to equip it, then **G** to drop it.

## Native Unity menu

The menu is an in-game overlay drawn with Unity's built-in Immediate Mode GUI (IMGUI). Edit its layout and controls in `NetworkProcessor.OnGUI()`. It uses `GUILayout` for the address field, session buttons, and connection status. [NetworkProcessor.cs](../Assets/Netcode/NetworkProcessor.cs) · [Unity IMGUI manual](https://docs.unity.com/en-us/engine/6000.0/manual/uitoolkits/uielements/ui-imgui/guiscripting-guide)

| UI action | What the code does |
| --- | --- |
| **Host** | Sets the local client address to `127.0.0.1` and calls `NetworkManager.StartHost()`. |
| **Join** | Sets `UDPTransport.address` from the address field and calls `NetworkManager.StartClient()`. The button is enabled when the field contains a non-whitespace value. |
| **Connecting** | Keeps the menu visible with PurrNet's client connection state until `NetworkPlayer.TryGetLocal()` finds the local player. |
| **Esc** | Toggles the menu during a session. The cursor unlocks while the menu is open. `LocalPlayerView` pauses gameplay input through `AcceptsInput` and locks the cursor again when play resumes. |
| **Disconnect** | Calls `StopClient()` and, on the host, `StopServer()`. The Host and Join controls return once both sides are disconnected. |

## Scene setup

The **Multiplayer** GameObject holds `NetworkManager`, `UDPTransport`, `PlayerSpawner`, and `NetworkProcessor`. The manager uses the `ServerStrict` rules preset and a 30 Hz network tick rate. Both auto-start flags are set to **None**, so the menu starts the session. [PurrNet Network Manager](https://purrnet.dev/docs/systems-and-modules/network-manager)

- **Player prefab** — `PlayerSpawner` uses eight spawn points and creates a player-owned instance of [NetworkEngineer.prefab](../Assets/Netcode/NetworkEngineer.prefab). That prefab is registered in [ExampleNetworkPrefabs.asset](../Assets/Netcode/ExampleNetworkPrefabs.asset).
- **Camera** — The scene camera's `LocalPlayerView` references the **Multiplayer** GameObject's `NetworkProcessor` and binds to the player owned by the local client. [LocalPlayerView.cs](../Assets/player/LocalPlayerView.cs)
- **Props** — The scene's cube and wrench have `NetworkProp` and `NetworkTransform` components. Keep **Owner Auth** disabled on player and prop transforms so the server publishes their positions and rotations. [PurrNet Network Transform](https://purrnet.dev/docs/plug-n-play-components/network-transform)

## What goes over the network

- **Input** — The owning client submits move and look input plus sprint, jump, pickup, and drop. Remote clients send those inputs through `SendInput()`, a PurrNet `ServerRpc`, at up to 30 Hz. The host applies its own input directly. [NetworkPlayer.cs](../Assets/Netcode/NetworkPlayer.cs)
- **Simulation** — The server runs `PlayerMotor` and `PlayerCarry`, including pickup checks and Rigidbody physics. PurrNet replicates the resulting transforms. `SyncVar` fields replicate animation speed, grounded state, and whether the player is armed. [PurrNet SyncVar](https://purrnet.dev/docs/systems-and-modules/network-modules/sync-types/syncvar)
- **Equipment** — The wrench syncs its holder's `PlayerID`, so observing clients can display it at that player's hand. The server drops held items when a player despawns. [NetworkProp.cs](../Assets/Netcode/NetworkProp.cs)

## Verification

Two headless Unity players on localhost verified spawning, remote movement and jumping, cube carrying, wrench equip and drop, and player cleanup after disconnect. To exercise the menu and camera visually, run the session in two windowed instances.
