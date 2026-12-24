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
        private bool drop;
        private bool sendJump;
        private bool sendUse;
        private bool sendDrop;

        public bool Grounded => isServer ? capsule.isGrounded : grounded.value;

        private void Awake()
        {
            motor = GetComponent<PlayerMotor>();
            carry = GetComponent<PlayerCarry>();
            capsule = GetComponent<CharacterController>();
            yaw = transform.eulerAngles.y;
        }

        public void SubmitInput(Vector2 movement, float lookYaw, float lookPitch, bool run,
            bool jumpPressed, bool usePressed, bool dropPressed)
        {
            if (!isOwner || !IsSpawned(false))
                return;

            sendJump |= jumpPressed;
            sendUse |= usePressed;
            sendDrop |= dropPressed;
            if (isServer)
                StoreInput(movement, lookYaw, lookPitch, run, sendJump, sendUse, sendDrop);
            else
            {
                if (Time.unscaledTime < nextSendTime)
                    return;

                nextSendTime = Time.unscaledTime + 1f / 30f;
                SendInput(movement, lookYaw, lookPitch, run, sendJump, sendUse, sendDrop);
            }

            sendJump = sendUse = sendDrop = false;
        }

        [ServerRpc]
        private void SendInput(Vector2 movement, float lookYaw, float lookPitch, bool run,
            bool jumpPressed, bool usePressed, bool dropPressed)
        {
            StoreInput(movement, lookYaw, lookPitch, run, jumpPressed, usePressed, dropPressed);
        }

        private void StoreInput(Vector2 movement, float lookYaw, float lookPitch, bool run,
            bool jumpPressed, bool usePressed, bool dropPressed)
        {
            if (!float.IsFinite(movement.x) || !float.IsFinite(movement.y)
                || !float.IsFinite(lookYaw) || !float.IsFinite(lookPitch))
                return;

            move = new Vector2(Mathf.Clamp(movement.x, -1f, 1f), Mathf.Clamp(movement.y, -1f, 1f));
            yaw = Mathf.Repeat(lookYaw, 360f);
            pitch = Mathf.Clamp(lookPitch, -85f, 85f);
            sprint = run;
            jump |= jumpPressed;
            use |= usePressed;
            drop |= dropPressed;
            lastInputTime = Time.unscaledTime;
        }

        public void RequestLootbox(int box)
        {
            if (!isOwner || !IsSpawned(false))
                return;
            if (isServer)
                CheckLootbox(box);
            else
                RequestLootboxServer(box);
        }

        [ServerRpc]
        private void RequestLootboxServer(int box)
        {
            CheckLootbox(box);
        }

        private void CheckLootbox(int box)
        {
            var lobby = networkManager.GetComponent<NetworkProcessor>();
            bool allowed = lobby.IsNearLootbox(box, transform.position);
            if (isOwner)
                lobby.OnLootboxChecked(box, allowed);
            else if (owner.HasValue)
                LootboxCheckedTarget(owner.Value, box, allowed);
        }

        [TargetRpc]
        private void LootboxCheckedTarget(PlayerID target, int box, bool allowed)
        {
            networkManager.GetComponent<NetworkProcessor>().OnLootboxChecked(box, allowed);
        }

        private void FixedUpdate()
        {
            if (!IsSpawned(true))
                return;

            if (Time.unscaledTime - lastInputTime > 0.35f)
            {
                move = Vector2.zero;
                jump = use = drop = false;
            }

            motor.Simulate(move, yaw, sprint, jump, Time.fixedDeltaTime);
            carry.SetAim(transform.position + Vector3.up * LocalPlayerView.DefaultEyeHeight,
                Quaternion.Euler(pitch, yaw, 0f) * Vector3.forward);
            if (drop)
                carry.DropEquipment();
            else if (use)
                carry.Toggle();

            speed.value = motor.AnimationSpeed;
            grounded.value = capsule.isGrounded;
            armed.value = carry.HasEquipment;
            jump = use = drop = false;
        }

        private void Update()
        {
            if (IsSpawned(false) && !isServer)
            {
                motor.AnimationSpeed = speed.value;
                carry.SetArmed(armed.value);
            }
        }

        protected override void OnDespawned(bool asServer)
        {
            if (asServer)
                carry.Drop();
            base.OnDespawned(asServer);
        }
    }
}
