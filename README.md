# KURSACZ

## PurrNet multiplayer example

Open `Assets/Netcode/MultiplayerExample.unity` and enter Play Mode. Click **Host**.
Launch a standalone build as the second player, enter `127.0.0.1`, and click **Join**.
On another machine on the same LAN, enter the host's LAN IP instead. The example uses UDP port 5000.

Use **WASD** and the mouse to move and look, **Shift** to sprint, **Space** to jump,
and **C** to switch camera views. Aim at the cube or wrench and press **E** to pick it up.
Press **E** again to release the cube, or **G** to drop the wrench. Press **Esc** for the session menu.

The host runs movement, pickup checks, and prop physics. The original single-player scene is `Assets/scene_01.unity`.

See the [PurrNet setup and Unity menu guide](docs/purrnet.md) for scene wiring and input replication.

See the [lobby service setup](services/lobbies/README.md) to join a PurrNet server by lobby ID through an authenticated HTTPS API.

