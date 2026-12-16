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
        private static readonly Quaternion ViewRotation = Quaternion.AngleAxis(180f, Vector3.up);

        private static readonly int Speed = Animator.StringToHash("Speed");
        private Animator animator;
        private Transform handSocket;
        private Rigidbody body;
        private Collider shape;
        private MeshRenderer mesh;
        private Transform originalParent;
        private Vector3 originalScale;
        private GameObject preview;
        private PlayerCarry owner;
        private bool previousVisibility;
        private bool keepRoot;
        private bool wasKinematic;

        public PlayerCarry Holder => owner;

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
            socket.localPosition = handOffset;
            UpdateGrip();
            if (!keepRoot)
            {
                transform.SetParent(socket, true);
                transform.SetLocalPositionAndRotation(-grip, Quaternion.identity);
            }
        }

        private void LateUpdate()
        {
            if (owner)
                UpdateGrip();
        }

        private void UpdateGrip()
        {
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
            if (firstPerson)
                socket.SetLocalPositionAndRotation(viewOffset, ViewRotation);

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
                owner.Drop();
        }
    }
}
