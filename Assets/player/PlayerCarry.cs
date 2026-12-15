using UnityEngine;

namespace Kursacz.Player
{
    [DisallowMultipleComponent]
    public sealed class PlayerCarry : MonoBehaviour
    {
        [SerializeField, Min(0f)] private float maxMass = 12f;
        [SerializeField, Min(0.1f)] private float reach = 2.5f;
        [SerializeField, Min(0.5f)] private float holdDistance = 1.4f;

        private readonly RaycastHit[] hits = new RaycastHit[16];
        private Carriable held;
        private Vector3 eyeOffset;
        private Vector3 direction;

        public void SetAim(Vector3 eye, Vector3 forward)
        {
            eyeOffset = eye - transform.position;
            direction = forward.normalized;
        }

        public void Toggle()
        {
            if (held)
            {
                Drop();
                return;
            }

            if (!isActiveAndEnabled)
                return;

            Vector3 eye = transform.position + eyeOffset;
            int count = Physics.RaycastNonAlloc(eye, direction, hits, reach,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            if (count == hits.Length)
                return;

            // Static obstacles must block pickup too. Ignore only this player.
            float nearest = float.PositiveInfinity;
            Rigidbody body = null;
            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = hits[i];
                if (hit.distance >= nearest || hit.collider.transform.IsChildOf(transform))
                    continue;

                nearest = hit.distance;
                body = hit.rigidbody;
            }

            if (body && body.mass <= maxMass && body.TryGetComponent(out Carriable item)
                && item.TryClaim(this))
                held = item;
        }

        private void FixedUpdate()
        {
            if (!held)
                return;

            Vector3 eye = transform.position + eyeOffset;
            Rigidbody body = held.Body;
            if (!body || body.isKinematic || body.mass > maxMass ||
                (body.worldCenterOfMass - eye).sqrMagnitude > (reach + 0.6f) * (reach + 0.6f))
            {
                Drop();
                return;
            }

            // Follow the target with a damped spring while the solver handles contacts.
            Vector3 target = eye + direction * holdDistance;
            Vector3 error = target - body.worldCenterOfMass;
            float frequency = Mathf.Min(16f, 0.45f / Time.fixedDeltaTime);
            Vector3 acceleration = error * (frequency * frequency) - 2f * frequency * body.linearVelocity;
            if (body.useGravity)
                acceleration -= Physics.gravity;

            body.AddForce(Vector3.ClampMagnitude(acceleration, 120f), ForceMode.Acceleration);
            body.AddTorque(-body.angularVelocity * 8f, ForceMode.Acceleration);
        }

        public void Drop()
        {
            if (held)
                held.Release(this);
            held = null;
        }

        private void OnDisable() => Drop();
    }
}
