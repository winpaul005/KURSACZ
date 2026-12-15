using UnityEngine;
using UnityEngine.InputSystem;

namespace Kursacz.Player
{
    [RequireComponent(typeof(Camera))]
    public sealed class LocalPlayerView : MonoBehaviour
    {
        [SerializeField] private PlayerMotor playerPrefab;
        [SerializeField] private Vector3 spawnPosition = new Vector3(0f, 0.05f, -10f);
        [SerializeField, Min(0f)] private float sensitivity = 0.1f;
        [SerializeField, Min(0f)] private float eyeHeight = 1.52f;
        [SerializeField, Min(0f)] private float followDistance = 3f;

        [Header("Camera motion")]
        [SerializeField, Min(0f)] private float bobHeight = 0.035f;
        [SerializeField, Min(0f)] private float bobSway = 0.022f;
        [SerializeField, Range(0f, 15f)] private float strafeTilt = 5f;

        private CharacterController capsule;
        private float stridePhase;
        private float bobAmount;
        private float roll;
        private Vector3 bobOffset;

        private readonly RaycastHit[] cameraHits = new RaycastHit[16];
        private bool jumpHeld;
        private bool viewHeld;
        private PlayerMotor player;
        private PlayerCarry carry;
        private bool useHeld;
        private bool dropHeld;
        private Transform viewSocket;
        private Camera viewCamera;
        private Renderer[] body;
        private float yaw;
        private float pitch;
        private bool thirdPerson;
        private CursorLockMode previousLock;
        private bool previousVisibility;

        private void Awake()
        {
            yaw = transform.eulerAngles.y;
            player = Instantiate(playerPrefab, spawnPosition, Quaternion.Euler(0f, yaw, 0f));
            body = player.GetComponentsInChildren<Renderer>(true);
            carry = player.GetComponent<PlayerCarry>();
            capsule = player.GetComponent<CharacterController>();
            viewSocket = new GameObject("FirstPersonSocket").transform;
            viewSocket.SetParent(transform, false);
            viewCamera = GetComponent<Camera>();
            viewCamera.nearClipPlane = 0.05f;
        }

        private void OnEnable()
        {
            previousLock = Cursor.lockState;
            previousVisibility = Cursor.visible;
            LockCursor();
            SetView(false);
        }

        private static void LockCursor()
        {
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }

        private void OnDisable()
        {
            jumpHeld = viewHeld = useHeld = dropHeld = false;
            stridePhase = bobAmount = roll = 0f;
            bobOffset = Vector3.zero;
            if (carry)
                carry.Drop();
            Cursor.lockState = previousLock;
            Cursor.visible = previousVisibility;
            SetView(true);
        }

        private void OnDestroy()
        {
            if (player)
                Destroy(player.gameObject);
        }

        private void SetView(bool external)
        {
            thirdPerson = external;
            if (carry)
                carry.SetLocalView(viewSocket, !external);
            foreach (Renderer part in body)
            {
                if (part)
                    part.forceRenderingOff = !external;
            }
        }

        private void Update()
        {
            Mouse mouse = Mouse.current;
            if (mouse != null)
            {
                if (mouse.leftButton.wasPressedThisFrame && Cursor.lockState != CursorLockMode.Locked)
                    LockCursor();

                Vector2 look = mouse.delta.ReadValue() * sensitivity;
                yaw = Mathf.Repeat(yaw + look.x, 360f);
                pitch = Mathf.Clamp(pitch - look.y, -85f, 85f);
            }

            Keyboard keys = Keyboard.current;
            bool viewPressed = keys != null && keys.cKey.isPressed;
            bool jumpPressed = keys != null && keys.spaceKey.isPressed;
            if (viewPressed && !viewHeld)
                SetView(!thirdPerson);

            viewHeld = viewPressed;
            Vector2 movement = Vector2.zero;
            bool sprint = false;

            if (keys != null)
            {
                movement.x = keys.dKey.ReadValue() - keys.aKey.ReadValue();
                movement.y = keys.wKey.ReadValue() - keys.sKey.ReadValue();
                sprint = keys.shiftKey.isPressed;
            }

            player.Simulate(movement, yaw, sprint, jumpPressed && !jumpHeld, Time.deltaTime);
            UpdateCameraMotion(Time.deltaTime);
            jumpHeld = jumpPressed;

            bool usePressed = keys != null && keys.eKey.isPressed;
            carry.SetAim(EyePosition, LookRotation * Vector3.forward);
            bool dropPressed = keys != null && keys.gKey.isPressed;
            if (dropPressed && !dropHeld)
                carry.DropEquipment();
            else if (usePressed && !useHeld)
                carry.Toggle();
            useHeld = usePressed;
            dropHeld = dropPressed;
        }

        private Vector3 EyePosition => player.transform.position + Vector3.up * eyeHeight + bobOffset;
        private Quaternion LookRotation => Quaternion.Euler(pitch, yaw, roll);

        private void UpdateCameraMotion(float dt)
        {
            Vector3 velocity = capsule.isGrounded ? capsule.velocity : Vector3.zero;
            velocity.y = 0f;
            float speed = velocity.magnitude;
            if (speed < 0.05f)
                speed = 0f;

            Vector3 right = player.transform.right;
            float blend = 1f - Mathf.Exp(-14f * dt);
            float walkSpeed = Mathf.Max(0.01f, player.WalkSpeed);
            float side = speed > 0f ? Mathf.Clamp(Vector3.Dot(velocity, right) / walkSpeed, -1f, 1f) : 0f;
            roll = Mathf.Lerp(roll, -side * strafeTilt, blend);

            // One full sway per left/right stride, two vertical steps.
            float running = Mathf.InverseLerp(walkSpeed, Mathf.Max(walkSpeed, player.RunSpeed), speed);
            float walking = Mathf.Clamp01(speed / walkSpeed);
            float frequency = Mathf.Lerp(0.86f, 1.36f, running) * walking;
            stridePhase = Mathf.Repeat(stridePhase + dt * frequency * 2f * Mathf.PI, 2f * Mathf.PI);
            bobAmount = Mathf.Lerp(bobAmount, walking + 0.45f * running, blend);
            bobOffset = bobAmount * (right * (bobSway * Mathf.Sin(stridePhase))
                + Vector3.up * (bobHeight * Mathf.Sin(2f * stridePhase)));
        }

        private void OnGUI()
        {
            if (Event.current.type != EventType.Repaint || !viewCamera.enabled)
                return;

            Vector2 center = viewCamera.pixelRect.center;
            center.y = Screen.height - center.y;

            DrawDot(center, 7f, Color.black);
            DrawDot(center, 5f, Color.white);
        }

        private static void DrawDot(Vector2 center, float size, Color color)
        {
            Rect bounds = new Rect(center - Vector2.one * (size * 0.5f), Vector2.one * size);
            GUI.DrawTexture(bounds, Texture2D.whiteTexture, ScaleMode.StretchToFill,
                true, 0f, color, 0f, size * 0.5f);
        }

        private void LateUpdate()
        {
            Quaternion rotation = LookRotation;
            Vector3 position = EyePosition;
            if (thirdPerson)
            {
                Vector3 back = rotation * Vector3.back;
                float distance = followDistance;
                int count = Physics.SphereCastNonAlloc(position, 0.15f, back, cameraHits,
                    distance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < count; i++)
                {
                    RaycastHit hit = cameraHits[i];
                    if (!hit.collider.transform.IsChildOf(player.transform))
                        distance = Mathf.Min(distance, Mathf.Max(0f, hit.distance - 0.03f));
                }

                position += back * distance;
            }

            transform.SetPositionAndRotation(position, rotation);
        }
    }
}
