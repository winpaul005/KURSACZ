using UnityEngine;

namespace Kursacz.Player
{
    [DisallowMultipleComponent, RequireComponent(typeof(Rigidbody))]
    public sealed class Carriable : MonoBehaviour
    {
        private PlayerCarry holder;
        public Rigidbody Body { get; private set; }

        private void Awake() => Body = GetComponent<Rigidbody>();

        public bool TryClaim(PlayerCarry player)
        {
            if (!isActiveAndEnabled || holder || !player || Body.isKinematic)
                return false;

            holder = player;
            return true;
        }

        public void Release(PlayerCarry player)
        {
            if (holder == player)
                holder = null;
        }

        private void OnDisable()
        {
            if (!holder)
                return;

            if (TryGetComponent(out HandItem equipment))
                holder.ReleaseItem(equipment);
            else
                holder.Drop();
        }
    }
}
