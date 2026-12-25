using UnityEngine;

namespace Kursacz.Player
{
    [RequireComponent(typeof(CharacterController), typeof(Animator))]
    public sealed class PlayerMotor : MonoBehaviour
    {
        private static readonly int Speed = Animator.StringToHash("Speed");

        [SerializeField, Min(0f)] private float walkSpeed = 1.5f;
        [SerializeField, Min(0f)] private float runSpeed = 4f;
        [SerializeField, Min(0f)] private float jumpHeight = 1.2f;
        [SerializeField, Min(0.1f)] private float gravity = 22f;

        private CharacterController capsule;
        private Animator animator;
        private float verticalSpeed;
        internal PlayerStats Stats { get; set; }

        public float WalkSpeed => walkSpeed;
        public float RunSpeed => runSpeed;
        public float AnimationSpeed
        {
            get => animator.GetFloat(Speed);
            set => animator.SetFloat(Speed, value);
        }

        private void Awake()
        {
            capsule = GetComponent<CharacterController>();
            animator = GetComponent<Animator>();
        }

        public void Simulate(Vector2 movement, float yaw, bool sprint, bool jump, float deltaTime)
        {
            if (deltaTime <= 0f)
                return;

            transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            movement = Vector2.ClampMagnitude(movement, 1f);
            Vector3 direction = transform.right * movement.x + transform.forward * movement.y;
            Vector3 velocity = direction * (sprint ? runSpeed : walkSpeed);

            if (capsule.isGrounded && verticalSpeed <= 0f)
            {
                verticalSpeed = jump ? Mathf.Sqrt(2f * gravity * jumpHeight) : -2f;
                if (Stats != null && verticalSpeed > 0f)
                    Stats.jumps++;
            }

            velocity.y = verticalSpeed - 0.5f * gravity * deltaTime;
            verticalSpeed -= gravity * deltaTime;
            CollisionFlags hits = capsule.Move(velocity * deltaTime);
            if ((hits & CollisionFlags.Above) != 0 && verticalSpeed > 0f)
                verticalSpeed = 0f;

            Vector3 actual = capsule.velocity;
            float horizontalSpeed = new Vector2(actual.x, actual.z).magnitude;
            if (Stats != null)
            {
                Stats.playSeconds += deltaTime;
                if (!capsule.isGrounded)
                    Stats.airSeconds += deltaTime;
                float distance = horizontalSpeed * deltaTime;
                Stats.distanceMeters += distance;
                if (sprint)
                    Stats.sprintMeters += distance;
                else
                    Stats.walkMeters += distance;
            }
            float scale = sprint ? 1f : 0.5f;
            float speed = scale * Mathf.InverseLerp(0f, sprint ? runSpeed : walkSpeed, horizontalSpeed);
            animator.SetFloat(Speed, speed, 0.09f, deltaTime);
        }
    }
}
