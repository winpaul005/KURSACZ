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
        private static readonly int Armed = Animator.StringToHash("Armed");
        private Animator animator;
        private Transform handSocket;
        private Transform viewSocket;
        public const int Capacity = 3;
        internal PlayerStats Stats { get; set; }
        private readonly HandItem[] slots = new HandItem[Capacity];
        public int Selected { get; private set; }
        public int Revision { get; private set; }
        public string SlotName(int index) => slots[index] ? slots[index].name : "";
        private HandItem Equipped => slots[Selected];
        private Carriable held;
        [SerializeField, Min(0.1f)] private float strikeRange = 2f;
        [SerializeField, Min(0f)] private float strikeImpulse = 5f;
        private HandItem visibleItem;
        private HandItem swinging;
        private double nextSwing;
        private double nextVisual;
        private double impactAt;
        private PlayerFlashlight flashlight;
        private Battery pending;
        private bool fromHand;
        private float elapsed;

        public float LightCharge => flashlight.Charge;
        public float SwapProgress => pending ? Mathf.Clamp01(elapsed / flashlight.SwapSeconds) : 0f;
        public float BatteryCharge(int index) =>
            slots[index] && slots[index].TryGetComponent(out Battery cell) ? cell.Charge : -1f;

        public void DrainLight(float dt)
        {
            int before = Mathf.CeilToInt(LightCharge);
            flashlight.Drain(dt);
            if (Mathf.CeilToInt(LightCharge) != before)
                Revision++;
        }
        private bool firstPerson;
        private Vector3 eyeOffset;
        private Vector3 direction;

        public bool HasEquipment => Equipped;
        public Transform HandSocket => handSocket;
        public void SetArmed(bool armed) => animator.SetBool(Armed, armed);
        public void UpdateEquipmentView(HandItem item)
        {
            visibleItem = item;
            item.SetView(viewSocket, firstPerson);
        }

        public void PreviewSwing()
        {
            if (!firstPerson || !visibleItem || visibleItem.Holder != this || visibleItem.Stored ||
                !visibleItem.IsWrench || Time.timeAsDouble < nextVisual)
                return;

            visibleItem.PlaySwing();
            nextVisual = Time.timeAsDouble + HandItem.SwingDuration;
        }

        // Called only by the host or the standalone controller.
        public void TickSwing(bool pressed)
        {
            double now = Time.timeAsDouble;
            if (swinging && swinging != Equipped)
                swinging = null;

            if (swinging && now + 0.00001 >= impactAt)
            {
                swinging = null;
                var body = AimTarget(strikeRange, out var point);
                if (body && !body.isKinematic)
                {
                    float impulse = Mathf.Min(strikeImpulse, body.mass * 5f);
                    body.AddForceAtPosition(direction * impulse, point, ForceMode.Impulse);
                    if (Stats != null)
                        Stats.wrenchHits++;
                }
            }

            if (!pressed || now + 0.00001 < nextSwing || !Equipped || !Equipped.IsWrench)
                return;

            swinging = Equipped;
            if (Stats != null)
                Stats.wrenchSwings++;
            impactAt = now + HandItem.ImpactTime;
            nextSwing = now + HandItem.SwingDuration;
        }

        private void Awake()
        {
            flashlight = GetComponent<PlayerFlashlight>();
            animator = GetComponent<Animator>();
            handSocket = new GameObject("WeaponSocket").transform;
            handSocket.SetParent(animator.GetBoneTransform(HumanBodyBones.RightHand), false);
        }

        public void SetLocalView(Transform socket, bool useFirstPerson)
        {
            viewSocket = socket;
            firstPerson = useFirstPerson && socket;
            if (Equipped)
                UpdateEquipmentView(Equipped);
        }

        public void SetAim(Vector3 eye, Vector3 forward)
        {
            eyeOffset = eye - transform.position;
            direction = forward.normalized;
        }

        public void CancelUse()
        {
            pending = null;
            elapsed = 0f;
        }

        public void Interact(bool pressed, bool down, float dt)
        {
            if (pressed)
            {
                CancelUse();
                if (held)
                {
                    ReleaseCarried();
                    if (Stats != null)
                        Stats.drops++;
                    return;
                }

                Rigidbody target = AimTarget();
                if (target && target.TryGetComponent(out Battery cell))
                {
                    pending = cell;
                    fromHand = false;
                }
                else if (!target && Equipped && Equipped.TryGetComponent(out Battery selected))
                {
                    pending = selected;
                    fromHand = true;
                }
                else
                {
                    PickUp(target);
                    return;
                }
            }

            if (!pending)
                return;

            var body = pending.Body;
            if (fromHand ? pending.Item != Equipped :
                body.isKinematic || body.mass > maxMass || (!pressed && AimTarget() != body))
            {
                CancelUse();
                return;
            }

            if (!down)
            {
                if (!fromHand && elapsed <= Mathf.Min(0.35f, flashlight.SwapSeconds))
                    PickUp(body);
                CancelUse();
                return;
            }

            elapsed += dt;
            if (elapsed + 0.00001f < flashlight.SwapSeconds)
                return;

            // Reuse the same network object for the ejected cell. No duplicate pickup.
            var battery = pending;
            CancelUse();
            battery.Charge = flashlight.Exchange(battery.Charge);
            if (Stats != null)
            {
                Stats.batterySwaps++;
                if (flashlight.Charge > battery.Charge)
                {
                    Stats.flashlightCharges++;
                    Stats.chargeGained += flashlight.Charge - battery.Charge;
                }
            }
            if (fromHand)
                ReleaseItem(battery.Item);
            else
            {
                body.linearVelocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
                body.position = DropPosition(0f);
                body.rotation = transform.rotation * Quaternion.Euler(-90f, 0f, 0f);
                body.WakeUp();
                Revision++;
            }
        }

        private Rigidbody AimTarget() => AimTarget(reach, out _);

        private Rigidbody AimTarget(float distance, out Vector3 point)
        {
            point = default;
            Vector3 eye = transform.position + eyeOffset;
            int count = Physics.RaycastNonAlloc(eye, direction, hits, distance,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            if (count == hits.Length)
                return null;

            // Static obstacles must block pickup too. Ignore only this player.
            float nearest = float.PositiveInfinity;
            Rigidbody body = null;
            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = hits[i];
                if (hit.distance >= nearest || hit.collider.transform.IsChildOf(transform))
                    continue;

                nearest = hit.distance;
                point = hit.point;
                body = hit.rigidbody;
            }

            return body;
        }

        private void PickUp(Rigidbody body)
        {
            if (!body || body.mass > maxMass || !body.TryGetComponent(out Carriable item))
                return;

            if (!body.TryGetComponent(out HandItem equipment))
            {
                if (!Equipped && item.TryClaim(this))
                {
                    held = item;
                    if (Stats != null)
                        Stats.pickups++;
                }
                return;
            }

            int index = Equipped ? System.Array.FindIndex(slots, slot => !slot) : Selected;
            if (index < 0 || !item.TryClaim(this))
                return;

            if (Equipped)
                Equipped.SetStored(true);
            slots[index] = equipment;
            if (Stats != null)
                Stats.pickups++;
            Selected = index;
            equipment.Equip(this, handSocket);
            UpdateEquipmentView(equipment);
            SetArmed(true);
            Revision++;
        }

        public void SelectSlot(int index)
        {
            if (index < 0 || index >= Capacity || index == Selected)
                return;

            CancelUse();
            ReleaseCarried();
            swinging = null;
            if (Equipped)
                Equipped.SetStored(true);

            Selected = index;
            if (Equipped)
            {
                Equipped.SetStored(false);
                UpdateEquipmentView(Equipped);
            }
            SetArmed(Equipped);
            if (Stats != null)
                Stats.slotChanges++;
            Revision++;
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
                ReleaseCarried();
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

        public void DropEquipment()
        {
            if (Equipped)
            {
                ReleaseItem(Equipped);
                if (Stats != null)
                    Stats.drops++;
            }
        }

        public void ReleaseItem(HandItem item, float spread = 0f)
        {
            int index = System.Array.IndexOf(slots, item);
            if (index < 0 || !item)
                return;

            CancelUse();
            if (swinging == item)
                swinging = null;
            slots[index] = null;
            item.Unequip(DropPosition(spread), transform.rotation * Quaternion.Euler(-90f, 0f, -90f));
            item.GetComponent<Carriable>().Release(this);
            SetArmed(Equipped);
            Revision++;
        }

        private Vector3 DropPosition(float spread)
        {
            Vector3 start = transform.position + Vector3.up * 1.1f;
            Vector3 forward = Quaternion.AngleAxis(spread, Vector3.up) * transform.forward;
            float distance = 0.95f;
            int count = Physics.SphereCastNonAlloc(start, 0.25f, forward, hits,
                distance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                if (!hits[i].collider.transform.IsChildOf(transform))
                    distance = Mathf.Min(distance, Mathf.Max(0f, hits[i].distance - 0.02f));
            }

            return start + forward * distance;
        }

        private void ReleaseCarried()
        {
            if (held)
                held.Release(this);
            held = null;
        }

        public void Drop()
        {
            CancelUse();
            ReleaseCarried();
            for (int i = 0; i < Capacity; i++)
                if (slots[i])
                    ReleaseItem(slots[i], (i - 1) * 38f);
        }

        private void OnDisable() => Drop();
    }
}
