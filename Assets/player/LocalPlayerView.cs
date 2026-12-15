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

        private readonly RaycastHit[] cameraHits = new RaycastHit[16];
        private bool jumpHeld;
        private bool viewHeld;
        private PlayerMotor player;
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
            GetComponent<Camera>().nearClipPlane = 0.05f;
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
            jumpHeld = viewHeld = false;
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
            jumpHeld = jumpPressed;
        }

        private void LateUpdate()
        {
            Quaternion rotation = Quaternion.Euler(pitch, yaw, 0f);
            Vector3 position = player.transform.position + Vector3.up * eyeHeight;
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
