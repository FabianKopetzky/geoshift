using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.UIElements;

namespace LowPolyWorldbuilder.Editor.Windows
{
    /// <summary>
    /// The editor's icon set (T-42): small vector glyphs drawn with <see cref="Painter2D"/>, so they need no texture
    /// assets, stay sharp at any display scale and take their colour from the element's text colour (active, hover and
    /// light or dark skin follow the stylesheet). Glyphs live on a 16 × 16 grid in a tiny path language:
    /// <c>M x y L x y … Z</c> (polyline, optionally closed), <c>O cx cy r</c> (circle), <c>F cx cy r</c> (filled dot),
    /// <c>A cx cy r from to</c> (arc, degrees clockwise from +x), <c>R x y w h</c> (rectangle) and <c>P x y x y …</c>
    /// (filled polygon); commands are separated by semicolons.
    /// </summary>
    public static class LpwIcons
    {
        private static readonly Dictionary<string, string> s_Glyphs = new Dictionary<string, string>
        {
            // Tabs.
            ["overview"] = "R 2 2 5 5;R 9 2 5 5;R 2 9 5 5;R 9 9 5 5",
            ["terrain"] = "M 1 13 L 5.5 5 L 8.5 9.5 L 10.5 7 L 15 13 Z",
            ["materials"] = "O 8 8 6.5;F 5 6.5 1.1;F 8 4.5 1.1;F 11 6.5 1.1;F 10.5 10 1.1",
            ["foliage"] = "M 8 1.5 L 13.5 11 L 2.5 11 Z;M 8 11 L 8 14.5",
            ["objects"] = "M 8 1.5 L 14 4.5 L 14 11.5 L 8 14.5 L 2 11.5 L 2 4.5 Z;M 2 4.5 L 8 7.5 L 14 4.5;M 8 7.5 L 8 14.5",
            ["zones"] = "M 2 5 L 2 2 L 5 2;M 11 2 L 14 2 L 14 5;M 14 11 L 14 14 L 11 14;M 5 14 L 2 14 L 2 11;F 8 8 1.6",
            ["map"] = "M 1.5 3.5 L 5.5 1.5 L 10.5 3.5 L 14.5 1.5 L 14.5 12.5 L 10.5 14.5 L 5.5 12.5 L 1.5 14.5 Z;M 5.5 1.5 L 5.5 12.5;M 10.5 3.5 L 10.5 14.5",
            ["bake"] = "M 8 2 L 14.5 5.5 L 8 9 L 1.5 5.5 Z;M 1.5 8.5 L 8 12 L 14.5 8.5;M 1.5 11.5 L 8 15 L 14.5 11.5",
            ["debug"] = "O 8 9.5 3.8;M 8 6 L 8 13.3;M 4.2 9.5 L 1.5 9.5;M 11.8 9.5 L 14.5 9.5;M 5 6.8 L 3 4.8;M 11 6.8 L 13 4.8;M 5 12.2 L 3 14.2;M 11 12.2 L 13 14.2;A 8 5.8 2 180 360",

            // Terrain tools.
            ["raise"] = "M 1 14.5 L 5 9.5 L 8 11.5 L 11 8.5 L 15 14.5;M 8 8 L 8 1.5;M 5.5 4 L 8 1.5 L 10.5 4",
            ["smooth"] = "M 1 10 L 3 8 L 5 7.5 L 7 8.5 L 9 9.5 L 11 9 L 13 7.5 L 15 7;M 1 13.5 L 15 13.5",
            ["flatten"] = "M 1 11.5 L 15 11.5;M 4 3 L 4 8.5;M 2.5 7 L 4 8.5 L 5.5 7;M 12 3 L 12 8.5;M 10.5 7 L 12 8.5 L 13.5 7;M 8 3 L 8 8.5;M 6.5 7 L 8 8.5 L 9.5 7",
            ["level"] = "M 1 8 L 15 8;M 8 1.5 L 8 5.5;M 6.5 4 L 8 5.5 L 9.5 4;M 8 14.5 L 8 10.5;M 6.5 12 L 8 10.5 L 9.5 12",
            ["extrude"] = "R 3 9.5 10 5;M 8 9.5 L 8 1.5;M 5.5 4 L 8 1.5 L 10.5 4",
            ["undercut"] = "M 1.5 14.5 L 1.5 3.5 L 14 3.5 L 14 7.5 L 6.5 7.5 L 6.5 14.5",
            ["cave"] = "M 1 14.5 L 1 3.5 L 15 3.5 L 15 14.5;M 1 14.5 L 3 14.5;M 13 14.5 L 15 14.5;A 8 14.5 5 180 360",
            ["cliff"] = "M 1 14.5 L 6 14.5 L 7.2 9 L 6.5 3 L 15 3;M 7.2 9 L 9.5 9",
            ["stamp"] = "O 8 3.8 2.3;M 6.6 5.8 L 6 9 L 10 9 L 9.4 5.8;R 2.5 9 11 3;M 3 14.5 L 13 14.5",
            ["ramp"] = "M 1 14 L 15 14 L 15 4.5 Z;M 6 13.9 L 6 10.6",
            ["terrace"] = "M 1 14.5 L 1 11.5 L 5 11.5 L 5 8 L 9 8 L 9 4.5 L 13 4.5 L 13 1.5 L 15 1.5",
            ["erode"] = "M 8 1.5 L 11.2 7.2;M 8 1.5 L 4.8 7.2;A 8 9 3.7 330 210;M 1 14.5 L 15 14.5",
            ["naturalize"] = "M 1 10 L 3 7 L 4.5 9 L 6 6 L 8 8.5 L 9.5 5 L 11 8 L 13 6.5 L 15 9;M 1 13.5 L 15 13.5",
            ["roughen"] = "M 1 11 L 3 5 L 5 11 L 7 5 L 9 11 L 11 5 L 13 11 L 15 5",
            ["region"] = "M 3 3 L 6 3;M 10 3 L 13 3;M 13 6 L 13 10;M 13 13 L 10 13;M 6 13 L 3 13;M 3 10 L 3 6;F 3 3 1.3;F 13 3 1.3;F 13 13 1.3;F 3 13 1.3",
            ["measure"] = "M 1.5 11 L 11 1.5 L 14.5 5 L 5 14.5 Z;M 4.5 8 L 6 9.5;M 6.5 6 L 8.5 8;M 8.5 4 L 10 5.5",

            // Paint tools.
            ["paint"] = "M 14.5 1.5 L 8.5 7.5;P 9.8 9 7 6.2 3.5 9.5 1.5 14.5 6.5 12.5",
            ["erase"] = "M 2 10 L 8.5 3.5 L 13.5 8.5 L 7 15 Z;M 5 7 L 10 12",
            ["replace"] = "A 8 8 5.5 200 340;M 13.2 4 L 13.3 6.6 L 10.7 6.4;A 8 8 5.5 20 160;M 2.8 12 L 2.7 9.4 L 5.3 9.6",
            ["blur"] = "O 8 8 6;O 8 8 3.5;F 8 8 1.3",
            ["tint"] = "M 8 1.5 L 11.7 7.7;M 8 1.5 L 4.3 7.7;A 8 10 4.3 330 210",
            ["fill"] = "M 3 7 L 9 1.5 L 14.5 7 L 9 12.5 Z;M 3 7 L 14.5 7;F 13.5 12.5 1.5",
            ["eyedropper"] = "M 2.5 13.5 L 9.5 6.5;M 8 5 L 11 8;O 12.2 3.8 2;M 2.5 13.5 L 2 14",
            ["classes"] = "R 2 2 12 12;M 2 6 L 14 6;M 2 10 L 14 10",
            ["rules"] = "M 2 4 L 14 4;M 2 8 L 14 8;M 2 12 L 14 12;F 5 4 1.6;F 11 8 1.6;F 7 12 1.6",
            ["cutaway"] = "R 2 2 12 12;P 2 14 14 2 14 14",

            // Foliage tools.
            ["sprout"] = "M 8 15 L 8 6;M 8 9.5 L 4 6.5 L 2.5 2.5 L 6.5 3.5 L 8 7;M 8 8.5 L 12 5.5 L 13.5 1.5 L 9.5 2.5 L 8 6",
            ["sprout-erase"] = "M 6 15 L 6 8;M 6 10.5 L 3 8 L 2 4.5 L 5 5.5 L 6 8;M 10 6 L 15 11;M 15 6 L 10 11",
            ["sprout-replace"] = "M 5 15 L 5 8;M 5 10.5 L 2 8 L 1.5 4.5 L 4.5 5.5 L 5 8;A 11.5 7 3.2 180 360;M 14.7 7 L 13.2 5.6;M 14.7 7 L 15.6 5.2",
            ["sprout-modify"] = "M 5 15 L 5 8;M 5 10.5 L 2 8 L 1.5 4.5 L 4.5 5.5 L 5 8;M 9 4 L 15 4;M 9 9 L 15 9;F 11 4 1.4;F 13.5 9 1.4",
            ["dice"] = "R 2 2 12 12;F 5 5 1.2;F 11 5 1.2;F 8 8 1.2;F 5 11 1.2;F 11 11 1.2",
            ["select"] = "P 3 1.5 3 13 6 10 8.5 14.5 10.5 13.5 8 9 12.5 9",

            // Objects, zones and commands.
            ["place"] = "M 6.5 3 L 11 5.2 L 11 10.5 L 6.5 12.7 L 2 10.5 L 2 5.2 Z;M 2 5.2 L 6.5 7.4 L 11 5.2;M 6.5 7.4 L 6.5 12.7;M 13 10.5 L 13 15;M 10.75 12.75 L 15.25 12.75",
            ["zone-edit"] = "M 2 5 L 2 2 L 5 2;M 11 2 L 14 2;M 5 14 L 2 14 L 2 11;M 7.5 13.5 L 14 7 L 15.5 8.5 L 9 15 L 7 15.5 Z",
            ["window"] = "R 2 3 12 10;M 2 6 L 14 6",
            ["validate"] = "M 8 1.5 L 14 4 L 13 10 L 8 14.5 L 3 10 L 2 4 Z;M 5 8 L 7.2 10.2 L 11 6",
            ["save"] = "M 2 2 L 12 2 L 14 4 L 14 14 L 2 14 Z;R 5 2 6 4;R 4.5 9 7 5",
            ["shield"] = "M 8 1.5 L 14 4 L 13 10 L 8 14.5 L 3 10 L 2 4 Z",
            ["expand"] = "R 1.5 1.5 7.5 7.5;M 12.5 8.5 L 12.5 15;M 9.25 11.75 L 15.75 11.75",
            ["shrink"] = "R 1.5 1.5 7.5 7.5;M 9.25 11.75 L 15.75 11.75",
            ["grid"] = "R 2 2 12 12;M 6 2 L 6 14;M 10 2 L 10 14;M 2 6 L 14 6;M 2 10 L 14 10",
            ["scatter"] = "F 3 4 1;F 7 3 1;F 11 5 1;F 4 9 1;F 9 8 1;F 13 10 1;F 6 13 1;F 11 13 1",
            ["ground"] = "R 5 1.5 6 6;M 8 8.5 L 8 12;M 6.5 10.5 L 8 12 L 9.5 10.5;M 1 14 L 15 14",
            ["heatmap"] = "R 2 2 12 12;P 2 2 8 2 8 8 2 8;P 8 8 14 8 14 14 8 14",
            ["stream"] = "F 8 13 1.4;A 8 13 4.5 200 340;A 8 13 8 210 330",
            ["eye"] = "M 1 8 L 4 4.5 L 8 3 L 12 4.5 L 15 8 L 12 11.5 L 8 13 L 4 11.5 Z;O 8 8 2.4",
            ["camera"] = "R 1.5 4.5 13 9;O 8 9 2.8;M 5 4.5 L 6.5 2.5 L 9.5 2.5 L 11 4.5",
            ["hierarchy"] = "R 1.5 1.5 5 4;R 9.5 6 5 3.5;R 9.5 11.5 5 3.5;M 4 5.5 L 4 13.25 L 9.5 13.25;M 4 7.75 L 9.5 7.75",
            ["journal"] = "M 3 1.5 L 11 1.5 L 13.5 4 L 13.5 14.5 L 3 14.5 Z;M 5.5 6 L 11 6;M 5.5 9 L 11 9;M 5.5 12 L 9 12",
        };

        /// <summary>True if a glyph exists.</summary>
        public static bool Has(string id) => id != null && s_Glyphs.ContainsKey(id);

        /// <summary>Every glyph id (tests check that each one parses).</summary>
        public static IEnumerable<string> Ids => s_Glyphs.Keys;

        private static readonly Dictionary<string, VectorImage> s_Images = new Dictionary<string, VectorImage>();

        /// <summary>
        /// Creates an icon element of <paramref name="size"/> points. The glyph is a cached white <see cref="VectorImage"/>;
        /// its colour is the background tint, which the stylesheet sets per state (hover, active, light or dark skin).
        /// </summary>
        public static VisualElement Create(string id, float size = 18f)
        {
            var element = new VisualElement { pickingMode = PickingMode.Ignore, name = "lpw-icon-" + id };
            element.AddToClassList("lpw-icon");
            element.style.width = size;
            element.style.height = size;
            element.style.flexShrink = 0;
            element.style.backgroundImage = new StyleBackground(Image(id));
            return element;
        }

        /// <summary>The cached vector image of a glyph (an unknown id gives the window glyph).</summary>
        public static VectorImage Image(string id)
        {
            if (id == null || !s_Glyphs.ContainsKey(id))
            {
                id = "window";
            }

            if (s_Images.TryGetValue(id, out VectorImage image) && image != null)
            {
                return image;
            }

            using (var painter = new Painter2D())
            {
                // Two nearly invisible corner dots fix the image bounds to the 16 × 16 grid, so every glyph scales alike.
                painter.fillColor = new Color(1f, 1f, 1f, 0.004f);
                painter.BeginPath();
                painter.Arc(new Vector2(0.2f, 0.2f) * Scale, 0.2f * Scale, 0f, 360f);
                painter.Fill();
                painter.BeginPath();
                painter.Arc(new Vector2(15.8f, 15.8f) * Scale, 0.2f * Scale, 0f, 360f);
                painter.Fill();
                Draw(painter, s_Glyphs[id], Scale, Color.white);
                image = ScriptableObject.CreateInstance<VectorImage>();
                image.hideFlags = HideFlags.HideAndDontSave;
                painter.SaveToVectorImage(image);
            }

            s_Images[id] = image;
            return image;
        }

        private const float Scale = 4f;

        /// <summary>Parses a glyph and checks it (throws <see cref="FormatException"/> on a bad command). Used by tests.</summary>
        public static int CountCommands(string id)
        {
            int n = 0;
            foreach (string command in s_Glyphs[id].Split(';'))
            {
                Parse(command.Trim(), out _, out float[] values);
                n += values.Length > 0 ? 1 : 0;
            }

            return n;
        }

        private static void Draw(Painter2D painter, string path, float scale, Color color)
        {
            painter.strokeColor = color;
            painter.fillColor = color;
            painter.lineWidth = 1.5f * scale;
            painter.lineCap = LineCap.Round;
            painter.lineJoin = LineJoin.Round;
            foreach (string raw in path.Split(';'))
            {
                Parse(raw.Trim(), out char kind, out float[] v);
                switch (kind)
                {
                    case 'M':
                        painter.BeginPath();
                        bool closed = false;
                        int i = 0;
                        foreach (string token in Tokens(raw))
                        {
                            if (token == "M" || token == "L")
                            {
                                continue;
                            }

                            if (token == "Z")
                            {
                                closed = true;
                                continue;
                            }

                            if (i % 2 == 1)
                            {
                                var point = new Vector2(v[i - 1], v[i]) * scale;
                                if (i == 1)
                                {
                                    painter.MoveTo(point);
                                }
                                else
                                {
                                    painter.LineTo(point);
                                }
                            }

                            i++;
                        }

                        if (closed)
                        {
                            painter.ClosePath();
                        }

                        painter.Stroke();
                        break;
                    case 'O':
                        painter.BeginPath();
                        painter.Arc(new Vector2(v[0], v[1]) * scale, v[2] * scale, 0f, 360f);
                        painter.Stroke();
                        break;
                    case 'F':
                        painter.BeginPath();
                        painter.Arc(new Vector2(v[0], v[1]) * scale, v[2] * scale, 0f, 360f);
                        painter.Fill();
                        break;
                    case 'A':
                        painter.BeginPath();
                        painter.Arc(new Vector2(v[0], v[1]) * scale, v[2] * scale, v[3], v[4]);
                        painter.Stroke();
                        break;
                    case 'R':
                        painter.BeginPath();
                        painter.MoveTo(new Vector2(v[0], v[1]) * scale);
                        painter.LineTo(new Vector2(v[0] + v[2], v[1]) * scale);
                        painter.LineTo(new Vector2(v[0] + v[2], v[1] + v[3]) * scale);
                        painter.LineTo(new Vector2(v[0], v[1] + v[3]) * scale);
                        painter.ClosePath();
                        painter.Stroke();
                        break;
                    case 'P':
                        painter.BeginPath();
                        painter.MoveTo(new Vector2(v[0], v[1]) * scale);
                        for (int k = 2; k + 1 < v.Length; k += 2)
                        {
                            painter.LineTo(new Vector2(v[k], v[k + 1]) * scale);
                        }

                        painter.ClosePath();
                        painter.Fill();
                        break;
                }
            }
        }

        private static IEnumerable<string> Tokens(string command)
        {
            foreach (string token in command.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                yield return token;
            }
        }

        private static void Parse(string command, out char kind, out float[] values)
        {
            var numbers = new List<float>();
            kind = ' ';
            foreach (string token in Tokens(command))
            {
                if (token == "M" || token == "L" || token == "Z" || token == "O" || token == "F" || token == "A" || token == "R" || token == "P")
                {
                    if (kind == ' ')
                    {
                        kind = token[0];
                    }

                    continue;
                }

                numbers.Add(float.Parse(token, NumberStyles.Float, CultureInfo.InvariantCulture));
            }

            int expected = kind == 'O' || kind == 'F' ? 3 : kind == 'A' ? 5 : kind == 'R' ? 4 : -1;
            if ((expected > 0 && numbers.Count != expected) || ((kind == 'M' || kind == 'P') && (numbers.Count < 4 || numbers.Count % 2 != 0)) || kind == ' ')
            {
                throw new FormatException($"Bad icon command '{command}'.");
            }

            values = numbers.ToArray();
        }
    }
}
