using Kursacz.Player;
using PurrNet;
using UnityEngine;

namespace Kursacz.Netcode
{
    [RequireComponent(typeof(PlayerMotor), typeof(PlayerCarry))]
    public sealed class NetworkPlayer : PlayerIdentity<NetworkPlayer>
    {
        private readonly SyncVar<float> speed = new(sendIntervalInSeconds: 0.05f);
        private readonly SyncVar<bool> grounded = new();
        private readonly SyncVar<bool> armed = new();
        private readonly SyncVar<bool> flashlightOn = new();
        private readonly SyncVar<float> flashlightPitch = new(sendIntervalInSeconds: 0.05f);
        private PlayerFlashlight flashlight;
        [System.Serializable]
        private sealed class TelemetrySnapshot
        {
            public int revision;
            public PlayerStats stats = new();
        }

        private TelemetrySnapshot telemetry;
        private string telemetrySession;
        private float nextReport;
        private APIBridge hostBridge;
        private readonly SyncVar<string> inventory = new("");
        private string submitted;
        private SlotState acknowledged;
        private SlotState predicted;
        private float pendingSince = float.PositiveInfinity;
        private string inventorySession;
        private int publishedRevision = -1;
        private int pendingSlot = -1;
        private APIBridge bridge;
        public string Inventory => inventory.value;
        public bool InventoryPending => Time.unscaledTime - pendingSince > 0.6f;
        public SlotState DisplaySlots => acknowledged ?? predicted;
        private PlayerMotor motor;
        private PlayerCarry carry;
        private CharacterController capsule;
        private Vector2 move;
        private float yaw;
        private float pitch;
        private float lastInputTime;
        private float nextSendTime;
        private bool sprint;
        private bool jump;
        private bool use;
        private bool useHeld;
        private bool cancelUse;
        private readonly SyncVar<float> swapProgress = new(sendIntervalInSeconds: 0.05f);
        public float SwapProgress => swapProgress.value;
        private bool drop;
        private bool attack;
        private bool sendAttack;
        private bool sendJump;
        private bool sendUse;
        private bool sendDrop;

        public bool Grounded => isServer ? capsule.isGrounded : grounded.value;
        public bool FlashlightOn => flashlightOn.value;

        private void Awake()
        {
            flashlight = GetComponent<PlayerFlashlight>();
            motor = GetComponent<PlayerMotor>();
            carry = GetComponent<PlayerCarry>();
            capsule = GetComponent<CharacterController>();
            yaw = transform.eulerAngles.y;
        }

        protected override void OnSpawned(bool asServer)
        {
            base.OnSpawned(asServer);
            if (!asServer)
                return;
            telemetry = new TelemetrySnapshot();
            telemetrySession = System.Guid.NewGuid().ToString("N");
            motor.Stats = carry.Stats = telemetry.stats;
            nextReport = Time.unscaledTime;
        }

        private void ReportTelemetry()
        {
            if (!owner.HasValue)
                return;
            telemetry.revision++;
            string json = JsonUtility.ToJson(telemetry);
            if (isOwner)
            {
                hostBridge = networkManager.GetComponent<APIBridge>();
                hostBridge.SendTelemetry(telemetrySession, json);
            }
            else
                ReportToOwner(owner.Value, telemetrySession, json);
            nextReport = Time.unscaledTime + 5f;
        }

        [TargetRpc]
        private void ReportToOwner(PlayerID target, string session, string json)
        {
            if (isOwner)
                networkManager.GetComponent<APIBridge>().SendTelemetry(session, json);
        }

        public void SubmitInput(Vector2 movement, float lookYaw, float lookPitch, bool run,
            bool jumpPressed, bool usePressed, bool dropPressed, bool held, bool cancel, bool attackPressed)
        {
            if (!isOwner || !IsSpawned(false))
                return;

            sendAttack |= attackPressed;
            sendJump |= jumpPressed;
            sendUse |= usePressed;
            sendDrop |= dropPressed;
            if (isServer)
                StoreInput(movement, lookYaw, lookPitch, run, sendJump, sendUse, sendDrop, held, cancel, sendAttack);
            else
            {
                if (Time.unscaledTime < nextSendTime)
                    return;

                nextSendTime = Time.unscaledTime + 1f / 30f;
                SendInput(movement, lookYaw, lookPitch, run, sendJump, sendUse, sendDrop, held, cancel, sendAttack);
            }

            sendAttack = sendJump = sendUse = sendDrop = false;
        }

        [ServerRpc]
        private void SendInput(Vector2 movement, float lookYaw, float lookPitch, bool run,
            bool jumpPressed, bool usePressed, bool dropPressed, bool held, bool cancel, bool attackPressed)
        {
            StoreInput(movement, lookYaw, lookPitch, run, jumpPressed, usePressed, dropPressed, held, cancel, attackPressed);
        }

        private void StoreInput(Vector2 movement, float lookYaw, float lookPitch, bool run,
            bool jumpPressed, bool usePressed, bool dropPressed, bool held, bool cancel, bool attackPressed)
        {
            if (!float.IsFinite(movement.x) || !float.IsFinite(movement.y)
                || !float.IsFinite(lookYaw) || !float.IsFinite(lookPitch))
                return;

            move = new Vector2(Mathf.Clamp(movement.x, -1f, 1f), Mathf.Clamp(movement.y, -1f, 1f));
            yaw = Mathf.Repeat(lookYaw, 360f);
            pitch = Mathf.Clamp(lookPitch, -85f, 85f);
            sprint = run;
            attack |= attackPressed;
            jump |= jumpPressed;
            use |= usePressed;
            useHeld = held;
            cancelUse |= cancel;
            drop |= dropPressed;
            lastInputTime = Time.unscaledTime;
        }

        public void SelectSlot(int slot)
        {
            if (!isOwner || !IsSpawned(false))
                return;
            if (isServer)
                pendingSlot = slot;
            else
                SelectSlotServer(slot);
        }

        [ServerRpc(requireOwnership: true)]
        private void SelectSlotServer(int slot)
        {
            if (slot >= 0 && slot < PlayerCarry.Capacity)
                pendingSlot = slot;
        }

        private void PublishInventory()
        {
            if (publishedRevision == carry.Revision)
                return;

            publishedRevision = carry.Revision;
            inventory.value = JsonUtility.ToJson(new SlotState(carry));
        }

        // Only the owning client has its account credentials. Physics stays on the host.
        private void SyncLocalInventory()
        {
            if (!isOwner || string.IsNullOrEmpty(inventory.value) || inventory.value == submitted)
                return;

            if (inventorySession == null)
            {
                inventorySession = System.Guid.NewGuid().ToString("N");
                bridge = networkManager.GetComponent<APIBridge>();
            }

            submitted = inventory.value;
            acknowledged = null;
            pendingSince = Time.unscaledTime;
            predicted = JsonUtility.FromJson<SlotState>(submitted);
            bridge.SyncSlots(inventorySession, predicted, ConfirmInventory);
        }

        private void ConfirmInventory(string session, SlotState saved)
        {
            if (!this || session != inventorySession || submitted != inventory.value)
                return;

            if (saved == null)
            {
                if (float.IsPositiveInfinity(pendingSince))
                    pendingSince = Time.unscaledTime;
                return;
            }

            if (saved.revision == predicted.revision)
            {
                acknowledged = saved;
                pendingSince = float.PositiveInfinity;
            }
        }

        public void ToggleFlashlight()
        {
            if (!isOwner || !IsSpawned(false))
                return;

            if (isServer)
                ApplyFlashlightToggle();
            else
                ToggleFlashlightServer();
        }

        [ServerRpc(requireOwnership: true)]
        private void ToggleFlashlightServer() => ApplyFlashlightToggle();

        private void ApplyFlashlightToggle()
        {
            flashlightOn.value = !flashlightOn.value && flashlight.Charge > 0f;
            if (flashlightOn.value && telemetry != null)
                telemetry.stats.flashlightActivations++;
        }

        private void LateUpdate()
        {
            if (!IsSpawned(false) || isOwner)
                return;

            flashlight.SetPower(flashlightOn.value);
            if (flashlightOn.value)
            {
                float angle = isServer ? pitch : flashlightPitch.value;
                flashlight.Aim(transform.position + Vector3.up * LocalPlayerView.DefaultEyeHeight,
                    transform.rotation * Quaternion.Euler(angle, 0f, 0f));
            }
        }

        private void FixedUpdate()
        {
            if (!IsSpawned(true))
                return;

            if (Time.unscaledTime - lastInputTime > 0.35f)
            {
                move = Vector2.zero;
                cancelUse = true;
                useHeld = false;
                attack = jump = use = drop = false;
            }

            motor.Simulate(move, yaw, sprint, jump, Time.fixedDeltaTime);
            carry.SetAim(transform.position + Vector3.up * LocalPlayerView.DefaultEyeHeight,
                Quaternion.Euler(pitch, yaw, 0f) * Vector3.forward);
            if (pendingSlot >= 0)
            {
                carry.SelectSlot(pendingSlot);
                pendingSlot = -1;
            }

            if (drop || cancelUse)
            {
                carry.CancelUse();
                if (drop)
                    carry.DropEquipment();
            }
            else
                carry.Interact(use, useHeld, Time.fixedDeltaTime);

            carry.TickSwing(attack && !drop && !cancelUse);
            cancelUse = false;
            swapProgress.value = carry.SwapProgress;
            if (flashlightOn.value)
            {
                float before = flashlight.Charge;
                carry.DrainLight(Time.fixedDeltaTime);
                telemetry.stats.flashlightSeconds += Time.fixedDeltaTime;
                telemetry.stats.chargeUsed += before - flashlight.Charge;
                if (flashlight.Charge <= 0f)
                    flashlightOn.value = false;
            }

            speed.value = motor.AnimationSpeed;
            grounded.value = capsule.isGrounded;
            armed.value = carry.HasEquipment;
            PublishInventory();
            if (Time.unscaledTime >= nextReport)
                ReportTelemetry();
            if (flashlightOn.value)
                flashlightPitch.value = pitch;
            attack = jump = use = drop = false;
        }

        private void Update()
        {
            if (IsSpawned(false))
                SyncLocalInventory();
            if (IsSpawned(false) && !isServer)
            {
                motor.AnimationSpeed = speed.value;
                carry.SetArmed(armed.value);
            }
        }

        protected override void OnDespawned(bool asServer)
        {
            if (asServer)
            {
                if (hostBridge && telemetry != null)
                {
                    telemetry.revision++;
                    hostBridge.SendTelemetry(telemetrySession, JsonUtility.ToJson(telemetry));
                }
                hostBridge = null;
                telemetry = null;
                motor.Stats = carry.Stats = null;
                carry.Drop();
                flashlight.Exchange(100f);
                flashlightOn.value = false;
                swapProgress.value = 0f;
                publishedRevision = pendingSlot = -1;
            }
            if (!asServer && bridge && inventorySession != null)
            {
                bridge.EndSlots(inventorySession);
                inventorySession = submitted = null;
                predicted = null;
                acknowledged = null;
                pendingSince = float.PositiveInfinity;
            }
            flashlight.SetPower(false);
            base.OnDespawned(asServer);
        }
    }
}
