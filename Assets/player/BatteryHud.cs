using UnityEngine;

namespace Kursacz.Player
{
    internal static class BatteryHud
    {
        private static GUIStyle label;

        public static void Draw(Camera camera, Vector2 center, float charge, float progress)
        {
            if (Event.current.type != EventType.Repaint)
                return;

            label ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter };
            var previous = GUI.color;
            var rect = camera.pixelRect;
            DrawCharge(new Rect(rect.xMax - 175, Screen.height - rect.yMax + 16, 159, 32),
                "Фонарь  ", charge, 17);

            foreach (var cell in Battery.Active)
            {
                if (cell.Item.Holder || !cell.Shape.enabled)
                    continue;

                var bounds = cell.Shape.bounds;
                var point = camera.WorldToScreenPoint(bounds.center + Vector3.up * (bounds.extents.y + 0.08f));
                if (point.z <= 0 || point.z > 8 || !rect.Contains(point) ||
                    (Physics.Linecast(camera.transform.position, bounds.center, out var hit,
                        Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) && hit.collider != cell.Shape))
                    continue;

                DrawCharge(new Rect(point.x - 26, Screen.height - point.y - 23, 52, 22), "", cell.Charge, 13);
            }

            if (progress > 0)
            {
                for (int i = 0; i < 48; i++)
                {
                    float angle = i * Mathf.PI / 24;
                    Vector2 pos = center + new Vector2(Mathf.Sin(angle), -Mathf.Cos(angle)) * 22;
                    GUI.color = i < progress * 48 ? Color.white : new Color(0, 0, 0, 0.55f);
                    GUI.DrawTexture(new Rect(pos.x - 2, pos.y - 2, 4, 4), Texture2D.whiteTexture);
                }
            }
            GUI.color = previous;
        }

        private static void DrawCharge(Rect rect, string prefix, float charge, int size)
        {
            GUI.color = new Color(0, 0, 0, 0.72f);
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = Color.white;
            label.fontSize = size;
            label.normal.textColor = charge <= 15 ? new Color(1, 0.52f, 0.28f) : Color.white;
            GUI.Label(rect, prefix + Mathf.CeilToInt(charge) + "%", label);
        }
    }
}
