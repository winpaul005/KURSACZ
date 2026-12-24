using Kursacz.Netcode;
using UnityEngine;

namespace Kursacz.Player
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Carriable), typeof(MeshFilter), typeof(MeshRenderer))]
    public sealed class HandItem : MonoBehaviour
    {
        [SerializeField] private Vector3 grip = new Vector3(0f, -0.115f, 0.021f);
        [SerializeField] private Vector3 handOffset = new Vector3(0f, 0.075f, 0f);
        [SerializeField] private Vector3 handAngles = new Vector3(-12f, 0f, 69f);
        // Match the mid-stride RunArmed orientation in the IdleArmed wrist frame.
        [SerializeField] private Vector3 idleHandAngles = new Vector3(-11.335f, -96.471f, 107.427f);
        [SerializeField] private Vector3 viewOffset = new Vector3(0.18f, -0.13f, 0.49f);
        // The jaws point along local -Z. Face them along camera +Z while keeping Y upright.
        [SerializeField] private Vector3 viewAngles = new Vector3(0f, 180f, 0f);

        private static readonly int Speed = Animator.StringToHash("Speed");
        private Animator animator;
        private Transform handSocket;
        private Rigidbody body;
        private Collider shape;
        private MeshRenderer mesh;
        private Transform originalParent;
        private Vector3 originalScale;
        private GameObject preview;
        [SerializeField] private bool isWrench;
        public bool IsWrench => isWrench;
        internal const float ImpactTime = 0.14f;
        internal const float SwingDuration = ImpactTime + 0.5f;
        private double swingStart = double.NegativeInfinity;

        internal void PlaySwing()
        {
            if (isWrench && preview && preview.activeSelf)
                swingStart = Time.timeAsDouble;
        }
        private PlayerCarry owner;
        private bool previousVisibility;
        private bool keepRoot;
        private bool wasKinematic;

        public PlayerCarry Holder => owner;
        public bool Stored { get; private set; }

        public void SetStored(bool stored)
        {
            if (Stored == stored)
                return;

            Stored = stored;
            swingStart = double.NegativeInfinity;
            if (preview)
                preview.transform.SetLocalPositionAndRotation(-grip, Quaternion.identity);
            mesh.forceRenderingOff = stored || previousVisibility;
            if (preview)
                preview.SetActive(false);
            if (!stored)
            {
                UpdateGrip();
            }
        }

        private void Awake()
        {
            body = GetComponent<Rigidbody>();
            shape = GetComponent<Collider>();
            mesh = GetComponent<MeshRenderer>();
            keepRoot = TryGetComponent<NetworkProp>(out _);
        }

        public void Equip(PlayerCarry player, Transform socket)
        {
            owner = player;
            animator = player.GetComponent<Animator>();
            handSocket = socket;
            originalParent = transform.parent;
            originalScale = transform.localScale;
            previousVisibility = mesh.forceRenderingOff;
            wasKinematic = body.isKinematic;
            if (!wasKinematic)
            {
                body.linearVelocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
            }
            body.isKinematic = true;
            shape.enabled = false;
            UpdateGrip();
            if (!keepRoot)
            {
                transform.SetParent(socket, true);
                transform.SetLocalPositionAndRotation(-grip, Quaternion.identity);
            }
        }

        private void LateUpdate()
        {
            if (owner && !Stored)
                UpdateGrip();

            if (!preview || !preview.activeSelf || double.IsNegativeInfinity(swingStart))
                return;

            float t = (float)(Time.timeAsDouble - swingStart);
            float amount = t < ImpactTime
                ? Mathf.SmoothStep(0f, 1f, t / ImpactTime)
                : Mathf.SmoothStep(1f, 0f, (t - ImpactTime - 0.035f) / 0.36f);

            // Rotate around the grip in camera space, independent of the mesh axes.
            Quaternion basis = Quaternion.Euler(viewAngles);
            Quaternion delta = Quaternion.Inverse(basis) * Quaternion.Euler(82f * amount, 0f, 24f * amount) * basis;
            Vector3 thrust = Quaternion.Inverse(basis) * new Vector3(-0.09f, 0.055f, 0.13f) * amount;
            preview.transform.SetLocalPositionAndRotation(thrust - delta * grip, delta);
            if (t >= ImpactTime && amount <= 0f)
                swingStart = double.NegativeInfinity;
        }

        private void UpdateGrip()
        {
            handSocket.localPosition = handOffset;
            float weight = Mathf.InverseLerp(0f, 0.5f, animator.GetFloat(Speed));
            handSocket.localRotation = Quaternion.Slerp(
                Quaternion.Euler(idleHandAngles), Quaternion.Euler(handAngles), weight);
            if (keepRoot)
                transform.SetPositionAndRotation(
                    handSocket.position - handSocket.rotation * Vector3.Scale(grip, transform.lossyScale),
                    handSocket.rotation);
        }

        public void SetView(Transform socket, bool firstPerson)
        {
            if (Stored)
                return;

            if (firstPerson)
                socket.SetLocalPositionAndRotation(viewOffset, Quaternion.Euler(viewAngles));

            if (firstPerson && !preview)
            {
                preview = new GameObject(name + " (local view)");
                preview.transform.SetParent(socket, false);
                preview.transform.SetLocalPositionAndRotation(-grip, Quaternion.identity);
                preview.transform.localScale = transform.lossyScale;
                preview.AddComponent<MeshFilter>().sharedMesh = GetComponent<MeshFilter>().sharedMesh;
                var visual = preview.AddComponent<MeshRenderer>();
                visual.sharedMaterials = mesh.sharedMaterials;
                visual.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }

            mesh.forceRenderingOff = firstPerson || previousVisibility;
            if (preview)
                preview.SetActive(firstPerson);
        }

        public void Unequip(Vector3 position, Quaternion rotation)
        {
            Stored = false;
            swingStart = double.NegativeInfinity;
            owner = null;
            animator = null;
            handSocket = null;
            if (preview)
            {
                preview.SetActive(false);
                Destroy(preview);
                preview = null;
            }

            mesh.forceRenderingOff = previousVisibility;
            if (!keepRoot)
            {
                transform.SetParent(originalParent, false);
                transform.localScale = originalScale;
            }
            transform.SetPositionAndRotation(position, rotation);
            body.position = position;
            body.rotation = rotation;
            shape.enabled = true;
            body.isKinematic = wasKinematic;
            if (!wasKinematic)
                body.WakeUp();
        }

        private void OnDisable()
        {
            if (owner)
                owner.ReleaseItem(this);
        }
    }
}
