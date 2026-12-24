using Kursacz.Player;
using PurrNet;
using UnityEngine;

namespace Kursacz.Netcode
{
    [RequireComponent(typeof(Carriable), typeof(NetworkTransform))]
    public sealed class NetworkProp : NetworkIdentity
    {
        private readonly SyncVar<PlayerID?> holder = new();
        private readonly SyncVar<bool> stored = new();
        private readonly SyncVar<float> charge = new(100f);
        private Battery battery;
        private Rigidbody body;
        private HandItem equipment;
        private PlayerCarry replicaHolder;
        private Vector3 startPosition;
        private Quaternion startRotation;

        private void Awake()
        {
            body = GetComponent<Rigidbody>();
            equipment = GetComponent<HandItem>();
            battery = GetComponent<Battery>();
            transform.GetPositionAndRotation(out startPosition, out startRotation);
            body.isKinematic = true;
        }

        protected override void OnSpawned(bool asServer)
        {
            if (asServer)
                body.isKinematic = false;
        }

        private void LateUpdate()
        {
            if (!equipment)
                return;

            if (IsSpawned(true))
            {
                if (battery)
                    charge.value = battery.Charge;
                stored.value = equipment.Stored;
                holder.value = equipment.Holder
                    ? equipment.Holder.GetComponent<NetworkPlayer>().owner
                    : null;
                return;
            }

            if (!IsSpawned(false))
                return;

            if (battery)
                battery.Charge = charge.value;

            PlayerCarry next = null;
            if (holder.value is PlayerID playerId && NetworkPlayer.TryGetPlayer(playerId, out var player)
                && player)
                next = player.GetComponent<PlayerCarry>();

            if (!ReferenceEquals(next, replicaHolder))
            {
                ClearReplica();
                replicaHolder = next;
                if (replicaHolder)
                    equipment.Equip(replicaHolder, replicaHolder.HandSocket);
            }

            if (replicaHolder)
            {
                equipment.SetStored(stored.value);
                if (!stored.value)
                    replicaHolder.UpdateEquipmentView(equipment);
            }
        }

        private void ClearReplica()
        {
            if (!ReferenceEquals(replicaHolder, null))
                equipment.Unequip(transform.position, transform.rotation);
            replicaHolder = null;
        }

        protected override void OnDespawned()
        {
            ClearReplica();
            if (battery)
                battery.Charge = 100f;
            if (equipment && equipment.Holder)
                equipment.Holder.ReleaseItem(equipment);
            body.isKinematic = true;
            body.position = startPosition;
            body.rotation = startRotation;
            transform.SetPositionAndRotation(startPosition, startRotation);
        }
    }
}
