using Kursacz.Player;
using PurrNet;
using UnityEngine;

namespace Kursacz.Netcode
{
    [RequireComponent(typeof(Carriable), typeof(NetworkTransform))]
    public sealed class NetworkProp : NetworkIdentity
    {
        private readonly SyncVar<PlayerID?> holder = new();
        private Rigidbody body;
        private HandItem equipment;
        private PlayerCarry replicaHolder;
        private Vector3 startPosition;
        private Quaternion startRotation;

        private void Awake()
        {
            body = GetComponent<Rigidbody>();
            equipment = GetComponent<HandItem>();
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
                holder.value = equipment.Holder
                    ? equipment.Holder.GetComponent<NetworkPlayer>().owner
                    : null;
                return;
            }

            if (!IsSpawned(false))
                return;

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
                replicaHolder.UpdateEquipmentView(equipment);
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
            if (equipment && equipment.Holder)
                equipment.Holder.Drop();
            body.isKinematic = true;
            body.position = startPosition;
            body.rotation = startRotation;
            transform.SetPositionAndRotation(startPosition, startRotation);
        }
    }
}
