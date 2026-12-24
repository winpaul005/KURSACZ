using UnityEngine;
using UnityEngine.Rendering.HighDefinition;

namespace Kursacz.Player
{
    [DisallowMultipleComponent]
    public sealed class PlayerFlashlight : MonoBehaviour
    {
        [SerializeField, Min(1f)] private float range = 22f;
        [SerializeField, Range(10f, 90f)] private float coneAngle = 48f;
        [SerializeField, Min(0f)] private float intensity = 120000f;

        [SerializeField, Min(1f)] private float runtimeSeconds = 300f;
        [SerializeField, Min(0.2f)] private float swapSeconds = 1f;

        private Light beam;
        private double remaining = 100d;
        public float Charge => (float)remaining;
        public float SwapSeconds => swapSeconds;

        public void Drain(float dt)
        {
            remaining = System.Math.Max(0d, remaining - 100d * dt / runtimeSeconds);
        }

        public float Exchange(float incoming)
        {
            float old = Charge;
            remaining = Mathf.Clamp(incoming, 0f, 100f);
            return old;
        }

        public bool IsOn => beam && beam.enabled;

        public void SetPower(bool active)
        {
            if (active == IsOn)
                return;

            if (!beam)
            {
                var lamp = new GameObject("Flashlight");
                lamp.transform.SetParent(transform, false);
                lamp.AddHDLight(LightType.Spot);
                beam = lamp.GetComponent<Light>();
                beam.range = range;
                beam.spotAngle = coneAngle;
                beam.innerSpotAngle = coneAngle * 0.55f;
                beam.intensity = intensity;
                beam.shadows = LightShadows.Soft;
                beam.shadowNearPlane = 0.05f;
            }

            beam.enabled = active;
        }

        public void Aim(Vector3 eye, Quaternion rotation)
        {
            if (IsOn)
                beam.transform.SetPositionAndRotation(eye + rotation * Vector3.forward * 0.16f, rotation);
        }

        private void OnDisable() => SetPower(false);
    }
}
