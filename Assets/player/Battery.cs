using System.Collections.Generic;
using UnityEngine;

namespace Kursacz.Player
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(HandItem), typeof(Rigidbody))]
    public sealed class Battery : MonoBehaviour
    {
        internal static readonly List<Battery> Active = new List<Battery>();
        public float Charge { get; internal set; } = 100f;
        public Rigidbody Body { get; private set; }
        public HandItem Item { get; private set; }
        public Collider Shape { get; private set; }

        private void Awake()
        {
            Body = GetComponent<Rigidbody>();
            Item = GetComponent<HandItem>();
            Shape = GetComponent<Collider>();
        }

        private void OnEnable() => Active.Add(this);
        private void OnDisable() => Active.Remove(this);
    }
}
