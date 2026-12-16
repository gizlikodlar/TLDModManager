using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private const int SnowflakeCount = 300;
        private const int PopupSnowflakeCount = 200;
        private const float SnowPadding = 2f;
        private const float SnowEdgeFade = 12f;
        private bool holidaySnowForeground;
        private Texture2D holidaySnowTexture;
        private Snowflake[] holidaySnowflakes;

        private readonly record struct Snowflake(float X, float Start, float Width, float Height,
            float Speed, float Phase, float Frequency, float Drift, float Opacity);

        private void DrawHolidaySnow(Rect panel, float radius, int count = SnowflakeCount)
        {
            if (!holidaySnowForeground || !open || !preferences.HolidaySnowEffect || Event.current.type != EventType.Repaint ||
                panel.height < Mathf.Max(radius * 2, 17f) || panel.width < Mathf.Max(radius * 2, 17f)) return;

            if (!holidaySnowTexture) holidaySnowTexture = CreateSnowTexture();
            holidaySnowflakes ??= CreateSnowflakes();
            float time = Time.unscaledTime;
            // These two slow displacements produce a changing wind velocity across the whole panel.
            float wind = 21f * Mathf.Sin(time * .083f + .8f) + 11f * Mathf.Sin(time * .037f - .6f);
            float width = panel.width - 2f * SnowPadding;
            float height = panel.height - 2f * SnowPadding;
            float cornerBand = radius - SnowPadding;
            float radiusSquared = radius * radius;
            for (int i = 0; i < count; i++)
            {
                var snow = holidaySnowflakes[i];
                float fallDistance = height - snow.Height;
                float y = Mathf.Repeat(snow.Start * fallDistance + time * snow.Speed, fallDistance);
                float verticalEdge = Mathf.Min(y, fallDistance - y);
                float sway = Mathf.Sin(time * snow.Frequency + snow.Phase) * snow.Drift;
                float travelWidth = width - snow.Width;
                float x = snow.X * travelWidth + wind * (.2f + snow.Height * .07f) + sway;
                if (x < 0f || x >= travelWidth) x = Mathf.Repeat(x, travelWidth);
                float horizontalEdge = Mathf.Min(x, travelWidth - x);
                if (verticalEdge < cornerBand && horizontalEdge < radius + SnowEdgeFade)
                {
                    // The nearest corner of the entire quad must fit inside the rounded panel.
                    float corner = cornerBand - verticalEdge;
                    horizontalEdge -= radius - Mathf.Sqrt(radiusSquared - corner * corner);
                }
                float edge = Mathf.Min(verticalEdge, horizontalEdge);
                if (edge <= 0f) continue;
                float opacity = edge < SnowEdgeFade
                    ? snow.Opacity * Mathf.SmoothStep(0, 1, edge * (1f / SnowEdgeFade)) : snow.Opacity;
                var flake = new Rect(panel.xMin + SnowPadding + x, panel.yMin + SnowPadding + y, snow.Width, snow.Height);
                var tint = new Color(.94f, .97f, 1f, opacity);
                GUI.DrawTexture(flake, holidaySnowTexture, ScaleMode.StretchToFill, true, 0, tint, 0, 0);
            }
        }

        private static Snowflake[] CreateSnowflakes()
        {
            var flakes = new Snowflake[SnowflakeCount];
            // Independent samples avoid the repeating diagonals of the old linear sequences.
            var random = new System.Random(140);
            float Sample() => (float)random.NextDouble();
            for (int i = 0; i < flakes.Length; i++)
            {
                float depth = Sample();
                depth *= depth;
                float size = 2.5f + depth * 7.7f + Sample() * .8f;
                float width = size * (.83f + Sample() * .27f);
                flakes[i] = new Snowflake(Sample(), Sample(), width, size, 10f + depth * 19f + Sample() * 4f,
                    Sample() * 6.283185f, .23f + Sample() * .52f, 1.2f + depth * 2.9f + Sample() * .9f,
                    .26f + depth * .31f + Sample() * .12f);
            }
            return flakes;
        }

        private static Texture2D CreateSnowTexture()
        {
            const int size = 16;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float dx = (x + .5f) / size * 2f - 1f;
                    float dy = (y + .5f) / size * 2f - 1f;
                    float alpha = Mathf.Clamp01((1f - Mathf.Sqrt(dx * dx + dy * dy)) * 1.65f);
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)(alpha * 255));
                }
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }
    }
}
